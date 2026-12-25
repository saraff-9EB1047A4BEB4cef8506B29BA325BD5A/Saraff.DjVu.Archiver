using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Ocr;

namespace Saraff.DjVu.Archiver.Pdf;

public interface IPdfArchiveService {
    int GetPageCount(string pdfPath, string? password = null);

    DjVuPageText? ExtractTextLayer(
        string pdfPath,
        int pageIndex,
        int dpi,
        string? password = null);

    bool HasExtractableText(
        string pdfPath,
        int pageIndex,
        string? password = null);

    ArchiveCreationResult CreateArchive(
        string pdfPath,
        string outputPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult AddToArchive(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public interface IPdfExporter {
    int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        bool includeTextLayer = true,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        bool includeOutline = true);

    int Export(
        string archivePath,
        Stream output,
        PdfExportOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public sealed class PdfArchiveServiceAdapter : IPdfArchiveService {
    private readonly IOcrEngine _ocrEngine;

    public PdfArchiveServiceAdapter(IOcrEngine ocrEngine) {
        this._ocrEngine = ocrEngine ?? throw new ArgumentNullException(nameof(ocrEngine));
    }

    public int GetPageCount(string pdfPath, string? password = null) =>
        PdfArchiveService.GetPageCount(pdfPath, password);

    public DjVuPageText? ExtractTextLayer(
        string pdfPath,
        int pageIndex,
        int dpi,
        string? password = null) =>
        PdfArchiveService.ExtractTextLayer(pdfPath, pageIndex, dpi, password);

    public bool HasExtractableText(
        string pdfPath,
        int pageIndex,
        string? password = null) =>
        PdfArchiveService.HasExtractableText(pdfPath, pageIndex, password);

    public ArchiveCreationResult CreateArchive(
        string pdfPath,
        string outputPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        PdfArchiveService.CreateArchiveWithEngine(
            pdfPath,
            outputPath,
            renderOptions,
            creationOptions,
            this._ocrEngine,
            cancellationToken,
            progress);

    public ArchiveEditResult AddToArchive(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        PdfArchiveService.AddToArchiveWithEngine(
            archivePath,
            pdfPath,
            folderPath,
            renderOptions,
            creationOptions,
            this._ocrEngine,
            cancellationToken,
            progress);
}

public sealed class SkiaPdfExporterAdapter : IPdfExporter {
    private readonly IOcrEngine _ocrEngine;

    public SkiaPdfExporterAdapter(IOcrEngine ocrEngine) {
        this._ocrEngine = ocrEngine ?? throw new ArgumentNullException(nameof(ocrEngine));
    }

    public int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        bool includeTextLayer = true,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        bool includeOutline = true) =>
        SkiaPdfExporter.Export(archivePath, output, nodePath, pageIndices, includeTextLayer, cancellationToken, progress, includeOutline);

    public int Export(
        string archivePath,
        Stream output,
        PdfExportOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        SkiaPdfExporter.ExportWithEngine(archivePath, output, options, this._ocrEngine, cancellationToken, progress);
}
