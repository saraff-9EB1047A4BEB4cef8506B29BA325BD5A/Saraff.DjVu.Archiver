using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class ScanWindow : Window {

    private readonly MainWindowViewModel _mainViewModel;
    private readonly AppWindowComposition? _defaultComposition;
    private readonly bool _captureOnly;
    private CancellationTokenSource? _scanCancellation;
    private ScanCapture? _pendingCapture;
    private bool _isRunning;
    private bool _closed;

    public ScanViewModel ViewModel => (ScanViewModel)this.DataContext!;

    public ScanWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private ScanWindow(AppWindowComposition composition)
        : this(composition.ViewModel, null, composition.Dependencies, captureOnly: false) {
        this._defaultComposition = composition;
    }

    public ScanWindow(
        MainWindowViewModel mainViewModel,
        AppSettings? appSettings,
        AppDependencies dependencies,
        bool captureOnly = false) {

        this._mainViewModel = mainViewModel ?? throw new ArgumentNullException(nameof(mainViewModel));
        if (dependencies == null) {
            throw new ArgumentNullException(nameof(dependencies));
        }
        this._captureOnly = captureOnly;
        this.InitializeComponent();
        this.DataContext = new ScanViewModel(
            appSettings ?? dependencies.Settings,
            dependencies.ScannerProviderFactory,
            dependencies.ScanAcquisition);
        if (captureOnly) {
            this.Title = Loc.T("Scan.TitleForNew");
            this.ScanCaptureButton.IsVisible = true;
            this.ScanNewButton.IsVisible = false;
            this.ScanAddButton.IsVisible = false;
        }
        this.Opened += async (_, _) => await this.ViewModel.LoadDevicesAsync();
        this.Closed += (_, _) => {
            this._closed = true;
            this._scanCancellation?.Cancel();
            this._pendingCapture?.Dispose();
            this._pendingCapture = null;
            this.ViewModel.CancelPendingOperations();
            this._defaultComposition?.Dispose();
        };
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.LoadDevicesAsync();
    }

    private async Task<ScanCapture?> AcquireWithReviewAsync(CancellationToken cancellationToken) {
        ScanCapture capture = await this.ViewModel.AcquireAsync(cancellationToken);
        if (this._closed) {
            capture.Dispose();
            return null;
        }
        if (capture.Error != null) {
            this.ViewModel.Status = Loc.F("Scan.Status.PartialError", capture.Files.Count, capture.Error.Message);
        }
        var review = new ScanReviewWindow(capture, this.ViewModel.Dpi);
        bool confirmed = await review.ShowDialog<bool>(this);
        if (!confirmed || this._closed) {
            capture.Dispose();
            if (!confirmed) {
                this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
            }
            return null;
        }
        if (capture.IsCanceled) {
            this.ViewModel.Status = Loc.F("Scan.Status.CanceledPartial", capture.Files.Count);
        } else {
            this.ViewModel.Status = Loc.F("Scan.Status.Received", capture.Files.Count);
        }
        return capture;
    }

    private async void ScanCapture_Click(object? sender, RoutedEventArgs e) {
        if (this._isRunning || this._closed || !this._captureOnly) {
            return;
        }
        this._isRunning = true;
        this.SetButtonsEnabled(false);
        var cancellation = new CancellationTokenSource();
        this._scanCancellation = cancellation;
        try {
            ScanCapture? capture = await this.AcquireWithReviewAsync(cancellation.Token);
            if (capture == null) {
                return;
            }
            if (!this._closed) {
                this.Close(capture);
            } else {
                capture.Dispose();
            }
        } catch (OperationCanceledException) {
            this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.Error", exception.Message);
        } finally {
            if (ReferenceEquals(this._scanCancellation, cancellation)) {
                this._scanCancellation = null;
            }
            cancellation.Dispose();
            this._isRunning = false;
            if (!this._closed) {
                this.SetButtonsEnabled(true);
            }
        }
    }

    private async void ScanNew_Click(object? sender, RoutedEventArgs e) {
        if (this._isRunning || this._closed || this._captureOnly) {
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.SaveScanArchive"),
                SuggestedFileName = "scan.djvu",
                DefaultExtension = "djvu",
                FileTypeChoices = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu" } },
                },
            });
        if (file == null) {
            return;
        }
        await this.AcquireAndImportAsync(file.Path.LocalPath, addToCurrent: false);
    }

    private async void ScanAdd_Click(object? sender, RoutedEventArgs e) {
        if (this._isRunning || this._closed || this._captureOnly) {
            return;
        }
        if (!this._mainViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        await this.AcquireAndImportAsync(null, addToCurrent: true);
    }

    private async Task AcquireAndImportAsync(string? outputPath, bool addToCurrent) {
        if (this._isRunning || this._closed) {
            return;
        }
        this._isRunning = true;
        this.SetButtonsEnabled(false);
        var cancellation = new CancellationTokenSource();
        this._scanCancellation = cancellation;
        CancellationTokenSource? importCancellation = null;
        ScanCapture? capture = null;
        bool keepCapture = false;
        try {
            capture = this._pendingCapture;
            this._pendingCapture = null;
            if (capture == null) {
                capture = await this.AcquireWithReviewAsync(cancellation.Token);
            }
            if (capture == null) {
                return;
            }
            string[] files = capture.Files.Select(file => file.Path).ToArray();
            importCancellation = new CancellationTokenSource();
            this._scanCancellation = importCancellation;
            bool success = addToCurrent
                ? await this._mainViewModel.AddAsync(files, importCancellation.Token)
                : await this._mainViewModel.CreateAsync(
                    files,
                    outputPath!,
                    includeRootFolder: false,
                    cancellationToken: importCancellation.Token,
                    allowOverwrite: true);
            if (importCancellation.IsCancellationRequested) {
                this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
                keepCapture = !this._closed;
            } else if (success) {
                if (!this._closed) {
                    this.Close();
                }
            } else {
                this.ViewModel.Status = this._mainViewModel.Status;
                keepCapture = !this._closed;
            }
        } catch (OperationCanceledException) {
            this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
            keepCapture = capture != null && !this._closed;
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.Error", exception.Message);
            keepCapture = capture != null && !this._closed;
        } finally {
            if (keepCapture && capture != null) {
                this._pendingCapture?.Dispose();
                this._pendingCapture = capture;
            } else {
                capture?.Dispose();
            }
            if (ReferenceEquals(this._scanCancellation, importCancellation)) {
                this._scanCancellation = null;
            }
            importCancellation?.Dispose();
            if (ReferenceEquals(this._scanCancellation, cancellation)) {
                this._scanCancellation = null;
            }
            cancellation.Dispose();
            this._isRunning = false;
            if (!this._closed) {
                this.SetButtonsEnabled(true);
            }
        }
    }

    private void SetButtonsEnabled(bool enabled) {
        this.ScanCaptureButton.IsEnabled = enabled;
        this.ScanNewButton.IsEnabled = enabled;
        this.ScanAddButton.IsEnabled = enabled;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        if (this._isRunning) {
            this.ViewModel.Status = Loc.T("Scan.Status.Canceling");
            this._scanCancellation?.Cancel();
            return;
        }
        this.Close();
    }
}
