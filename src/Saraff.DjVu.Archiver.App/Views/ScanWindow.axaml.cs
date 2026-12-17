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
    private readonly bool _captureOnly;
    private CancellationTokenSource? _scanCancellation;
    private bool _isRunning;
    private bool _closed;

    public ScanViewModel ViewModel => (ScanViewModel)this.DataContext!;

    public ScanWindow()
        : this(new MainWindowViewModel(), null, false) {
    }

    public ScanWindow(MainWindowViewModel mainViewModel, AppSettings? appSettings)
        : this(mainViewModel, appSettings, false) {
    }

    public ScanWindow(AppSettings? appSettings, bool captureOnly)
        : this(new MainWindowViewModel(), appSettings, captureOnly) {
    }

    private ScanWindow(MainWindowViewModel mainViewModel, AppSettings? appSettings, bool captureOnly) {
        this.InitializeComponent();
        this._mainViewModel = mainViewModel;
        this._captureOnly = captureOnly;
        this.DataContext = new ScanViewModel(appSettings);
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
            this.ViewModel.CancelPendingOperations();
        };
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.LoadDevicesAsync();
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
            ScanCapture capture = await this.ViewModel.AcquireAsync(cancellation.Token);
            if (cancellation.IsCancellationRequested || this._closed) {
                capture.Dispose();
                this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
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
        try {
            using ScanCapture capture = await this.ViewModel.AcquireAsync(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            string[] files = capture.Files.Select(file => file.Path).ToArray();
            bool success = addToCurrent
                ? await this._mainViewModel.AddAsync(files, cancellation.Token)
                : await this._mainViewModel.CreateAsync(
                    files,
                    outputPath!,
                    includeRootFolder: false,
                    cancellationToken: cancellation.Token,
                    allowOverwrite: true);
            if (cancellation.IsCancellationRequested) {
                this.ViewModel.Status = Loc.T("Scan.Status.Canceled");
                return;
            }
            if (success) {
                if (!this._closed) {
                    this.Close();
                }
            } else {
                this.ViewModel.Status = this._mainViewModel.Status;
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

    private void SetButtonsEnabled(bool enabled) {
        this.ScanCaptureButton.IsEnabled = enabled;
        this.ScanNewButton.IsEnabled = enabled;
        this.ScanAddButton.IsEnabled = enabled;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this._scanCancellation?.Cancel();
        this.Close();
    }
}
