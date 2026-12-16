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
    /// Gets a value indicating whether resolution values are available.
    /// </summary>
    public bool SupportsDpi => this.SupportedDpi.Count != 0;

    /// <summary>
    /// Gets a value indicating whether pixel types are available.
    /// </summary>
    public bool SupportsPixelType => this.SupportedPixelTypes.Count != 0;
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
