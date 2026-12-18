using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.TwainX;
using TwainXType = Saraff.TwainX.TwainX;

namespace Saraff.DjVu.Archiver.Scanning.TwainX;

/// <summary>
/// Options for the TwainX scanner provider.
/// </summary>
public sealed class TwainXScannerProviderOptions {

    /// <summary>
    /// Gets or sets an explicit TWAIN DSM path.
    /// </summary>
    public string? DsmPath { get; set; }
}

/// <summary>
/// Scanner provider backed by Saraff.TwainX.
/// </summary>
public sealed class TwainXScannerProvider : IScannerProvider {

    private static readonly string[] UnixDsmCandidates = {
        "/usr/local/lib/libtwaindsm.so",
        "/usr/lib/libtwaindsm.so",
        "/usr/lib/x86_64-linux-gnu/libtwaindsm.so",
        "/usr/lib64/libtwaindsm.so",
    };

    private readonly TwainXScannerProviderOptions _options;
    private volatile bool _disabled;

    /// <summary>
    /// Initializes a new TwainX scanner provider.
    /// </summary>
    public TwainXScannerProvider(TwainXScannerProviderOptions? options = null) {
        this._options = options ?? new TwainXScannerProviderOptions();
    }

    /// <inheritdoc/>
    public string Id => "twainx";

