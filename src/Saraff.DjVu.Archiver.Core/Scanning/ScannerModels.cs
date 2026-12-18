using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Describes a scanner device.
/// </summary>
public sealed record ScannerDevice(string Id, string Name, string? Manufacturer = null);

/// <summary>
/// Describes the pixel type requested from a scanner.
/// </summary>
public enum ScanPixelType {
    Color,
    Gray,
    Bilevel,
}

/// <summary>
/// Describes a fixed scanner paper size. Values match TWAIN ICAP_SUPPORTEDSIZES codes.
/// </summary>
public enum ScanPageSize {
    Auto = 0,
    A4 = 1,
    B5 = 2,
    USLetter = 3,
    USLegal = 4,
    A5 = 5,
    B4 = 6,
    B6 = 7,
    USLedger = 9,
    USExecutive = 10,
    A3 = 11,
    B3 = 12,
    A6 = 13,
    C4 = 14,
    C5 = 15,
    C6 = 16,
    A0 = 19,
    A1 = 20,
    A2 = 21,
    A7 = 22,
    A8 = 23,
    A9 = 24,
    A10 = 25,
    ISOB0 = 26,
    ISOB1 = 27,
    ISOB2 = 28,
    ISOB5 = 29,
    ISOB7 = 30,
    ISOB8 = 31,
    ISOB9 = 32,
    ISOB10 = 33,
    JISB0 = 34,
    JISB1 = 35,
    JISB2 = 36,
    JISB3 = 37,
    JISB4 = 38,
    JISB6 = 39,
    JISB7 = 40,
    JISB8 = 41,
    JISB9 = 42,
    JISB10 = 43,
    C0 = 44,
    C1 = 45,
    C2 = 46,
    C3 = 47,
    C7 = 48,
    C8 = 49,
    C9 = 50,
    C10 = 51,
    USStatement = 52,
    BusinessCard = 53,
}

/// <summary>
/// Describes a supported numeric range for scanner capabilities such as brightness or contrast.
/// </summary>
public sealed record ScanValueRange(
    double Minimum,
    double Maximum,
    double Step,
    double Current,
    double Default) {

    /// <summary>
    /// Clamps a value to the range and snaps it to the configured step when possible.
    /// </summary>
    public double Clamp(double value) {
        if (double.IsNaN(value) || double.IsInfinity(value)) {
            value = this.Default;
        }
        double clamped = Math.Min(this.Maximum, Math.Max(this.Minimum, value));
        if (this.Step > 0) {
            double steps = Math.Round((clamped - this.Minimum) / this.Step, MidpointRounding.AwayFromZero);
            double snapped = this.Minimum + steps * this.Step;
            if (snapped >= this.Minimum && snapped <= this.Maximum) {
                clamped = snapped;
            }
        }
        return clamped;
    }
}

/// <summary>
/// Describes the capabilities reported by a scanner device.
/// </summary>
public sealed class ScannerCapabilities {

    /// <summary>
    /// Gets the supported resolution values in DPI.
    /// </summary>
    public IReadOnlyList<int> SupportedDpi { get; init; } = Array.Empty<int>();

    /// <summary>
    /// Gets the current scanner resolution in DPI when known.
    /// </summary>
    public int? CurrentDpi { get; init; }

    /// <summary>
    /// Gets the default scanner resolution in DPI when known.
    /// </summary>
    public int? DefaultDpi { get; init; }

    /// <summary>
    /// Gets the supported pixel types.
    /// </summary>
    public IReadOnlyList<ScanPixelType> SupportedPixelTypes { get; init; } = Array.Empty<ScanPixelType>();

    /// <summary>
    /// Gets the current scanner pixel type when known.
    /// </summary>
    public ScanPixelType? CurrentPixelType { get; init; }

    /// <summary>
    /// Gets the default scanner pixel type when known.
    /// </summary>
    public ScanPixelType? DefaultPixelType { get; init; }

    /// <summary>
    /// Gets a value indicating whether duplex scanning is supported.
    /// </summary>
    public bool SupportsDuplex { get; init; }

    /// <summary>
    /// Gets a value indicating whether the automatic document feeder is supported.
    /// </summary>
    public bool SupportsAdf { get; init; }

    /// <summary>
    /// Gets a value indicating whether the page limit capability is supported.
    /// </summary>
    public bool SupportsMaxPages { get; init; }

    /// <summary>
    /// Gets a value indicating whether the scanner supports acquisition without driver UI.
    /// </summary>
    public bool SupportsHideUi { get; init; }

