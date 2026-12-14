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
    private CancellationTokenSource? _scanCancellation;
    private bool _isRunning;
    private bool _closed;

    public ScanViewModel ViewModel => (ScanViewModel)this.DataContext!;

    public ScanWindow()
        : this(new MainWindowViewModel(), null) {
    }

    public ScanWindow(MainWindowViewModel mainViewModel, AppSettings? appSettings) {
        this.InitializeComponent();
        this._mainViewModel = mainViewModel;
        this.DataContext = new ScanViewModel(appSettings);
        this.Opened += async (_, _) => await this.ViewModel.LoadDevicesAsync();
        this.Closed += (_, _) => {
            this._closed = true;
            this._scanCancellation?.Cancel();
        };
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.LoadDevicesAsync();
    }

    private async void ScanNew_Click(object? sender, RoutedEventArgs e) {
        if (this._isRunning || this._closed) {
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = "Сохранить отсканированный архив",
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
        if (this._isRunning || this._closed) {
            return;
        }
        if (!this._mainViewModel.HasArchive) {
            this.ViewModel.Status = "Сначала откройте архив.";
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
                    cancellationToken: cancellation.Token);
            if (cancellation.IsCancellationRequested) {
                this.ViewModel.Status = "Сканирование отменено.";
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
            this.ViewModel.Status = "Сканирование отменено.";
        } catch (Exception exception) {
            this.ViewModel.Status = "Ошибка: " + exception.Message;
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
        this.ScanNewButton.IsEnabled = enabled;
        this.ScanAddButton.IsEnabled = enabled;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this._scanCancellation?.Cancel();
        this.Close();
    }
}
