using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.Scanning.TwainX;
#if WINDOWS
using Saraff.DjVu.Archiver.Scanning.Twain;
#endif

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class ScanViewModel : ObservableObject {

    private readonly AppSettings? _appSettings;
    private IScannerProvider _provider;

    public ScanViewModel(AppSettings? appSettings = null) {
        this._appSettings = appSettings;
        this._provider = CreateProvider();
        if (appSettings != null) {
            this.Dpi = appSettings.ScanDpi;
            this.PixelType = appSettings.ScanPixelType;
            this.ShowUi = appSettings.ScanShowUi;
            this.Duplex = appSettings.ScanDuplex;
            this.UseAdf = appSettings.ScanUseAdf;
            this.MaxPages = appSettings.ScanMaxPages;
        }
        this.Status = "Выберите сканер (" + this._provider.Id + ").";
    }

    public void SaveSettings(AppSettings settings) {
        settings.ScanDpi = this.Dpi;
        settings.ScanPixelType = this.PixelType;
        settings.ScanShowUi = this.ShowUi;
        settings.ScanDuplex = this.Duplex;
        settings.ScanUseAdf = this.UseAdf;
        settings.ScanMaxPages = this.MaxPages;
    }

    public string BackendName => this._provider.Id;

    private static IScannerProvider CreateProvider() {
#if WINDOWS
        var aux = new TwainAuxScannerProvider();
        if (aux.IsAvailable) {
            return aux;
        }
#endif
        return new TwainXScannerProvider();
    }

    public ObservableCollection<ScannerDevice> Devices { get; } = new();

    public IReadOnlyList<string> PixelTypes { get; } = new[] { "color", "gray", "bilevel" };

    [ObservableProperty]
    private ScannerDevice? selectedDevice;

    [ObservableProperty]
    private int dpi = 300;

    [ObservableProperty]
    private string pixelType = "color";

    [ObservableProperty]
    private bool showUi = true;

    [ObservableProperty]
    private bool duplex;

    [ObservableProperty]
    private bool useAdf = true;

    [ObservableProperty]
    private int maxPages;

    [ObservableProperty]
    private string status;

    [ObservableProperty]
    private bool isBusy;

    public bool HasDevices => this.Devices.Count != 0;

    public async Task LoadDevicesAsync() {
        this.IsBusy = true;
        try {
            try {
                await this.LoadDevicesFromAsync(this._provider);
            } catch (Exception exception) when (this._provider.Id == "twain-aux") {
                this.Status = "TwainAux недоступен, переключение на TwainX: " + exception.Message;
                this._provider = new TwainXScannerProvider();
                await this.LoadDevicesFromAsync(this._provider);
            }
        } catch (Exception exception) {
            this.Status = "Ошибка TWAIN: " + exception.Message;
        } finally {
            this.IsBusy = false;
        }
    }

    private async Task LoadDevicesFromAsync(IScannerProvider provider) {
        this.Devices.Clear();
        IReadOnlyList<ScannerDevice> devices = await provider.GetDevicesAsync();
        foreach (ScannerDevice device in devices) {
            this.Devices.Add(device);
        }
        this.SelectedDevice = this.Devices.Count == 0 ? null : this.Devices[0];
        this.Status = this.Devices.Count == 0
            ? "Устройства не найдены (" + provider.Id + ")."
            : "Найдено устройств: " + this.Devices.Count + " (" + provider.Id + ")";
        this.OnPropertyChanged(nameof(this.HasDevices));
    }

    public async Task<ScanCapture> AcquireAsync(CancellationToken cancellationToken = default) {
        if (this.SelectedDevice == null) {
            throw new InvalidOperationException("Сканер не выбран.");
        }

        var settings = new ScanSettings {
            Dpi = this.Dpi,
            PixelType = this.PixelType switch {
                "gray" => ScanPixelType.Gray,
                "bilevel" => ScanPixelType.Bilevel,
                _ => ScanPixelType.Color,
            },
            ShowUi = this.ShowUi,
            Duplex = this.Duplex,
            UseAdf = this.UseAdf,
            MaxPages = this.MaxPages,
        };

        this.IsBusy = true;
        this.Status = "Сканирование...";
        string directory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-scan-ui-" + Guid.NewGuid().ToString("N"));
        try {
            var progress = new Progress<ArchiveProgress>(report => {
                if (this.IsBusy && !cancellationToken.IsCancellationRequested) {
                    this.Status = settings.MaxPages > 0
                        ? $"Сканирование · {report.Current} из (не более) {settings.MaxPages}"
                        : $"Сканирование · получено страниц: {report.Current}";
                }
            });
            IReadOnlyList<ScannedFile> files = await ScanAcquisitionService.CaptureAsync(
                this._provider,
                this.SelectedDevice,
                settings,
                directory,
                cancellationToken,
                progress);
            if (files.Count == 0) {
                throw new InvalidOperationException("Сканер не вернул ни одной страницы.");
            }
            this.Status = "Получено страниц: " + files.Count;
            return new ScanCapture(directory, files);
        } catch {
            TryDelete(directory);
            this.Status = "Ошибка сканирования.";
            throw;
        } finally {
            this.IsBusy = false;
        }
    }

    private static void TryDelete(string directory) {
        try {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}

public sealed class ScanCapture : IDisposable {

    public ScanCapture(string directory, IReadOnlyList<ScannedFile> files) {
        this.TemporaryDirectory = directory;
        this.Files = files;
    }

    public string TemporaryDirectory { get; }

    public IReadOnlyList<ScannedFile> Files { get; }

    public void Dispose() {
        try {
            if (System.IO.Directory.Exists(this.TemporaryDirectory)) {
                System.IO.Directory.Delete(this.TemporaryDirectory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
