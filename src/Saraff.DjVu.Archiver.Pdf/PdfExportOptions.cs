using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Defines how raster page images are encoded inside the exported PDF.
/// </summary>
public enum PdfImageCompression {
    Lossless,
    Jpeg,
}

/// <summary>
/// Defines an additional rotation applied to exported PDF pages.
/// </summary>
public enum PdfRotation {
    None = 0,
    Rotate90 = 90,
    Rotate180 = 180,
    Rotate270 = 270,
}

/// <summary>
/// Options for exporting DjVu pages to a PDF document.
/// </summary>
public sealed class PdfExportOptions {

    public string? NodePath { get; set; }

    public IReadOnlyList<string>? NodePaths { get; set; }

    public IReadOnlyList<int>? PageIndices { get; set; }

    public bool IncludeTextLayer { get; set; } = true;

    public bool IncludeOutline { get; set; } = true;

    public PdfImageCompression ImageCompression { get; set; } = PdfImageCompression.Lossless;

    public int JpegQuality { get; set; } = 90;

    public PdfRotation Rotation { get; set; } = PdfRotation.None;

    public bool ApplyPageRotation { get; set; }

    /// <summary>
    /// Gets or sets metadata overrides. Null fields inherit archive document metadata.
    /// </summary>
    public PdfMetadata? Metadata { get; set; }

    public bool Ocr { get; set; }

    public string OcrLanguage { get; set; } = "rus+eng";

    public string? OcrTessdataPath { get; set; }

    public double OcrMinConfidence { get; set; }

    public bool OcrReplaceExisting { get; set; }

    /// <summary>
    /// Creates a copy of these options.
    /// </summary>
    public PdfExportOptions Clone() {
        return new PdfExportOptions {
            NodePath = this.NodePath,
            NodePaths = this.NodePaths,
            PageIndices = this.PageIndices,
            IncludeTextLayer = this.IncludeTextLayer,
            IncludeOutline = this.IncludeOutline,
            ImageCompression = this.ImageCompression,
            JpegQuality = this.JpegQuality,
            Rotation = this.Rotation,
            ApplyPageRotation = this.ApplyPageRotation,
            Metadata = this.Metadata,
            Ocr = this.Ocr,
            OcrLanguage = this.OcrLanguage,
            OcrTessdataPath = this.OcrTessdataPath,
            OcrMinConfidence = this.OcrMinConfidence,
            OcrReplaceExisting = this.OcrReplaceExisting,
        };
    }
}