    /// <inheritdoc/>
    public bool IsAvailable {
        get {
            if (this._disabled) {
                return false;
            }
            string? dsmPath = this.ResolveDsmPath();
            return dsmPath != null && File.Exists(dsmPath);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(
        CancellationToken cancellationToken = default) {

        if (this._disabled) {
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии после предыдущей ошибки.");
        }

        string? dsmPath = this.ResolveDsmPath();
        try {
            return await StaThreadRunner.RunAsync(() => {
            try {
            using var twain = new TwainXType();
            if (!string.IsNullOrWhiteSpace(dsmPath)) {
                twain.DsmPath = dsmPath!;
            }
            twain.OpenDSM();
            var devices = new List<ScannerDevice>(twain.SourcesCount);
            for (int i = 0; i < twain.SourcesCount; i++) {
                devices.Add(new ScannerDevice(
                    i.ToString(CultureInfo.InvariantCulture),
                    twain.GetSourceProductName(i)));
            }
            twain.CloseDSM();
            return (IReadOnlyList<ScannerDevice>)devices;
            } catch (Exception exception) {
                throw new InvalidOperationException(
                    "TWAIN enumeration failed: " + exception.GetType().FullName + ": " + exception.Message,
                    exception);
            }
            }, cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) {
            this.Disable();
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии: " + exception.Message, exception);
        }
    }

    /// <inheritdoc/>
    public async Task<ScannerCapabilities> GetCapabilitiesAsync(
        ScannerDevice device,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        if (this._disabled) {
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии после предыдущей ошибки.");
        }
        if (!int.TryParse(device.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceIndex)) {
            throw new ArgumentException("The device identifier is not a TwainX source index.", nameof(device));
        }
        cancellationToken.ThrowIfCancellationRequested();

        string? dsmPath = this.ResolveDsmPath();
        try {
            return await StaThreadRunner.RunAsync(() => {
                using var twain = new TwainXType();
                if (!string.IsNullOrWhiteSpace(dsmPath)) {
                    twain.DsmPath = dsmPath!;
                }

                bool dsmOpened = false;
                bool sourceOpened = false;
                try {
                    twain.OpenDSM();
                    dsmOpened = true;
                    if (sourceIndex < 0 || sourceIndex >= twain.SourcesCount) {
                        throw new InvalidOperationException(
                            "TWAIN source index " + sourceIndex.ToString(CultureInfo.InvariantCulture)
                            + " is out of range.");
                    }
                    twain.SourceIndex = sourceIndex;
                    twain.OpenDataSource();
                    sourceOpened = true;
                    return QueryCapabilitiesCore(twain);
                } catch (Exception exception) {
                    throw new InvalidOperationException(
                        "TWAIN capability query failed: " + exception.GetType().FullName + ": " + exception.Message,
                        exception);
                } finally {
                    if (sourceOpened) {
                        try {
                            twain.CloseDataSource();
                        } catch (Exception) {
                        }
                    }
                    if (dsmOpened) {
                        try {
                            twain.CloseDSM();
                        } catch (Exception) {
                        }
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) {
            throw new InvalidOperationException(
                "Не удалось получить возможности TwainX: " + exception.Message, exception);
        }
    }

    /// <inheritdoc/>
    public Task<IScanSession> OpenAsync(
        ScannerDevice device,
        ScanSettings settings,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }
        if (this._disabled) {
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии после предыдущей ошибки.");
        }
        if (!int.TryParse(device.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceIndex)) {
            throw new ArgumentException("The device identifier is not a TwainX source index.", nameof(device));
        }
        cancellationToken.ThrowIfCancellationRequested();

        string? dsmPath = this.ResolveDsmPath();
        var session = new TwainXAcquisitionSession(new TwainXAcquireOptions {
            ShowUI = settings.ShowUi,
            ModalUI = settings.ShowUi,
            DsmPath = dsmPath,
            MaxImages = settings.MaxPages > 0 ? settings.MaxPages : null,
            DisableAfterAcquire = settings.MaxPages <= 1,
        });
        return Task.FromResult<IScanSession>(
            new TwainXScanSession(session, sourceIndex, settings, this.Disable));
    }

    private static ScannerCapabilities QueryCapabilitiesCore(TwainXType twain) {
        TwQC xResolutionSupport = GetCapabilitySupport(twain, TwCap.XResolution);
        TwQC yResolutionSupport = GetCapabilitySupport(twain, TwCap.YResolution);
        bool supportsXDpi = HasCapabilityOperations(xResolutionSupport, TwQC.Get, TwQC.Set);
        bool supportsYDpi = HasCapabilityOperations(yResolutionSupport, TwQC.Get, TwQC.Set);
        TwCap? dpiCapability = supportsXDpi
            ? TwCap.XResolution
            : supportsYDpi
                ? TwCap.YResolution
                : null;

        IReadOnlyList<int> supportedDpi = Array.Empty<int>();
        int? currentDpi = null;
        int? defaultDpi = null;
        if (dpiCapability.HasValue) {
            IReadOnlyList<int> xDpi = supportsXDpi
                ? ExtractDpiValues(GetCapabilityValue(twain, TwCap.XResolution, CapabilityReadMode.Get))
                : Array.Empty<int>();
            IReadOnlyList<int> yDpi = supportsYDpi
                ? ExtractDpiValues(GetCapabilityValue(twain, TwCap.YResolution, CapabilityReadMode.Get))
                : Array.Empty<int>();
            if (supportsXDpi && supportsYDpi) {
                supportedDpi = ScannerCapabilityNormalizer.IntersectDpiValues(xDpi, yDpi);
            } else {
                supportedDpi = supportsXDpi ? xDpi : yDpi;
            }
            object? dpiCurrent = GetCapabilityValue(twain, dpiCapability.Value, CapabilityReadMode.GetCurrent);
            object? dpiDefault = GetCapabilityValue(twain, dpiCapability.Value, CapabilityReadMode.GetDefault);
            currentDpi = ScannerCapabilityNormalizer.NormalizeDpi(ExtractSingleNumber(dpiCurrent));
            defaultDpi = ScannerCapabilityNormalizer.NormalizeDpi(ExtractSingleNumber(dpiDefault));
        }

        TwQC pixelTypeSupport = GetCapabilitySupport(twain, TwCap.IPixelType);
        IReadOnlyList<ScanPixelType> supportedPixelTypes = Array.Empty<ScanPixelType>();
        ScanPixelType? currentPixelType = null;
        ScanPixelType? defaultPixelType = null;
        if (HasCapabilityOperations(pixelTypeSupport, TwQC.Get, TwQC.Set)) {
            object? pixelTypeValues = GetCapabilityValue(twain, TwCap.IPixelType, CapabilityReadMode.Get);
            supportedPixelTypes = ExtractPixelTypes(pixelTypeValues);
            object? pixelTypeCurrent = GetCapabilityValue(twain, TwCap.IPixelType, CapabilityReadMode.GetCurrent);
            object? pixelTypeDefault = GetCapabilityValue(twain, TwCap.IPixelType, CapabilityReadMode.GetDefault);
            currentPixelType = ExtractPixelType(pixelTypeCurrent);
            defaultPixelType = ExtractPixelType(pixelTypeDefault);
        }

        TwQC pageSizeSupport = GetCapabilitySupport(twain, TwCap.SupportedSizes);
        IReadOnlyList<ScanPageSize> supportedPageSizes = Array.Empty<ScanPageSize>();
        ScanPageSize? currentPageSize = null;
        ScanPageSize? defaultPageSize = null;
        if (HasCapabilityOperations(pageSizeSupport, TwQC.Get, TwQC.Set)) {
            object? pageSizeValues = GetCapabilityValue(twain, TwCap.SupportedSizes, CapabilityReadMode.Get);
            supportedPageSizes = ExtractPageSizes(pageSizeValues);
            object? pageSizeCurrent = GetCapabilityValue(twain, TwCap.SupportedSizes, CapabilityReadMode.GetCurrent);
            object? pageSizeDefault = GetCapabilityValue(twain, TwCap.SupportedSizes, CapabilityReadMode.GetDefault);
            currentPageSize = ExtractPageSize(pageSizeCurrent);
            defaultPageSize = ExtractPageSize(pageSizeDefault);
        }

        TwQC brightnessSupport = GetCapabilitySupport(twain, TwCap.Brightness);
        ScanValueRange? brightness = null;
        if (HasCapabilityOperations(brightnessSupport, TwQC.Get, TwQC.Set)) {
            object? values = GetCapabilityValue(twain, TwCap.Brightness, CapabilityReadMode.Get);
            object? current = GetCapabilityValue(twain, TwCap.Brightness, CapabilityReadMode.GetCurrent);
            object? defaultValue = GetCapabilityValue(twain, TwCap.Brightness, CapabilityReadMode.GetDefault);
            brightness = ExtractValueRange(values, current, defaultValue);
        }

        TwQC contrastSupport = GetCapabilitySupport(twain, TwCap.Contrast);
        ScanValueRange? contrast = null;
        if (HasCapabilityOperations(contrastSupport, TwQC.Get, TwQC.Set)) {
            object? values = GetCapabilityValue(twain, TwCap.Contrast, CapabilityReadMode.Get);
            object? current = GetCapabilityValue(twain, TwCap.Contrast, CapabilityReadMode.GetCurrent);
            object? defaultValue = GetCapabilityValue(twain, TwCap.Contrast, CapabilityReadMode.GetDefault);
            contrast = ExtractValueRange(values, current, defaultValue);
        }

        TwQC feederSupport = GetCapabilitySupport(twain, TwCap.FeederEnabled);
        bool supportsAdf = HasCapabilityOperations(feederSupport, TwQC.Get, TwQC.Set);

        TwQC duplexSupport = GetCapabilitySupport(twain, TwCap.DuplexEnabled);
        bool supportsDuplex = HasCapabilityOperations(duplexSupport, TwQC.Get, TwQC.Set)
            && SupportsActualDuplex(twain);

        TwQC maxPagesSupport = GetCapabilitySupport(twain, TwCap.XferCount);
        bool supportsMaxPages = (maxPagesSupport & TwQC.Set) == TwQC.Set;

        bool supportsHideUi = SupportsHideUi(twain);

        return new ScannerCapabilities {
            SupportedDpi = supportedDpi,
            CurrentDpi = currentDpi,
            DefaultDpi = defaultDpi,
            SupportedPixelTypes = supportedPixelTypes,
            CurrentPixelType = currentPixelType,
            DefaultPixelType = defaultPixelType,
            SupportedPageSizes = supportedPageSizes,
            CurrentPageSize = currentPageSize,
            DefaultPageSize = defaultPageSize,
            Brightness = brightness,
            Contrast = contrast,
            SupportsDuplex = supportsDuplex,
            SupportsAdf = supportsAdf,
            SupportsMaxPages = supportsMaxPages,
            SupportsHideUi = supportsHideUi,
        };
    }

    private enum CapabilityReadMode {
        Get,
        GetCurrent,
        GetDefault,
    }

    private static TwQC GetCapabilitySupport(TwainXType twain, TwCap capability) {
        try {
            return twain.IsCapSupported(capability);
        } catch (Exception) {
            return 0;
        }
    }

    private static object? GetCapabilityValue(TwainXType twain, TwCap capability, CapabilityReadMode mode) {
        try {
            return mode switch {
                CapabilityReadMode.GetCurrent => twain.GetCurrentCap(capability),
                CapabilityReadMode.GetDefault => twain.GetDefaultCap(capability),
                _ => twain.GetCap(capability),
            };
        } catch (Exception) {
            return null;
        }
    }

    private static bool HasCapabilityOperations(TwQC support, TwQC operation1, TwQC operation2) {
        return (support & operation1) == operation1 && (support & operation2) == operation2;
    }

    private static bool SupportsActualDuplex(TwainXType twain) {
        TwQC support = GetCapabilitySupport(twain, TwCap.Duplex);
        if ((support & TwQC.Get) == 0) {
            return true;
        }
        object? value = GetCapabilityValue(twain, TwCap.Duplex, CapabilityReadMode.Get);
        if (value == null) {
            return true;
        }
        if (value is TwainXType.Enumeration enumeration) {
            for (int index = 0; index < enumeration.Count; index++) {
                if (TryConvertToInt64(enumeration[index], out long item) && item != 0) {
                    return true;
                }
            }
            return enumeration.Count == 0;
        }
        if (value is object[] array) {
            foreach (object? item in array) {
                if (TryConvertToInt64(item, out long number) && number != 0) {
                    return true;
                }
            }
            return array.Length == 0;
        }
        return !TryConvertToInt64(value, out long single) || single != 0;
    }

    private static bool SupportsHideUi(TwainXType twain) {
        TwQC support = GetCapabilitySupport(twain, TwCap.UIControllable);
        if ((support & TwQC.Get) == 0) {
            return false;
        }
        object? value = GetCapabilityValue(twain, TwCap.UIControllable, CapabilityReadMode.Get);
        if (value is bool boolean) {
            return boolean;
        }
        if (value is TwainXType.Enumeration enumeration) {
            for (int index = 0; index < enumeration.Count; index++) {
                if (TryConvertToInt64(enumeration[index], out long item) && item != 0) {
                    return true;
                }
            }
            return false;
        }
        if (value is object[] array) {
            foreach (object? item in array) {
                if (TryConvertToInt64(item, out long number) && number != 0) {
                    return true;
                }
            }
            return false;
        }
        return value != null && TryConvertToInt64(value, out long single) && single != 0;
    }

    private static IReadOnlyList<int> ExtractDpiValues(object? value) {
        if (value == null) {
            return Array.Empty<int>();
        }
        if (value is TwainXType.Range range) {
            return ScannerCapabilityNormalizer.ExpandDpiRange(
                ConvertToDouble(range.MinValue),
                ConvertToDouble(range.MaxValue),
                ConvertToDouble(range.StepSize));
        }
        if (value is TwainXType.Enumeration enumeration) {
            var items = new List<double>(enumeration.Count);
            for (int index = 0; index < enumeration.Count; index++) {
                items.Add(ConvertToDouble(enumeration[index]));
            }
            return ScannerCapabilityNormalizer.NormalizeDpiValues(items);
        }
        if (value is object[] array) {
            var items = new List<double>(array.Length);
            foreach (object? item in array) {
                items.Add(ConvertToDouble(item));
            }
            return ScannerCapabilityNormalizer.NormalizeDpiValues(items);
        }
        double single = ConvertToDouble(value);
        return ScannerCapabilityNormalizer.NormalizeDpiValues(new[] { single });
    }

    private static IReadOnlyList<ScanPixelType> ExtractPixelTypes(object? value) {
        if (value == null) {
            return Array.Empty<ScanPixelType>();
        }
        var result = new List<ScanPixelType>();
        if (value is TwainXType.Enumeration enumeration) {
            for (int index = 0; index < enumeration.Count; index++) {
                if (TryConvertToInt64(enumeration[index], out long item)
                    && ScannerCapabilityNormalizer.TryMapPixelType(item, out ScanPixelType pixelType)) {
                    result.Add(pixelType);
                }
            }
        } else if (value is object[] array) {
            foreach (object? item in array) {
                if (TryConvertToInt64(item, out long number)
                    && ScannerCapabilityNormalizer.TryMapPixelType(number, out ScanPixelType pixelType)) {
                    result.Add(pixelType);
                }
            }
        } else if (TryConvertToInt64(value, out long single)
            && ScannerCapabilityNormalizer.TryMapPixelType(single, out ScanPixelType mapped)) {
            result.Add(mapped);
        }
        return ScannerCapabilityNormalizer.NormalizePixelTypes(result);
    }

    private static ScanPixelType? ExtractPixelType(object? value) {
        if (value is TwainXType.Enumeration enumeration && enumeration.Count > 0) {
            value = enumeration[0];
        }
        if (value != null
            && TryConvertToInt64(value, out long number)
            && ScannerCapabilityNormalizer.TryMapPixelType(number, out ScanPixelType pixelType)) {
            return pixelType;
        }
        return null;
    }

    private static IReadOnlyList<ScanPageSize> ExtractPageSizes(object? value) {
        if (value == null) {
            return Array.Empty<ScanPageSize>();
        }
        var result = new List<ScanPageSize>();
        if (value is TwainXType.Enumeration enumeration) {
            for (int index = 0; index < enumeration.Count; index++) {
                if (TryConvertToInt64(enumeration[index], out long item)
                    && ScannerCapabilityNormalizer.TryMapPageSize(item, out ScanPageSize pageSize)) {
                    result.Add(pageSize);
                }
            }
        } else if (value is object[] array) {
            foreach (object? item in array) {
                if (TryConvertToInt64(item, out long number)
                    && ScannerCapabilityNormalizer.TryMapPageSize(number, out ScanPageSize pageSize)) {
                    result.Add(pageSize);
                }
            }
        } else if (TryConvertToInt64(value, out long single)
            && ScannerCapabilityNormalizer.TryMapPageSize(single, out ScanPageSize mapped)) {
            result.Add(mapped);
        } else if (value is string text
            && ScannerCapabilityNormalizer.TryParsePageSize(text, out ScanPageSize parsed)
            && parsed != ScanPageSize.Auto) {
            result.Add(parsed);
        }
        return ScannerCapabilityNormalizer.NormalizePageSizes(result);
    }

    private static ScanPageSize? ExtractPageSize(object? value) {
        if (value is TwainXType.Enumeration enumeration && enumeration.Count > 0) {
            value = enumeration[0];
        }
        if (value != null
            && TryConvertToInt64(value, out long number)
            && number > 0
            && ScannerCapabilityNormalizer.TryMapPageSize(number, out ScanPageSize pageSize)) {
            return pageSize;
        }
        if (value is string text
            && ScannerCapabilityNormalizer.TryParsePageSize(text, out ScanPageSize parsed)
            && parsed != ScanPageSize.Auto) {
            return parsed;
        }
        return null;
    }

    private static ScanValueRange? ExtractValueRange(
        object? values,
        object? current,
        object? defaultValue) {

        double? minimum = null;
        double? maximum = null;
        double? step = null;
        double? currentValue = null;
        double? defaultNumber = null;
        if (values is TwainXType.Range range) {
            minimum = ConvertToDouble(range.MinValue);
            maximum = ConvertToDouble(range.MaxValue);
            step = ConvertToDouble(range.StepSize);
            currentValue = ConvertToDouble(range.CurrentValue);
            defaultNumber = ConvertToDouble(range.DefaultValue);
        } else if (values is TwainXType.Enumeration enumeration) {
            var numbers = new List<double>(enumeration.Count);
            for (int index = 0; index < enumeration.Count; index++) {
                numbers.Add(ConvertToDouble(enumeration[index]));
            }
            SetMinMax(numbers, ref minimum, ref maximum, ref currentValue);
        } else if (values is object[] array) {
            var numbers = new List<double>(array.Length);
            foreach (object? item in array) {
                numbers.Add(ConvertToDouble(item));
            }
            SetMinMax(numbers, ref minimum, ref maximum, ref currentValue);
        } else {
            double? single = ExtractSingleNumber(values);
            if (single.HasValue) {
                minimum = single.Value;
                maximum = single.Value;
                currentValue = single.Value;
            }
        }
        double? currentOverride = ExtractSingleNumber(current);
        if (currentOverride.HasValue) {
            currentValue = currentOverride.Value;
        }
        double? defaultOverride = ExtractSingleNumber(defaultValue);
        if (defaultOverride.HasValue) {
            defaultNumber = defaultOverride.Value;
        }
        return ScannerCapabilityNormalizer.NormalizeRange(
            minimum,
            maximum,
            step,
            currentValue,
            defaultNumber);
    }

    private static void SetMinMax(
        IReadOnlyList<double> numbers,
        ref double? minimum,
        ref double? maximum,
        ref double? current) {

        if (numbers.Count == 0) {
            return;
        }
        double min = double.PositiveInfinity;
        double max = double.NegativeInfinity;
        for (int index = 0; index < numbers.Count; index++) {
            double number = numbers[index];
            if (double.IsNaN(number) || double.IsInfinity(number)) {
                continue;
            }
            if (number < min) {
                min = number;
            }
            if (number > max) {
                max = number;
            }
        }
        if (double.IsPositiveInfinity(min)) {
            return;
        }
        minimum = min;
        maximum = max;
        current = numbers[0];
    }

    private static double? ExtractSingleNumber(object? value) {
        if (value == null) {
            return null;
        }
        if (value is TwainXType.Enumeration enumeration && enumeration.Count > 0) {
            value = enumeration[0];
        }
        if (value is TwainXType.Range range) {
            return ConvertToDouble(range.CurrentValue);
        }
        if (value is object[] array && array.Length > 0) {
            return ConvertToDouble(array[0]);
        }
        if (value is bool boolean) {
            return boolean ? 1 : 0;
        }
        try {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        } catch (Exception) {
            return null;
        }
    }

    private static double ConvertToDouble(object? value) {
        if (value == null) {
            return double.NaN;
        }
        try {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        } catch (Exception) {
            return double.NaN;
        }
    }

    private static bool TryConvertToInt64(object? value, out long result) {
        if (value == null) {
            result = 0;
            return false;
        }
        try {
            result = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            return true;
        } catch (Exception) {
            result = 0;
            return false;
        }
    }

    private string? ResolveDsmPath() {
        if (!string.IsNullOrWhiteSpace(this._options.DsmPath)) {
            return this._options.DsmPath!;
        }
        if (OperatingSystem.IsWindows()) {
            string path = Path.Combine(System.Environment.SystemDirectory, "TWAINDSM.dll");
            return File.Exists(path) ? path : null;
        }
        foreach (string candidate in UnixDsmCandidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }

    private void Disable() {
        this._disabled = true;
    }

    private sealed class TwainXScanSession : IScanSession {

        private readonly TwainXAcquisitionSession _session;
        private readonly int _sourceIndex;
        private readonly ScanSettings _settings;
        private readonly Action _disable;
        private readonly List<Stream> _ownedStreams = new();
        private TwainXAcquisitionResult? _result;
        private int _pageIndex;
        private bool _disposed;

        public TwainXScanSession(
            TwainXAcquisitionSession session,
            int sourceIndex,
            ScanSettings settings,
            Action disable) {

            this._session = session;
            this._sourceIndex = sourceIndex;
            this._settings = settings;
            this._disable = disable;
        }

        public async Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default) {
            if (this._disposed) {
                throw new ObjectDisposedException(nameof(TwainXScanSession));
            }
            try {
                if (this._result == null) {
                    this._result = await this._session.AcquireAsync(
                        twain => this.Configure(twain),
                        cancellationToken).ConfigureAwait(false);
                }
                if (this._pageIndex >= this._result.Streams.Count) {
                    return null;
                }

                Stream stream = EnsureSeekable(this._result.Streams[this._pageIndex]);
                this._pageIndex++;
                (string extension, string contentType) = DetectFormat(stream);
                return new ScannedPage(
                    stream,
                    "scan" + extension,
                    contentType);
            } catch (OperationCanceledException) {
                throw;
            } catch (ObjectDisposedException) {
                throw;
            } catch (Exception) {
                this._disable();
                throw;
            }
        }

        public ValueTask DisposeAsync() {
            if (this._disposed) {
                return ValueTask.CompletedTask;
            }
            this._disposed = true;
            this._result?.Dispose();
            this._result = null;
            foreach (Stream stream in this._ownedStreams) {
                stream.Dispose();
            }
            this._ownedStreams.Clear();
            this._session.Dispose();
            return ValueTask.CompletedTask;
        }

        private void Configure(TwainXType twain) {
            if (twain.SourceIndex != this._sourceIndex) {
                twain.CloseDataSource();
                twain.SourceIndex = this._sourceIndex;
                twain.OpenDataSource();
            }

            TrySet(twain.Capabilities.XResolution, (float)this._settings.Dpi);
            TrySet(twain.Capabilities.YResolution, (float)this._settings.Dpi);
            TrySet(twain.Capabilities.PixelType, this._settings.PixelType switch {
                ScanPixelType.Color => TwPixelType.RGB,
                ScanPixelType.Gray => TwPixelType.Gray,
                _ => TwPixelType.BW,
            });
            TrySet(twain.Capabilities.FeederEnabled, this._settings.UseAdf);
            TrySet(twain.Capabilities.AutoFeed, this._settings.UseAdf);
            TrySet(twain.Capabilities.DuplexEnabled, this._settings.Duplex);
            TrySet(twain.Capabilities.XferMech, TwSX.Native);
            if (this._settings.MaxPages > 0 && this._settings.MaxPages <= short.MaxValue) {
                TrySet(twain.Capabilities.XferCount, (short)this._settings.MaxPages);
            }
            if (this._settings.PageSize != ScanPageSize.Auto) {
                TrySet(twain.Capabilities.SupportedSizes, (TwSS)(ushort)this._settings.PageSize);
            }
            if (this._settings.Brightness.HasValue && IsFinite(this._settings.Brightness.Value)) {
                TrySet(twain.Capabilities.Brightness, (float)this._settings.Brightness.Value);
            }
            if (this._settings.Contrast.HasValue && IsFinite(this._settings.Contrast.Value)) {
                TrySet(twain.Capabilities.Contrast, (float)this._settings.Contrast.Value);
            }
        }

        private static bool IsFinite(double value) {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        private static void TrySet<T>(ICapability<T> capability, T value) {
            if (capability.IsSupported(TwQC.Set)) {
                capability.Set(value);
            }
        }

        private Stream EnsureSeekable(Stream stream) {
            if (stream.CanSeek) {
                return stream;
            }
            var copy = new MemoryStream();
            try {
                stream.CopyTo(copy);
                copy.Position = 0;
            } catch {
                copy.Dispose();
                throw;
            } finally {
                stream.Dispose();
            }
            this._ownedStreams.Add(copy);
            return copy;
        }

        private static (string Extension, string ContentType) DetectFormat(Stream stream) {
            long position = stream.CanSeek ? stream.Position : 0;
            Span<byte> header = stackalloc byte[8];
            int read = 0;
            if (stream.CanSeek) {
                read = stream.Read(header);
                stream.Position = position;
            }

            if (read >= 4) {
                if ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00)
                    || (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)) {
                    return (".tif", "image/tiff");
                }
                if (header[0] == 0x42 && header[1] == 0x4D) {
                    return (".bmp", "image/bmp");
                }
                if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) {
                    return (".png", "image/png");
                }
                if (header[0] == 0xFF && header[1] == 0xD8) {
                    return (".jpg", "image/jpeg");
                }
            }
            return (".bin", "application/octet-stream");
        }
    }
}
