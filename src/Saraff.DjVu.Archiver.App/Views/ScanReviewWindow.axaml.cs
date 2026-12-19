using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class ScanReviewWindow : Window {

    private readonly int _defaultDpi;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _applyCancellation;
    private bool _closed;
    private bool _busy;
    private bool _allowClose;

    public ScanReviewWindow()
        : this(new ScanCapture(
            Path.Combine(Path.GetTempPath(), "dvfolio-scan-review-" + Guid.NewGuid().ToString("N")),
            Array.Empty<ScannedFile>()),
            300) {
    }

    public ScanReviewWindow(ScanCapture capture, int defaultDpi) {
        this.InitializeComponent();
        this._defaultDpi = defaultDpi > 0 ? defaultDpi : 300;
        var viewModel = new ScanReviewViewModel(capture, this._defaultDpi);
        this.DataContext = viewModel;
        viewModel.PropertyChanged += this.ViewModel_PropertyChanged;
        foreach (ScanReviewPageViewModel page in viewModel.Pages) {
            page.PropertyChanged += this.Page_PropertyChanged;
        }
        this.Opened += async (_, _) => {
            this.UpdatePreview();
            await this.ViewModel.LoadPageInfoAsync();
        };
        this.Closing += (_, e) => {
            if (this._busy && !this._allowClose) {
                e.Cancel = true;
                this._applyCancellation?.Cancel();
            }
        };
        this.Closed += (_, _) => {
            this._closed = true;
            this._previewCancellation?.Cancel();
            this._previewCancellation?.Dispose();
            this._previewCancellation = null;
            this._applyCancellation?.Cancel();
            this._applyCancellation?.Dispose();
            this._applyCancellation = null;
            (this.PreviewImage.Source as IDisposable)?.Dispose();
            this.PreviewImage.Source = null;
        };
    }

    public ScanReviewViewModel ViewModel => (ScanReviewViewModel)this.DataContext!;

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(ScanReviewViewModel.SelectedPage)) {
            this.UpdatePreview();
        }
    }

    private void Page_PropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (ReferenceEquals(sender, this.ViewModel.SelectedPage)
            && (e.PropertyName == nameof(ScanReviewPageViewModel.Brightness)
                || e.PropertyName == nameof(ScanReviewPageViewModel.Contrast)
                || e.PropertyName == nameof(ScanReviewPageViewModel.RotationQuarterTurns))) {
            this.UpdatePreview();
        }
    }

    private async void UpdatePreview() {
        CancellationTokenSource? previous = this._previewCancellation;
        this._previewCancellation = null;
        if (previous != null) {
            try {
                previous.Cancel();
            } catch (ObjectDisposedException) {
            }
            previous.Dispose();
        }
        ScanReviewPageViewModel? page = this.ViewModel.SelectedPage;
        if (page == null) {
            (this.PreviewImage.Source as IDisposable)?.Dispose();
            this.PreviewImage.Source = null;
            this.StatusText.Text = "";
            return;
        }
        (this.PreviewImage.Source as IDisposable)?.Dispose();
        this.PreviewImage.Source = null;
        var cancellation = new CancellationTokenSource();
        this._previewCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        ScanPageEditState state = page.State.Clone();
        string path = page.OriginalPath;
        this.StatusText.Text = Loc.T("ScanReview.Loading");
        try {
            byte[] png = await Task.Run(() => {
                using SkiaSharp.SKBitmap bitmap = ScanPageEditor.RenderPreview(path, state, 1400, this._defaultDpi, token);
                token.ThrowIfCancellationRequested();
                return SkiaBitmapAdapter.EncodePng(bitmap);
            }, token);
            if (token.IsCancellationRequested || this._closed || !ReferenceEquals(this._previewCancellation, cancellation)) {
                return;
            }
            using (var stream = new MemoryStream(png)) {
                var bitmap = new Bitmap(stream);
                (this.PreviewImage.Source as IDisposable)?.Dispose();
                this.PreviewImage.Source = bitmap;
            }
            this.StatusText.Text = "";
        } catch (OperationCanceledException) {
        } catch (Exception exception) {
            if (!this._closed) {
                this.StatusText.Text = exception.Message;
            }
        } finally {
            if (ReferenceEquals(this._previewCancellation, cancellation)) {
                this._previewCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void RotateLeft_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.RotateLeft();
    }

    private void RotateRight_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.RotateRight();
    }

    private void MoveUp_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.MoveSelectedUp();
    }

    private void MoveDown_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.MoveSelectedDown();
    }

    private void Reset_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.ResetSelected();
    }

    private void Delete_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.RemoveSelected();
    }

    private async void Confirm_Click(object? sender, RoutedEventArgs e) {
        if (this._busy || !this.ViewModel.CanConfirm) {
            return;
        }
        IReadOnlyList<ScanReviewEditSnapshot> snapshot = this.ViewModel.CaptureEdits();
        if (snapshot.Count == 0) {
            return;
        }
        var cancellation = new CancellationTokenSource();
        this._applyCancellation = cancellation;
        this._busy = true;
        ScanReviewViewModel viewModel = this.ViewModel;
        viewModel.SetApplying(true);
        this.StatusText.Text = Loc.T("ScanReview.Loading");
        try {
            await Task.Run(
                () => viewModel.ApplyEdits(snapshot, cancellation.Token),
                cancellation.Token);
            if (!this._closed) {
                this._allowClose = true;
                this.Close(true);
            }
        } catch (OperationCanceledException) {
            if (!this._closed) {
                this.StatusText.Text = Loc.T("Scan.Status.Canceled");
            }
        } catch (Exception exception) {
            this.StatusText.Text = Loc.F("ScanReview.Failed", exception.Message);
        } finally {
            if (ReferenceEquals(this._applyCancellation, cancellation)) {
                this._applyCancellation = null;
            }
            this._busy = false;
            if (!this._closed) {
                viewModel.SetApplying(false);
            }
            cancellation.Dispose();
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        if (this._busy) {
            this._applyCancellation?.Cancel();
            return;
        }
        this.Close(false);
    }
}