    /// <summary>
    /// Gets the supported fixed page sizes.
    /// </summary>
    public IReadOnlyList<ScanPageSize> SupportedPageSizes { get; init; } = Array.Empty<ScanPageSize>();

    /// <summary>
    /// Gets the current scanner page size when known.
    /// </summary>
    public ScanPageSize? CurrentPageSize { get; init; }

    /// <summary>
    /// Gets the default scanner page size when known.
    /// </summary>
    public ScanPageSize? DefaultPageSize { get; init; }

    /// <summary>
    /// Gets the brightness capability range when supported.
    /// </summary>
    public ScanValueRange? Brightness { get; init; }

    /// <summary>
    /// Gets the contrast capability range when supported.
    /// </summary>
    public ScanValueRange? Contrast { get; init; }

    /// <summary>
    /// Gets a value indicating whether resolution values are available.
    /// </summary>
    public bool SupportsDpi => this.SupportedDpi.Count != 0;

    /// <summary>
    /// Gets a value indicating whether pixel types are available.
    /// </summary>
    public bool SupportsPixelType => this.SupportedPixelTypes.Count != 0;

    /// <summary>
    /// Gets a value indicating whether fixed page sizes are available.
    /// </summary>
    public bool SupportsPageSize => this.SupportedPageSizes.Count != 0;

    /// <summary>
    /// Gets a value indicating whether brightness is supported.
    /// </summary>
    public bool SupportsBrightness => this.Brightness != null;

    /// <summary>
    /// Gets a value indicating whether contrast is supported.
    /// </summary>
    public bool SupportsContrast => this.Contrast != null;
}

/// <summary>
/// Describes scanner acquisition settings.
/// </summary>
public sealed class ScanSettings {

    /// <summary>
    /// Gets or sets the resolution in DPI.
    /// </summary>
    public int Dpi { get; set; } = 300;

    /// <summary>
    /// Gets or sets the pixel type.
    /// </summary>
    public ScanPixelType PixelType { get; set; } = ScanPixelType.Color;

    /// <summary>
    /// Gets or sets a value indicating whether the driver UI is shown.
    /// </summary>
    public bool ShowUi { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether duplex scanning is requested.
    /// </summary>
    public bool Duplex { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of pages to acquire. Zero disables the limit.
    /// </summary>
    public int MaxPages { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the automatic document feeder is used.
    /// </summary>
    public bool UseAdf { get; set; } = true;

    /// <summary>
    /// Gets or sets the fixed page size requested from the scanner.
    /// </summary>
    public ScanPageSize PageSize { get; set; } = ScanPageSize.Auto;

    /// <summary>
    /// Gets or sets the requested brightness value when the scanner supports it.
    /// </summary>
    public double? Brightness { get; set; }

    /// <summary>
    /// Gets or sets the requested contrast value when the scanner supports it.
    /// </summary>
    public double? Contrast { get; set; }
}

/// <summary>
/// Describes one acquired scanner page.
/// </summary>
public sealed class ScannedPage : IDisposable {

    /// <summary>
    /// Initializes a new scanned page.
    /// </summary>
    public ScannedPage(Stream content, string fileName, string contentType) {
        this.Content = content ?? throw new ArgumentNullException(nameof(content));
        this.FileName = fileName ?? throw new ArgumentNullException(nameof(fileName));
        this.ContentType = contentType ?? throw new ArgumentNullException(nameof(contentType));
    }

    /// <summary>
    /// Gets the image stream.
    /// </summary>
    public Stream Content { get; }

    /// <summary>
    /// Gets the suggested file name.
    /// </summary>
    public string FileName { get; }

    /// <summary>
    /// Gets the content type.
    /// </summary>
    public string ContentType { get; }

    /// <inheritdoc/>
    public void Dispose() {
        this.Content.Dispose();
    }
}

/// <summary>
/// Defines a scanner provider.
/// </summary>
public interface IScannerProvider {

    /// <summary>
    /// Gets the provider identifier.
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Gets a value indicating whether the provider can be used on this system.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Gets the available scanner devices.
    /// </summary>
    Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Queries the capabilities of the specified scanner device.
    /// </summary>
    Task<ScannerCapabilities> GetCapabilitiesAsync(
        ScannerDevice device,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a scanning session.
    /// </summary>
    Task<IScanSession> OpenAsync(
        ScannerDevice device,
        ScanSettings settings,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Defines an active scanner session.
/// </summary>
public interface IScanSession : IAsyncDisposable {

    /// <summary>
    /// Acquires the next page, or returns <see langword="null"/> when no more pages are available.
    /// </summary>
    Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default);
}
