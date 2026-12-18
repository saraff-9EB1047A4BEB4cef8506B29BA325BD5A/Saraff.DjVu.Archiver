using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.Twain.Aux.Client;
using Saraff.Twain.Aux.Contracts;
using Saraff.Twain.Aux.Rpc;

namespace Saraff.DjVu.Archiver.Scanning.Twain;

/// <summary>
/// Options for the out-of-process TWAIN provider.
/// </summary>
public sealed class TwainAuxScannerProviderOptions {

    /// <summary>
    /// Gets or sets the host executable or directory.
    /// </summary>
    public string? HostPath { get; set; }
}

/// <summary>
/// Windows scanner provider backed by Saraff.Twain and Saraff.Twain.Aux.
/// </summary>
public sealed class TwainAuxScannerProvider : IScannerProvider {

    private const string HostFileName = "Saraff.DjVu.Archiver.Scanning.Twain.Host.exe";
    private readonly TwainAuxScannerProviderOptions _options;
    private readonly ConcurrentDictionary<string, DeviceSelection> _selections =
        new ConcurrentDictionary<string, DeviceSelection>(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new TWAIN Aux provider.
    /// </summary>
    public TwainAuxScannerProvider(TwainAuxScannerProviderOptions? options = null) {
        this._options = options ?? new TwainAuxScannerProviderOptions();
    }

    /// <inheritdoc/>
    public string Id => "twain-aux";

    /// <inheritdoc/>
    public bool IsAvailable => OperatingSystem.IsWindows() && this.ResolveHostCandidates().Count != 0;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(
        CancellationToken cancellationToken = default) {

        IReadOnlyList<HostCandidate> candidates = this.ResolveHostCandidates();
        if (candidates.Count == 0) {
            throw new InvalidOperationException(
                "TWAIN Aux host was not found. Set SARAFF_TWAIN_AUX_HOST or pass HostPath.");
        }

        var errors = new List<string>();
        bool anyHostSucceeded = false;
        foreach (HostCandidate candidate in candidates) {
            cancellationToken.ThrowIfCancellationRequested();
            TwainAuxClient? client = null;
            try {
                client = await ConnectAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
                await client.OpenDsmAsync(cancellationToken).ConfigureAwait(false);
                SourceInfo[] sources;
                try {
                    sources = await client.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
                } finally {
                    try {
                        await client.CloseDsmAsync(cancellationToken).ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }

                anyHostSucceeded = true;
                if (sources.Length == 0) {
                    continue;
                }

                string hostPath = Path.GetFullPath(candidate.Path);
                var devices = new ScannerDevice[sources.Length];
                for (int index = 0; index < sources.Length; index++) {
                    SourceInfo source = sources[index];
                    string id = Guid.NewGuid().ToString("N");
                    this._selections[id] = new DeviceSelection(
                        hostPath,
                        source.Index,
                        CreateIdentity(source));
                    devices[index] = new ScannerDevice(id, source.ProductName);
                }
                return devices;
            } catch (OperationCanceledException) {
                throw;
            } catch (Exception exception) {
                errors.Add(candidate.Label + ": " + exception.Message);
            } finally {
                if (client != null) {
                    try {
                        await client.DisposeAsync().ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }
            }
        }

        if (anyHostSucceeded) {
            return Array.Empty<ScannerDevice>();
        }

        throw new InvalidOperationException(
            "Не удалось открыть TWAIN DSM ни одним host. " + string.Join(" | ", errors));
    }

    /// <inheritdoc/>
    public async Task<IScanSession> OpenAsync(
        ScannerDevice device,
        ScanSettings settings,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }

        IReadOnlyList<HostCandidate> candidates = this.ResolveHostCandidates();
        if (candidates.Count == 0) {
            throw new InvalidOperationException(
                "TWAIN Aux host was not found. Set SARAFF_TWAIN_AUX_HOST or pass HostPath.");
        }

        if (this._selections.TryGetValue(device.Id, out DeviceSelection? selection)) {
            HostCandidate? target = FindHostCandidate(candidates, selection.HostPath);
            if (target == null) {
                throw new InvalidOperationException(
                    "The selected TWAIN host is no longer available: " + selection.HostPath);
            }

            var errors = new List<string>();
            try {
                return await OpenSelectionAsync(target, selection, settings, cancellationToken).ConfigureAwait(false);
            } catch (OperationCanceledException) {
                throw;
            } catch (Exception exception) {
                errors.Add(target.Label + ": " + exception.Message);
            }

            throw new InvalidOperationException(
                "Не удалось открыть TWAIN DSM ни одним host. " + string.Join(" | ", errors));
        }

        if (!int.TryParse(device.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceIndex)
            || sourceIndex < 0) {
            throw new ArgumentException("The device identifier is not a TWAIN source selection.", nameof(device));
        }

        var legacyErrors = new List<string>();
        DeviceSelection? legacySelection = await FindLegacySelectionAsync(
            sourceIndex,
            candidates,
            legacyErrors,
            cancellationToken).ConfigureAwait(false);
        if (legacySelection != null) {
            HostCandidate? target = FindHostCandidate(candidates, legacySelection.HostPath);
            if (target != null) {
                try {
                    return await OpenSelectionAsync(target, legacySelection, settings, cancellationToken)
                        .ConfigureAwait(false);
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception exception) {
                    legacyErrors.Add(target.Label + ": " + exception.Message);
                }
            }
        }

        if (legacyErrors.Count == 0) {
            legacyErrors.Add(
                "TWAIN source " + sourceIndex.ToString(CultureInfo.InvariantCulture) + " was not found on any host.");
        }
        throw new InvalidOperationException(
            "Не удалось открыть TWAIN DSM ни одним host. " + string.Join(" | ", legacyErrors));
    }

    /// <inheritdoc/>
    public async Task<ScannerCapabilities> GetCapabilitiesAsync(
        ScannerDevice device,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }

        IReadOnlyList<HostCandidate> candidates = this.ResolveHostCandidates();
        if (candidates.Count == 0) {
            throw new InvalidOperationException(
                "TWAIN Aux host was not found. Set SARAFF_TWAIN_AUX_HOST or pass HostPath.");
        }

        if (this._selections.TryGetValue(device.Id, out DeviceSelection? selection)) {
            HostCandidate? target = FindHostCandidate(candidates, selection.HostPath);
            if (target == null) {
                throw new InvalidOperationException(
                    "The selected TWAIN host is no longer available: " + selection.HostPath);
            }
            return await QueryCapabilitiesAsync(target, selection, cancellationToken).ConfigureAwait(false);
        }

        if (!int.TryParse(device.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceIndex)
            || sourceIndex < 0) {
            throw new ArgumentException("The device identifier is not a TWAIN source selection.", nameof(device));
        }

        var legacyErrors = new List<string>();
        DeviceSelection? legacySelection = await FindLegacySelectionAsync(
            sourceIndex,
            candidates,
            legacyErrors,
            cancellationToken).ConfigureAwait(false);
        if (legacySelection != null) {
            HostCandidate? target = FindHostCandidate(candidates, legacySelection.HostPath);
            if (target != null) {
                try {
                    return await QueryCapabilitiesAsync(target, legacySelection, cancellationToken)
                        .ConfigureAwait(false);
                } catch (OperationCanceledException) {
                    throw;
                } catch (Exception exception) {
                    legacyErrors.Add(target.Label + ": " + exception.Message);
                }
            }
        }

        if (legacyErrors.Count == 0) {
            legacyErrors.Add(
                "TWAIN source " + sourceIndex.ToString(CultureInfo.InvariantCulture) + " was not found on any host.");
        }
        throw new InvalidOperationException(
            "Не удалось получить возможности TWAIN-источника. " + string.Join(" | ", legacyErrors));
    }

    private static async Task<ScannerCapabilities> QueryCapabilitiesAsync(
        HostCandidate candidate,
        DeviceSelection selection,
        CancellationToken cancellationToken) {

        TwainAuxClient? client = null;
        int? previousDefaultSource = null;
        try {
            client = await ConnectAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
            await client.OpenDsmAsync(cancellationToken).ConfigureAwait(false);
            previousDefaultSource = await GetDefaultSourceIndexAsync(client, cancellationToken).ConfigureAwait(false);
            SourceInfo[] sources = await client.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
            SourceInfo? source = FindSelectedSource(sources, selection);
            if (source == null) {
                throw new InvalidOperationException(
                    "The selected TWAIN source is not available on host " + candidate.Label + ".");
            }

            await client.Host.SetDefaultSourceAsync(
                new SetSourceRequest { Index = source.Index },
                cancellationToken).ConfigureAwait(false);
            if (!await client.OpenDataSourceAsync(cancellationToken).ConfigureAwait(false)) {
                throw new InvalidOperationException("Failed to open TWAIN data source " + source.Index + ".");
            }

            return await QueryCapabilitiesCoreAsync(client, cancellationToken).ConfigureAwait(false);
        } finally {
            if (client != null) {
                try {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await client.CloseDataSourceAsync(timeout.Token).ConfigureAwait(false);
                } catch (Exception) {
                }
                if (previousDefaultSource.HasValue) {
                    try {
                        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                        await client.Host.SetDefaultSourceAsync(
                            new SetSourceRequest { Index = previousDefaultSource.Value },
                            timeout.Token).ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }
                try {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                    await client.CloseDsmAsync(timeout.Token).ConfigureAwait(false);
                } catch (Exception) {
                }
                try {
                    await client.DisposeAsync().ConfigureAwait(false);
                } catch (Exception) {
                }
            }
        }
    }

    private static async Task<int?> GetDefaultSourceIndexAsync(
        TwainAuxClient client,
        CancellationToken cancellationToken) {

        try {
            return await client.Host.GetDefaultSourceAsync(new EmptyRequest(), cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception) {
            return null;
        }
    }

    private static async Task<ScannerCapabilities> QueryCapabilitiesCoreAsync(
        TwainAuxClient client,
        CancellationToken cancellationToken) {

        const int qcGet = 0x0001;
        const int qcSet = 0x0002;

        int xResolutionSupport = await GetCapabilitySupportAsync(client, "XResolution", cancellationToken)
            .ConfigureAwait(false);
        int yResolutionSupport = await GetCapabilitySupportAsync(client, "YResolution", cancellationToken)
            .ConfigureAwait(false);
        bool supportsXDpi = HasCapabilityOperations(xResolutionSupport, qcGet, qcSet);
        bool supportsYDpi = HasCapabilityOperations(yResolutionSupport, qcGet, qcSet);
        string? dpiCapability = supportsXDpi
            ? "XResolution"
            : supportsYDpi
                ? "YResolution"
                : null;

        IReadOnlyList<int> supportedDpi = Array.Empty<int>();
        int? currentDpi = null;
        int? defaultDpi = null;
        if (dpiCapability != null) {
            IReadOnlyList<int> xDpi = supportsXDpi
                ? await GetDpiValuesAsync(client, "XResolution", cancellationToken).ConfigureAwait(false)
                : Array.Empty<int>();
            IReadOnlyList<int> yDpi = supportsYDpi
                ? await GetDpiValuesAsync(client, "YResolution", cancellationToken).ConfigureAwait(false)
                : Array.Empty<int>();
            if (supportsXDpi && supportsYDpi) {
                supportedDpi = ScannerCapabilityNormalizer.IntersectDpiValues(xDpi, yDpi);
            } else {
                supportedDpi = supportsXDpi ? xDpi : yDpi;
            }
            CapabilityValue? dpiCurrent = await GetCapabilityValueAsync(
                client,
                dpiCapability,
                CapabilityOperation.GetCurrent,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? dpiDefault = await GetCapabilityValueAsync(
                client,
                dpiCapability,
                CapabilityOperation.GetDefault,
                cancellationToken).ConfigureAwait(false);
            currentDpi = ScannerCapabilityNormalizer.NormalizeDpi(ExtractSingleNumber(dpiCurrent));
            defaultDpi = ScannerCapabilityNormalizer.NormalizeDpi(ExtractSingleNumber(dpiDefault));
        }

        int pixelTypeSupport = await GetCapabilitySupportAsync(client, "IPixelType", cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<ScanPixelType> supportedPixelTypes = Array.Empty<ScanPixelType>();
        ScanPixelType? currentPixelType = null;
        ScanPixelType? defaultPixelType = null;
        if (HasCapabilityOperations(pixelTypeSupport, qcGet, qcSet)) {
            CapabilityValue? pixelTypeValues = await GetCapabilityValueAsync(
                client,
                "IPixelType",
                CapabilityOperation.Get,
                cancellationToken).ConfigureAwait(false);
            supportedPixelTypes = ExtractPixelTypes(pixelTypeValues);
            CapabilityValue? pixelTypeCurrent = await GetCapabilityValueAsync(
                client,
                "IPixelType",
                CapabilityOperation.GetCurrent,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? pixelTypeDefault = await GetCapabilityValueAsync(
                client,
                "IPixelType",
                CapabilityOperation.GetDefault,
                cancellationToken).ConfigureAwait(false);
            currentPixelType = ExtractPixelType(pixelTypeCurrent);
            defaultPixelType = ExtractPixelType(pixelTypeDefault);
        }

        int pageSizeSupport = await GetCapabilitySupportAsync(client, "SupportedSizes", cancellationToken)
            .ConfigureAwait(false);
        IReadOnlyList<ScanPageSize> supportedPageSizes = Array.Empty<ScanPageSize>();
        ScanPageSize? currentPageSize = null;
        ScanPageSize? defaultPageSize = null;
        if (HasCapabilityOperations(pageSizeSupport, qcGet, qcSet)) {
            CapabilityValue? pageSizeValues = await GetCapabilityValueAsync(
                client,
                "SupportedSizes",
                CapabilityOperation.Get,
                cancellationToken).ConfigureAwait(false);
            supportedPageSizes = ExtractPageSizes(pageSizeValues);
            CapabilityValue? pageSizeCurrent = await GetCapabilityValueAsync(
                client,
                "SupportedSizes",
                CapabilityOperation.GetCurrent,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? pageSizeDefault = await GetCapabilityValueAsync(
                client,
                "SupportedSizes",
                CapabilityOperation.GetDefault,
                cancellationToken).ConfigureAwait(false);
            currentPageSize = ExtractPageSize(pageSizeCurrent);
            defaultPageSize = ExtractPageSize(pageSizeDefault);
        }

        int brightnessSupport = await GetCapabilitySupportAsync(client, "Brightness", cancellationToken)
            .ConfigureAwait(false);
        ScanValueRange? brightness = null;
        if (HasCapabilityOperations(brightnessSupport, qcGet, qcSet)) {
            CapabilityValue? values = await GetCapabilityValueAsync(
                client,
                "Brightness",
                CapabilityOperation.Get,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? current = await GetCapabilityValueAsync(
                client,
                "Brightness",
                CapabilityOperation.GetCurrent,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? defaultValue = await GetCapabilityValueAsync(
                client,
                "Brightness",
                CapabilityOperation.GetDefault,
                cancellationToken).ConfigureAwait(false);
            brightness = ExtractValueRange(values, current, defaultValue);
        }

        int contrastSupport = await GetCapabilitySupportAsync(client, "Contrast", cancellationToken)
            .ConfigureAwait(false);
        ScanValueRange? contrast = null;
        if (HasCapabilityOperations(contrastSupport, qcGet, qcSet)) {
            CapabilityValue? values = await GetCapabilityValueAsync(
                client,
                "Contrast",
                CapabilityOperation.Get,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? current = await GetCapabilityValueAsync(
                client,
                "Contrast",
                CapabilityOperation.GetCurrent,
                cancellationToken).ConfigureAwait(false);
            CapabilityValue? defaultValue = await GetCapabilityValueAsync(
                client,
                "Contrast",
                CapabilityOperation.GetDefault,
                cancellationToken).ConfigureAwait(false);
            contrast = ExtractValueRange(values, current, defaultValue);
        }

        int feederSupport = await GetCapabilitySupportAsync(client, "FeederEnabled", cancellationToken)
            .ConfigureAwait(false);
        bool supportsAdf = HasCapabilityOperations(feederSupport, qcGet, qcSet);

        int duplexSupport = await GetCapabilitySupportAsync(client, "DuplexEnabled", cancellationToken)
            .ConfigureAwait(false);
        bool supportsDuplex = HasCapabilityOperations(duplexSupport, qcGet, qcSet)
            && await SupportsActualDuplexAsync(client, cancellationToken).ConfigureAwait(false);

        int maxPagesSupport = await GetCapabilitySupportAsync(client, "XferCount", cancellationToken)
            .ConfigureAwait(false);
        bool supportsMaxPages = (maxPagesSupport & qcSet) == qcSet;

        bool supportsHideUi = await SupportsHideUiAsync(client, cancellationToken).ConfigureAwait(false);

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

    private static async Task<int> GetCapabilitySupportAsync(
        TwainAuxClient client,
        string name,
        CancellationToken cancellationToken) {

        try {
            return await client.Host.IsCapabilitySupportedAsync(
                new CapabilityRequest { Name = name },
                cancellationToken).ConfigureAwait(false);
        } catch (TwainRemoteException) {
            return 0;
        }
    }

    private static async Task<CapabilityValue?> GetCapabilityValueAsync(
        TwainAuxClient client,
        string name,
        CapabilityOperation operation,
        CancellationToken cancellationToken) {

        try {
            return await client.Host.GetCapabilityAsync(
                new CapabilityRequest { Name = name, Operation = operation },
                cancellationToken).ConfigureAwait(false);
        } catch (TwainRemoteException) {
            return null;
        }
    }

    private static async Task<IReadOnlyList<int>> GetDpiValuesAsync(
        TwainAuxClient client,
        string name,
        CancellationToken cancellationToken) {

        CapabilityValue? values = await GetCapabilityValueAsync(
            client,
            name,
            CapabilityOperation.Get,
            cancellationToken).ConfigureAwait(false);
        return ExtractDpiValues(values);
    }

    private static async Task<bool> SupportsActualDuplexAsync(
        TwainAuxClient client,
        CancellationToken cancellationToken) {

        int duplexSupport = await GetCapabilitySupportAsync(client, "Duplex", cancellationToken)
            .ConfigureAwait(false);
        if ((duplexSupport & 0x0001) == 0) {
            return true;
        }
        CapabilityValue? duplexValues = await GetCapabilityValueAsync(
            client,
            "Duplex",
            CapabilityOperation.Get,
            cancellationToken).ConfigureAwait(false);
        if (duplexValues == null) {
            return true;
        }
        long[]? values = duplexValues.ArrayValues;
        if (values != null && values.Length != 0) {
            foreach (long value in values) {
                if (value != 0) {
                    return true;
                }
            }
            return false;
        }
        if (duplexValues.IntValue.HasValue) {
            return duplexValues.IntValue.Value != 0;
        }
        if (duplexValues.BoolValue.HasValue) {
            return duplexValues.BoolValue.Value;
        }
        return true;
    }

    private static async Task<bool> SupportsHideUiAsync(
        TwainAuxClient client,
        CancellationToken cancellationToken) {

        int support = await GetCapabilitySupportAsync(client, "UIControllable", cancellationToken)
            .ConfigureAwait(false);
        if ((support & 0x0001) == 0) {
            return false;
        }
        CapabilityValue? value = await GetCapabilityValueAsync(
            client,
            "UIControllable",
            CapabilityOperation.Get,
            cancellationToken).ConfigureAwait(false);
        if (value == null) {
            return false;
        }
        if (value.Kind == CapabilityValueKind.Bool && value.BoolValue.HasValue) {
            return value.BoolValue.Value;
        }
        if (value.IntValue.HasValue) {
            return value.IntValue.Value != 0;
        }
        if (value.ArrayValues != null && value.ArrayValues.Length != 0) {
            foreach (long item in value.ArrayValues) {
                if (item != 0) {
                    return true;
                }
            }
            return false;
        }
        return false;
    }

    private static bool HasCapabilityOperations(int support, int operation1, int operation2) {
        return (support & operation1) == operation1 && (support & operation2) == operation2;
    }

    private static IReadOnlyList<int> ExtractDpiValues(CapabilityValue? value) {
        if (value == null) {
            return Array.Empty<int>();
        }
        if (value.Kind == CapabilityValueKind.Range && value.Range != null) {
            return ScannerCapabilityNormalizer.ExpandDpiRange(
                value.Range.Minimum,
                value.Range.Maximum,
                value.Range.Step);
        }

        var rawValues = new List<double>();
        if (value.ArrayValues != null) {
            foreach (long item in value.ArrayValues) {
                rawValues.Add(item);
            }
        }
        if (value.FloatArrayValues != null) {
            rawValues.AddRange(value.FloatArrayValues);
        }
        if (rawValues.Count == 0) {
            double? single = ExtractSingleNumber(value);
            if (single.HasValue) {
                rawValues.Add(single.Value);
            }
        }
        return ScannerCapabilityNormalizer.NormalizeDpiValues(rawValues);
    }

    private static IReadOnlyList<ScanPixelType> ExtractPixelTypes(CapabilityValue? value) {
        if (value == null) {
            return Array.Empty<ScanPixelType>();
        }
        var result = new List<ScanPixelType>();
        if (value.ArrayValues != null) {
            foreach (long item in value.ArrayValues) {
                if (ScannerCapabilityNormalizer.TryMapPixelType(item, out ScanPixelType pixelType)) {
                    result.Add(pixelType);
                }
            }
        } else if (value.IntValue.HasValue) {
            if (ScannerCapabilityNormalizer.TryMapPixelType(value.IntValue.Value, out ScanPixelType pixelType)) {
                result.Add(pixelType);
            }
        }
        return ScannerCapabilityNormalizer.NormalizePixelTypes(result);
    }

    private static ScanPixelType? ExtractPixelType(CapabilityValue? value) {
        if (value == null || !value.IntValue.HasValue) {
            return null;
        }
        return ScannerCapabilityNormalizer.TryMapPixelType(value.IntValue.Value, out ScanPixelType pixelType)
            ? pixelType
            : null;
    }

    private static IReadOnlyList<ScanPageSize> ExtractPageSizes(CapabilityValue? value) {
        if (value == null) {
            return Array.Empty<ScanPageSize>();
        }
        var result = new List<ScanPageSize>();
        if (value.ArrayValues != null) {
            foreach (long item in value.ArrayValues) {
                if (ScannerCapabilityNormalizer.TryMapPageSize(item, out ScanPageSize pageSize)) {
                    result.Add(pageSize);
                }
            }
        } else if (value.IntValue.HasValue) {
            if (ScannerCapabilityNormalizer.TryMapPageSize(value.IntValue.Value, out ScanPageSize pageSize)) {
                result.Add(pageSize);
            }
        } else if (!string.IsNullOrWhiteSpace(value.StringValue)
            && ScannerCapabilityNormalizer.TryParsePageSize(value.StringValue, out ScanPageSize parsed)
            && parsed != ScanPageSize.Auto) {
            result.Add(parsed);
        }
        return ScannerCapabilityNormalizer.NormalizePageSizes(result);
    }

    private static ScanPageSize? ExtractPageSize(CapabilityValue? value) {
        if (value == null) {
            return null;
        }
        if (value.IntValue.HasValue
            && value.IntValue.Value > 0
            && ScannerCapabilityNormalizer.TryMapPageSize(value.IntValue.Value, out ScanPageSize pageSize)) {
            return pageSize;
        }
        if (!string.IsNullOrWhiteSpace(value.StringValue)
            && ScannerCapabilityNormalizer.TryParsePageSize(value.StringValue, out ScanPageSize parsed)
            && parsed != ScanPageSize.Auto) {
            return parsed;
        }
        return null;
    }

    private static ScanValueRange? ExtractValueRange(
        CapabilityValue? values,
        CapabilityValue? current,
        CapabilityValue? defaultValue) {

        double? minimum = null;
        double? maximum = null;
        double? step = null;
        double? currentValue = null;
        double? defaultNumber = null;
        if (values != null) {
            if (values.Kind == CapabilityValueKind.Range && values.Range != null) {
                minimum = values.Range.Minimum;
                maximum = values.Range.Maximum;
                step = values.Range.Step;
                currentValue = values.Range.Current;
                defaultNumber = values.Range.Default;
            } else {
                var numbers = new List<double>();
                if (values.FloatArrayValues != null) {
                    numbers.AddRange(values.FloatArrayValues);
                }
                if (values.ArrayValues != null) {
                    foreach (long item in values.ArrayValues) {
                        numbers.Add(item);
                    }
                }
                if (numbers.Count == 0) {
                    double? single = ExtractSingleNumber(values);
                    if (single.HasValue) {
                        numbers.Add(single.Value);
                    }
                }
                if (numbers.Count != 0) {
                    minimum = numbers[0];
                    maximum = numbers[0];
                    foreach (double number in numbers) {
                        if (number < minimum.Value) {
                            minimum = number;
                        }
                        if (number > maximum.Value) {
                            maximum = number;
                        }
                    }
                    currentValue = numbers[0];
                }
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

    private static double? ExtractSingleNumber(CapabilityValue? value) {
        if (value == null) {
            return null;
        }
        if (value.FloatValue.HasValue) {
            return value.FloatValue;
        }
        if (value.IntValue.HasValue) {
            return value.IntValue.Value;
        }
        if (value.Range != null) {
            return value.Range.Current;
        }
        return null;
    }

    private static async Task<DeviceSelection?> FindLegacySelectionAsync(
        int sourceIndex,
        IReadOnlyList<HostCandidate> candidates,
        List<string> errors,
        CancellationToken cancellationToken) {

        foreach (HostCandidate candidate in candidates) {
            cancellationToken.ThrowIfCancellationRequested();
            TwainAuxClient? client = null;
            try {
                client = await ConnectAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
                await client.OpenDsmAsync(cancellationToken).ConfigureAwait(false);
                SourceInfo[] sources;
                try {
                    sources = await client.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
                } finally {
                    try {
                        await client.CloseDsmAsync(cancellationToken).ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }

                foreach (SourceInfo source in sources) {
                    if (source.Index == sourceIndex) {
                        return new DeviceSelection(
                            Path.GetFullPath(candidate.Path),
                            source.Index,
                            CreateIdentity(source));
                    }
                }
            } catch (OperationCanceledException) {
                throw;
            } catch (Exception exception) {
                errors.Add(candidate.Label + ": " + exception.Message);
            } finally {
                if (client != null) {
                    try {
                        await client.DisposeAsync().ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }
            }
        }

        return null;
    }

    private static async Task<IScanSession> OpenSelectionAsync(
        HostCandidate candidate,
        DeviceSelection selection,
        ScanSettings settings,
        CancellationToken cancellationToken) {

        TwainAuxClient? client = null;
        try {
            client = await ConnectAsync(candidate.Path, cancellationToken).ConfigureAwait(false);
            await client.OpenDsmAsync(cancellationToken).ConfigureAwait(false);
            SourceInfo[] sources = await client.GetSourcesAsync(cancellationToken).ConfigureAwait(false);
            SourceInfo? source = FindSelectedSource(sources, selection);
            if (source == null) {
                throw new InvalidOperationException(
                    "The selected TWAIN source is not available on host " + candidate.Label + ".");
            }

            await client.Host.SetDefaultSourceAsync(
                new SetSourceRequest { Index = source.Index },
                cancellationToken).ConfigureAwait(false);
            if (!await client.OpenDataSourceAsync(cancellationToken).ConfigureAwait(false)) {
                throw new InvalidOperationException("Failed to open TWAIN data source " + source.Index + ".");
            }
            await ApplySettingsAsync(client, settings, cancellationToken).ConfigureAwait(false);
            var session = new TwainAuxScanSession(client, settings);
            client = null;
            return session;
        } finally {
            if (client != null) {
                try {
                    await client.DisposeAsync().ConfigureAwait(false);
                } catch (Exception) {
                }
            }
        }
    }

    private static SourceInfo? FindSelectedSource(SourceInfo[] sources, DeviceSelection selection) {
        SourceInfo? identityMatch = null;
        foreach (SourceInfo source in sources) {
            if (!selection.Identity.Matches(CreateIdentity(source))) {
                continue;
            }
            if (source.Index == selection.SourceIndex) {
                return source;
            }
            if (identityMatch != null) {
                return null;
            }
            identityMatch = source;
        }
        return identityMatch;
    }

    private static HostCandidate? FindHostCandidate(
        IReadOnlyList<HostCandidate> candidates,
        string hostPath) {

        foreach (HostCandidate candidate in candidates) {
            if (HostPathsEqual(candidate.Path, hostPath)) {
                return candidate;
            }
        }
        return null;
    }

    private static bool HostPathsEqual(string left, string right) {
        try {
            return string.Equals(Path.GetFullPath(left), right, StringComparison.OrdinalIgnoreCase);
        } catch (Exception) {
            return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static SourceIdentityKey CreateIdentity(SourceInfo source) {
        SourceIdentityDto? identity = source.Identity;
        return new SourceIdentityKey(
            source.ProductName ?? string.Empty,
            identity?.Manufacturer ?? string.Empty,
            identity?.Family ?? string.Empty,
            identity?.ProductFamily ?? string.Empty,
            identity?.ProductName ?? string.Empty,
            identity?.Version ?? 0,
            identity?.ProtocolMajor ?? 0,
            identity?.ProtocolMinor ?? 0);
    }

    private static Task<TwainAuxClient> ConnectAsync(string hostPath, CancellationToken cancellationToken) {
        return TwainAuxClient.ConnectAsync(new TwainAuxClientOptions {
            HostPath = hostPath,
            HostExecutableName = HostFileName,
            NativeFormat = NativeImageFormat.Tiff,
            ConnectTimeout = TimeSpan.FromSeconds(15),
        }, cancellationToken);
    }

    private static async Task ApplySettingsAsync(
        TwainAuxClient client,
        ScanSettings settings,
        CancellationToken cancellationToken) {

        await SetFloatIfSupportedAsync(client, "XResolution", settings.Dpi, cancellationToken).ConfigureAwait(false);
        await SetFloatIfSupportedAsync(client, "YResolution", settings.Dpi, cancellationToken).ConfigureAwait(false);
        int pixelType = settings.PixelType switch {
            ScanPixelType.Color => 2,
            ScanPixelType.Gray => 1,
            _ => 0,
        };
        await SetIntIfSupportedAsync(client, "IPixelType", pixelType, cancellationToken).ConfigureAwait(false);
        await SetBoolIfSupportedAsync(client, "FeederEnabled", settings.UseAdf, cancellationToken).ConfigureAwait(false);
        await SetBoolIfSupportedAsync(client, "AutoFeed", settings.UseAdf, cancellationToken).ConfigureAwait(false);
        await SetBoolIfSupportedAsync(client, "DuplexEnabled", settings.Duplex, cancellationToken).ConfigureAwait(false);
        if (settings.MaxPages > 0 && settings.MaxPages <= short.MaxValue) {
            await SetIntIfSupportedAsync(client, "XferCount", settings.MaxPages, cancellationToken).ConfigureAwait(false);
        }
        if (settings.PageSize != ScanPageSize.Auto) {
            await SetIntIfSupportedAsync(
                client,
                "SupportedSizes",
                (int)settings.PageSize,
                cancellationToken).ConfigureAwait(false);
        }
        if (settings.Brightness.HasValue && IsFinite(settings.Brightness.Value)) {
            await SetFloatIfSupportedAsync(client, "Brightness", settings.Brightness.Value, cancellationToken)
                .ConfigureAwait(false);
        }
        if (settings.Contrast.HasValue && IsFinite(settings.Contrast.Value)) {
            await SetFloatIfSupportedAsync(client, "Contrast", settings.Contrast.Value, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static bool IsFinite(double value) {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static Task SetFloatIfSupportedAsync(
        TwainAuxClient client,
        string name,
        double value,
        CancellationToken cancellationToken) {

        return SetCapabilityIfSupportedAsync(
            client,
            name,
            new CapabilityValue {
                Kind = CapabilityValueKind.Float,
                FloatValue = value,
            },
            cancellationToken);
    }

    private static Task SetIntIfSupportedAsync(
        TwainAuxClient client,
        string name,
        int value,
        CancellationToken cancellationToken) {

        return SetCapabilityIfSupportedAsync(
            client,
            name,
            new CapabilityValue {
                Kind = CapabilityValueKind.Int,
                IntValue = value,
            },
            cancellationToken);
    }

    private static Task SetBoolIfSupportedAsync(
        TwainAuxClient client,
        string name,
        bool value,
        CancellationToken cancellationToken) {

        return SetCapabilityIfSupportedAsync(
            client,
            name,
            new CapabilityValue {
                Kind = CapabilityValueKind.Bool,
                BoolValue = value,
            },
            cancellationToken);
    }

    private static async Task SetCapabilityIfSupportedAsync(
        TwainAuxClient client,
        string name,
        CapabilityValue value,
        CancellationToken cancellationToken) {

        try {
            await client.Host.SetCapabilityAsync(new SetCapabilityRequest {
                Name = name,
                Value = value,
            }, cancellationToken).ConfigureAwait(false);
        } catch (TwainRemoteException exception) when (IsCapabilityNotSupported(exception.Message)) {
        }
    }

    private static bool IsCapabilityNotSupported(string message) {
        return message.Contains("Capability not supported", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Operation not supported by capability", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Capability has dependancy", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Capability has dependency", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Unknown capability", StringComparison.OrdinalIgnoreCase);
    }

    private IReadOnlyList<HostCandidate> ResolveHostCandidates() {
        var result = new List<HostCandidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(this._options.HostPath)) {
            AddHostCandidates(result, seen, this._options.HostPath!, "explicit");
        } else {
            string? configured = System.Environment.GetEnvironmentVariable("SARAFF_TWAIN_AUX_HOST");
            if (!string.IsNullOrWhiteSpace(configured)) {
                AddHostCandidates(result, seen, configured!, "env");
            }
        }

        string root = Path.Combine(AppContext.BaseDirectory, "hosts", "twain-aux");
        foreach (string version in new[] { "net10", "net8", "net48" }) {
            AddHostCandidates(result, seen, Path.Combine(root, version), version);
        }
        AddHostCandidates(result, seen, root, "legacy");
        AddHostCandidates(result, seen, Path.Combine(AppContext.BaseDirectory, HostFileName), "local");

        return result;
    }

    private static void AddHostCandidates(
        List<HostCandidate> result,
        HashSet<string> seen,
        string path,
        string label) {

        if (File.Exists(path)) {
            if (seen.Add(Path.GetFullPath(path))) {
                result.Add(new HostCandidate(label, path));
            }
            return;
        }
        if (!Directory.Exists(path)) {
            return;
        }

        string direct = Path.Combine(path, HostFileName);
        if (File.Exists(direct) && seen.Add(Path.GetFullPath(direct))) {
            result.Add(new HostCandidate(label, direct));
        }
        string[] architectures = Environment.Is64BitProcess
            ? new[] { "x64", "x86" }
            : new[] { "x86", "x64" };
        foreach (string architecture in architectures) {
            string candidate = Path.Combine(path, architecture, HostFileName);
            if (File.Exists(candidate) && seen.Add(Path.GetFullPath(candidate))) {
                result.Add(new HostCandidate(label + "-" + architecture, candidate));
            }
        }
    }

    private sealed record HostCandidate(string Label, string Path);

    private sealed record DeviceSelection(string HostPath, int SourceIndex, SourceIdentityKey Identity);

    private sealed record SourceIdentityKey(
        string ProductName,
        string Manufacturer,
        string Family,
        string ProductFamily,
        string IdentityProductName,
        int Version,
        int ProtocolMajor,
        int ProtocolMinor) {

        public bool Matches(SourceIdentityKey other) {
            return TextMatches(this.ProductName, other.ProductName)
                && TextMatches(this.Manufacturer, other.Manufacturer)
                && TextMatches(this.Family, other.Family)
                && TextMatches(this.ProductFamily, other.ProductFamily)
                && TextMatches(this.IdentityProductName, other.IdentityProductName)
                && (this.Version == 0 || this.Version == other.Version)
                && (this.ProtocolMajor == 0 || this.ProtocolMajor == other.ProtocolMajor)
                && (this.ProtocolMinor == 0 || this.ProtocolMinor == other.ProtocolMinor);
        }

        private static bool TextMatches(string expected, string actual) {
            return string.IsNullOrEmpty(expected)
                || string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
        }
    }

    private sealed class TwainAuxScanSession : IScanSession {

        private static readonly TimeSpan CleanupTimeout = TimeSpan.FromSeconds(1);
        private readonly TwainAuxClient _client;
        private readonly ScanSettings _settings;
        private readonly Channel<TransferResult> _transfers;
        private Task? _acquireTask;
        private int _pageCount;
        private bool _disposed;

        public TwainAuxScanSession(TwainAuxClient client, ScanSettings settings) {
            this._client = client;
            this._settings = settings;
            this._transfers = Channel.CreateUnbounded<TransferResult>(new UnboundedChannelOptions {
                SingleReader = true,
                SingleWriter = false,
            });
        }

        public async Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default) {
            if (this._disposed) {
                throw new ObjectDisposedException(nameof(TwainAuxScanSession));
            }
            this.EnsureStarted(cancellationToken);
            if (!await this._transfers.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)) {
                return null;
            }
            if (!this._transfers.Reader.TryRead(out TransferResult? result)) {
                return null;
            }
            if (result.Error != null) {
                throw new InvalidOperationException(result.Error);
            }

            byte[] bytes = await ReadResultAsync(result, cancellationToken).ConfigureAwait(false);
            this._pageCount++;
            if (this._settings.MaxPages > 0 && this._pageCount >= this._settings.MaxPages) {
                await this.TryCancelAcquireAsync().ConfigureAwait(false);
            }
            return new ScannedPage(
                new MemoryStream(bytes, writable: false),
                "scan.tif",
                "image/tiff");
        }

        public async ValueTask DisposeAsync() {
            if (this._disposed) {
                return;
            }
            this._disposed = true;
            this._transfers.Writer.TryComplete();
            try {
                using var timeout = new CancellationTokenSource(CleanupTimeout);
                await TryCleanupAsync(token => this._client.CancelAcquireAsync(token), timeout.Token)
                    .ConfigureAwait(false);
                await TryCleanupAsync(token => this._client.CloseDataSourceAsync(token), timeout.Token)
                    .ConfigureAwait(false);
                await TryCleanupAsync(token => this._client.CloseDsmAsync(token), timeout.Token)
                    .ConfigureAwait(false);
            } finally {
                try {
                    await this._client.DisposeAsync().ConfigureAwait(false);
                } catch (Exception) {
                }
                Task? acquireTask = this._acquireTask;
                if (acquireTask != null) {
                    try {
                        await acquireTask.WaitAsync(CleanupTimeout).ConfigureAwait(false);
                    } catch (Exception) {
                    }
                }
            }
        }

        private async Task TryCancelAcquireAsync() {
            try {
                using var timeout = new CancellationTokenSource(CleanupTimeout);
                await this._client.CancelAcquireAsync(timeout.Token).ConfigureAwait(false);
            } catch (Exception) {
            }
        }

        private static async Task TryCleanupAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken) {

            try {
                await operation(cancellationToken).ConfigureAwait(false);
            } catch (Exception) {
            }
        }

        private void EnsureStarted(CancellationToken cancellationToken) {
            if (this._acquireTask != null) {
                return;
            }
            this._client.TransferCompleted += this.OnTransferCompleted;
            this._client.AcquireCompleted += this.OnAcquireCompleted;
            this._client.AcquireError += this.OnAcquireError;
            this._acquireTask = this.AcquireCoreAsync(cancellationToken);
        }

        private async Task AcquireCoreAsync(CancellationToken cancellationToken) {
            try {
                await this._client.AcquireAsync(new AcquireRequest {
                    Mode = TransferMode.Native,
                    ShowUI = this._settings.ShowUi,
                    DisableAfterAcquire = this._settings.MaxPages <= 1,
                    Transfer = new TransferOptions {
                        NativeFormat = NativeImageFormat.Tiff,
                        TiffCompression = null,
                    },
                }, cancellationToken).ConfigureAwait(false);
                this._transfers.Writer.TryComplete();
            } catch (Exception exception) {
                this._transfers.Writer.TryComplete(exception);
            }
        }

        private void OnTransferCompleted(object? sender, TransferResult result) {
            this._transfers.Writer.TryWrite(result);
        }

        private void OnAcquireCompleted(object? sender, AcquireCompletedDto args) {
            this._transfers.Writer.TryComplete();
        }

        private void OnAcquireError(object? sender, AcquireErrorDto args) {
            this._transfers.Writer.TryComplete(
                new InvalidOperationException(args.Error.Type + ": " + args.Error.Message));
        }

        private static async Task<byte[]> ReadResultAsync(
            TransferResult result,
            CancellationToken cancellationToken) {

            if (result.Data != null) {
                return result.Data;
            }
            if (!string.IsNullOrWhiteSpace(result.FilePath) && File.Exists(result.FilePath)) {
                return await File.ReadAllBytesAsync(result.FilePath!, cancellationToken).ConfigureAwait(false);
            }
            if (result.Image != null) {
                using var stream = new MemoryStream();
                result.Image.Save(stream, System.Drawing.Imaging.ImageFormat.Tiff);
                return stream.ToArray();
            }
            throw new InvalidOperationException("The scanner returned no image data.");
        }
    }
}
