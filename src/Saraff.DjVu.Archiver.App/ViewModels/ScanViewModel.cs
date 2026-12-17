using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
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
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private IScannerProvider _provider;
    private CancellationTokenSource? _capabilitiesCancellation;
    private int _capabilitiesVersion;
    private bool _showUiRestricted;
    private bool _showUiPreference;
    private bool _duplexRestricted;
    private bool _duplexPreference;
    private bool _adfRestricted;
    private bool _adfPreference;
    private bool _maxPagesRestricted;
    private int _maxPagesPreference;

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
        this.Status = Loc.F("Scan.Status.Initial", this._provider.Id);
    }

    public void SaveSettings(AppSettings settings) {
        settings.ScanDpi = this.Dpi;
        settings.ScanPixelType = this.PixelType;
        settings.ScanShowUi = this._showUiRestricted ? this._showUiPreference : this.ShowUi;
        settings.ScanDuplex = this._duplexRestricted ? this._duplexPreference : this.Duplex;
        settings.ScanUseAdf = this._adfRestricted ? this._adfPreference : this.UseAdf;
        settings.ScanMaxPages = this._maxPagesRestricted ? this._maxPagesPreference : this.MaxPages;
    }

    public void CancelPendingOperations() {
        this.CancelCapabilitiesLoad();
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

    public ObservableCollection<int> SupportedDpis { get; } = new();

    public ObservableCollection<string> SupportedPixelTypes { get; } = new();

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

    [ObservableProperty]
    private bool isLoadingCapabilities;

    [ObservableProperty]
    private bool isDpiEnabled;

    [ObservableProperty]
    private bool isPixelTypeEnabled;

    [ObservableProperty]
    private bool isShowUiEnabled;

    [ObservableProperty]
    private bool isDuplexEnabled;

    [ObservableProperty]
    private bool isAdfEnabled;

    [ObservableProperty]
    private bool isMaxPagesEnabled;

    public bool HasDevices => this.Devices.Count != 0;

    partial void OnSelectedDeviceChanged(ScannerDevice? value) {
        this.StartCapabilitiesLoad(value);
    }

    private void CancelCapabilitiesLoad() {
        this._capabilitiesVersion++;
        CancellationTokenSource? cancellation = this._capabilitiesCancellation;
        this._capabilitiesCancellation = null;
        if (cancellation != null) {
            try {
                cancellation.Cancel();
            } catch (ObjectDisposedException) {
            }
        }
        this.IsLoadingCapabilities = false;
    }

    private void StartCapabilitiesLoad(ScannerDevice? device) {
        int version = ++this._capabilitiesVersion;
        this._capabilitiesCancellation?.Cancel();
        this._capabilitiesCancellation = null;
        if (device == null) {
            this.IsLoadingCapabilities = false;
            this.ApplyCapabilitiesUnavailable(enabled: false);
            return;
        }

        var cancellation = new CancellationTokenSource();
        this._capabilitiesCancellation = cancellation;
        this.IsLoadingCapabilities = true;
        this.SetCapabilityControlsEnabled(false);
        this.Status = Loc.T("Scan.Status.LoadingCaps");
        _ = this.LoadCapabilitiesAsync(device, this._provider, version, cancellation);
    }

    private async Task LoadCapabilitiesAsync(
        ScannerDevice device,
        IScannerProvider provider,
        int version,
        CancellationTokenSource cancellation) {

        CancellationToken cancellationToken = cancellation.Token;
        try {
            await this._operationGate.WaitAsync(cancellationToken).ConfigureAwait(true);
            try {
                cancellationToken.ThrowIfCancellationRequested();
                if (version != this._capabilitiesVersion || !ReferenceEquals(this._provider, provider)) {
                    return;
                }

                ScannerCapabilities capabilities;
                try {
                    capabilities = await provider.GetCapabilitiesAsync(device, cancellationToken).ConfigureAwait(true);
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception exception) {
                    if (version != this._capabilitiesVersion || !ReferenceEquals(this._provider, provider)) {
                        return;
                    }
                    this.ApplyCapabilitiesUnavailable(enabled: true);
                    this.Status = Loc.F("Scan.Status.CapsFailed", exception.Message);
                    return;
                }

                if (cancellationToken.IsCancellationRequested
                    || version != this._capabilitiesVersion
                    || !ReferenceEquals(this._provider, provider)) {
                    return;
                }

                this.ApplyCapabilities(capabilities);
                this.Status = Loc.F("Scan.Status.CapsLoaded", provider.Id);
            } finally {
                this._operationGate.Release();
            }
        } catch (OperationCanceledException) {
        } catch (Exception exception) {
            if (version == this._capabilitiesVersion) {
                this.ApplyCapabilitiesUnavailable(enabled: true);
                this.Status = Loc.F("Scan.Status.CapsFailed", exception.Message);
            }
        } finally {
            if (version == this._capabilitiesVersion) {
                this.IsLoadingCapabilities = false;
            }
            if (ReferenceEquals(this._capabilitiesCancellation, cancellation)) {
                this._capabilitiesCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private void SetCapabilityControlsEnabled(bool enabled) {
        this.IsDpiEnabled = enabled;
        this.IsPixelTypeEnabled = enabled;
        this.IsShowUiEnabled = enabled;
        this.IsDuplexEnabled = enabled;
        this.IsAdfEnabled = enabled;
        this.IsMaxPagesEnabled = enabled;
    }

    private void ApplyCapabilitiesUnavailable(bool enabled) {
        this.RestoreRestrictedSettings();
        int previousDpi = this.Dpi;
        var dpis = new SortedSet<int> { 75, 100, 150, 200, 300, 400, 600, 1200 };
        if (previousDpi > 0) {
            dpis.Add(previousDpi);
        }
        this.SupportedDpis.Clear();
        foreach (int dpi in dpis) {
            this.SupportedDpis.Add(dpi);
        }
        this.Dpi = previousDpi;
        this.OnPropertyChanged(nameof(this.Dpi));

        string previousPixelType = this.PixelType;
        var pixelTypes = new List<string> { "color", "gray", "bilevel" };
        if (!string.IsNullOrWhiteSpace(previousPixelType) && !pixelTypes.Contains(previousPixelType)) {
            pixelTypes.Add(previousPixelType);
        }
        this.SupportedPixelTypes.Clear();
        foreach (string pixelType in pixelTypes) {
            this.SupportedPixelTypes.Add(pixelType);
        }
        this.PixelType = previousPixelType;
        this.OnPropertyChanged(nameof(this.PixelType));
        this.SetCapabilityControlsEnabled(enabled);
    }

    private void RestoreRestrictedSettings() {
        if (this._showUiRestricted) {
            this._showUiRestricted = false;
            this.ShowUi = this._showUiPreference;
        }
        if (this._duplexRestricted) {
            this._duplexRestricted = false;
            this.Duplex = this._duplexPreference;
        }
        if (this._adfRestricted) {
            this._adfRestricted = false;
            this.UseAdf = this._adfPreference;
        }
        if (this._maxPagesRestricted) {
            this._maxPagesRestricted = false;
            this.MaxPages = this._maxPagesPreference;
        }
    }

    private void ApplyCapabilities(ScannerCapabilities capabilities) {
        int previousDpi = this.Dpi;
        this.SupportedDpis.Clear();
        foreach (int dpi in capabilities.SupportedDpi) {
            this.SupportedDpis.Add(dpi);
        }

        if (capabilities.SupportsDpi) {
            int resolvedDpi = ResolveDpi(capabilities, previousDpi);
            this.Dpi = resolvedDpi;
            if (resolvedDpi == previousDpi) {
                this.OnPropertyChanged(nameof(this.Dpi));
            }
        } else {
            this.Dpi = previousDpi;
            this.OnPropertyChanged(nameof(this.Dpi));
        }
        this.IsDpiEnabled = capabilities.SupportsDpi;

        string previousPixelType = this.PixelType;
        this.SupportedPixelTypes.Clear();
        foreach (ScanPixelType pixelType in capabilities.SupportedPixelTypes) {
            this.SupportedPixelTypes.Add(ToPixelTypeText(pixelType));
        }

        if (capabilities.SupportsPixelType) {
            string resolvedPixelType = ResolvePixelType(capabilities, previousPixelType);
            this.PixelType = resolvedPixelType;
            if (string.Equals(resolvedPixelType, previousPixelType, StringComparison.Ordinal)) {
                this.OnPropertyChanged(nameof(this.PixelType));
            }
        } else {
            this.PixelType = previousPixelType;
            this.OnPropertyChanged(nameof(this.PixelType));
        }
        this.IsPixelTypeEnabled = capabilities.SupportsPixelType;

        this.IsShowUiEnabled = capabilities.SupportsHideUi;
        if (capabilities.SupportsHideUi) {
            if (this._showUiRestricted) {
                this._showUiRestricted = false;
                this.ShowUi = this._showUiPreference;
            }
        } else {
            if (!this._showUiRestricted) {
                this._showUiPreference = this.ShowUi;
                this._showUiRestricted = true;
            }
            this.ShowUi = true;
        }

        this.IsDuplexEnabled = capabilities.SupportsDuplex;
        if (capabilities.SupportsDuplex) {
            if (this._duplexRestricted) {
                this._duplexRestricted = false;
                this.Duplex = this._duplexPreference;
            }
        } else {
            if (!this._duplexRestricted) {
                this._duplexPreference = this.Duplex;
                this._duplexRestricted = true;
            }
            this.Duplex = false;
        }

        this.IsAdfEnabled = capabilities.SupportsAdf;
        if (capabilities.SupportsAdf) {
            if (this._adfRestricted) {
                this._adfRestricted = false;
                this.UseAdf = this._adfPreference;
            }
        } else {
            if (!this._adfRestricted) {
                this._adfPreference = this.UseAdf;
                this._adfRestricted = true;
            }
            this.UseAdf = false;
        }

        this.IsMaxPagesEnabled = capabilities.SupportsMaxPages;
        if (capabilities.SupportsMaxPages) {
            if (this._maxPagesRestricted) {
                this._maxPagesRestricted = false;
                this.MaxPages = this._maxPagesPreference;
            }
        } else {
            if (!this._maxPagesRestricted) {
                this._maxPagesPreference = this.MaxPages;
                this._maxPagesRestricted = true;
            }
            this.MaxPages = 0;
        }
    }

    private static int ResolveDpi(ScannerCapabilities capabilities, int desired) {
        IReadOnlyList<int> values = capabilities.SupportedDpi;
        if (values.Contains(desired)) {
            return desired;
        }
        if (capabilities.CurrentDpi.HasValue && values.Contains(capabilities.CurrentDpi.Value)) {
            return capabilities.CurrentDpi.Value;
        }
        if (capabilities.DefaultDpi.HasValue && values.Contains(capabilities.DefaultDpi.Value)) {
            return capabilities.DefaultDpi.Value;
        }

        int nearest = values[0];
        long bestDistance = Math.Abs((long)nearest - desired);
        foreach (int candidate in values) {
            long distance = Math.Abs((long)candidate - desired);
            if (distance < bestDistance) {
                nearest = candidate;
                bestDistance = distance;
            }
        }
        return nearest;
    }

    private static string ResolvePixelType(ScannerCapabilities capabilities, string desired) {
        IReadOnlyList<ScanPixelType> supported = capabilities.SupportedPixelTypes;
        if (TryParsePixelType(desired, out ScanPixelType desiredType) && supported.Contains(desiredType)) {
            return desired;
        }
        if (capabilities.CurrentPixelType.HasValue && supported.Contains(capabilities.CurrentPixelType.Value)) {
            return ToPixelTypeText(capabilities.CurrentPixelType.Value);
        }
        if (capabilities.DefaultPixelType.HasValue && supported.Contains(capabilities.DefaultPixelType.Value)) {
            return ToPixelTypeText(capabilities.DefaultPixelType.Value);
        }
        return ToPixelTypeText(supported[0]);
    }

    private static bool TryParsePixelType(string value, out ScanPixelType pixelType) {
        switch (value) {
            case "gray":
                pixelType = ScanPixelType.Gray;
                return true;
            case "bilevel":
                pixelType = ScanPixelType.Bilevel;
                return true;
            case "color":
                pixelType = ScanPixelType.Color;
                return true;
            default:
                pixelType = ScanPixelType.Color;
                return false;
        }
    }

    private static ScanPixelType ParsePixelType(string value) {
        return TryParsePixelType(value, out ScanPixelType pixelType) ? pixelType : ScanPixelType.Color;
    }

    private static string ToPixelTypeText(ScanPixelType pixelType) {
        return pixelType switch {
            ScanPixelType.Gray => "gray",
            ScanPixelType.Bilevel => "bilevel",
            _ => "color",
        };
    }

    public async Task LoadDevicesAsync() {
        this.CancelCapabilitiesLoad();
        this.IsBusy = true;
        await this._operationGate.WaitAsync().ConfigureAwait(true);
        try {
            try {
                await this.LoadDevicesFromAsync(this._provider);
            } catch (Exception exception) when (this._provider.Id == "twain-aux") {
                this.Status = Loc.F("Scan.Status.TwainAuxFallback", exception.Message);
                this._provider = new TwainXScannerProvider();
                await this.LoadDevicesFromAsync(this._provider);
            }
        } catch (Exception exception) {
            this.Status = Loc.F("Scan.Status.TwainError", exception.Message);
        } finally {
            this._operationGate.Release();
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
            ? Loc.F("Scan.Status.NoDevices", provider.Id)
            : Loc.F("Scan.Status.DevicesFound", this.Devices.Count, provider.Id);
        this.OnPropertyChanged(nameof(this.HasDevices));
    }

    public async Task<ScanCapture> AcquireAsync(CancellationToken cancellationToken = default) {
        if (this.SelectedDevice == null) {
            throw new InvalidOperationException(Loc.T("Scan.Status.NoDeviceSelected"));
        }

        await this._operationGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try {
            ScannerDevice? device = this.SelectedDevice;
            if (device == null) {
                throw new InvalidOperationException(Loc.T("Scan.Status.NoDeviceSelected"));
            }

            var settings = new ScanSettings {
                Dpi = this.Dpi,
                PixelType = ParsePixelType(this.PixelType),
                ShowUi = this.ShowUi,
                Duplex = this.Duplex,
                UseAdf = this.UseAdf,
                MaxPages = this.MaxPages,
            };

            this.IsBusy = true;
            this.Status = Loc.T("Scan.Status.Scanning");
            string directory = Path.Combine(
                Path.GetTempPath(),
                "dvfolio-scan-ui-" + Guid.NewGuid().ToString("N"));
            try {
                var progress = new Progress<ArchiveProgress>(report => {
                    if (this.IsBusy && !cancellationToken.IsCancellationRequested) {
                        this.Status = settings.MaxPages > 0
                            ? Loc.F("Scan.Status.ScanningMax", report.Current, settings.MaxPages)
                            : Loc.F("Scan.Status.ScanningCount", report.Current);
                    }
                });
                IReadOnlyList<ScannedFile> files = await ScanAcquisitionService.CaptureAsync(
                    this._provider,
                    device,
                    settings,
                    directory,
                    cancellationToken,
                    progress);
                if (files.Count == 0) {
                    throw new InvalidOperationException(Loc.T("Scan.Status.NoPages"));
                }
                this.Status = Loc.F("Scan.Status.Received", files.Count);
                return new ScanCapture(directory, files);
            } catch {
                TryDelete(directory);
                this.Status = Loc.T("Scan.Status.Failed");
                throw;
            } finally {
                this.IsBusy = false;
            }
        } finally {
            this._operationGate.Release();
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
