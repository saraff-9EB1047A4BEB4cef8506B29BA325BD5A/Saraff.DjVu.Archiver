using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Ocr;

public interface IOcrEngine {
    OcrPage RecognizePng(
        string pngPath,
        string language = "rus+eng",
        string? tessdataPath = null);
}

public interface IArchiveTextService {
    IReadOnlyList<ArchivePageText> ReadPages(
        string archivePath,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    IReadOnlyList<TextSearchMatch> Search(
        string archivePath,
        string query,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    TextExportResult Export(
        string archivePath,
        TextWriter writer,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    TextExportResult ExportToFile(
        string archivePath,
        string outputPath,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public interface IArchiveOcrService {
    int Recognize(
        string archivePath,
        OcrOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    DjVuPageText MapPage(
        OcrPage page,
        int pageWidth,
        int pageHeight,
        int sourceWidth,
        int sourceHeight,
        double minConfidence = 0);
}

public sealed class ArchiveTextServiceAdapter : IArchiveTextService {
    public IReadOnlyList<ArchivePageText> ReadPages(
        string archivePath,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveTextService.ReadPages(archivePath, options, cancellationToken, progress);

    public IReadOnlyList<TextSearchMatch> Search(
        string archivePath,
        string query,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveTextService.Search(archivePath, query, options, cancellationToken, progress);

    public TextExportResult Export(
        string archivePath,
        TextWriter writer,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveTextService.Export(archivePath, writer, options, cancellationToken, progress);

    public TextExportResult ExportToFile(
        string archivePath,
        string outputPath,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveTextService.ExportToFile(archivePath, outputPath, options, cancellationToken, progress);
}

public sealed class ArchiveOcrServiceAdapter : IArchiveOcrService {
    private readonly IOcrEngine _engine;

    public ArchiveOcrServiceAdapter(IOcrEngine engine) {
        this._engine = engine ?? throw new ArgumentNullException(nameof(engine));
    }

    public int Recognize(
        string archivePath,
        OcrOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveOcrService.RecognizeWithEngine(archivePath, options, this._engine, cancellationToken, progress);

    public DjVuPageText MapPage(
        OcrPage page,
        int pageWidth,
        int pageHeight,
        int sourceWidth,
        int sourceHeight,
        double minConfidence = 0) =>
        ArchiveOcrService.MapPage(page, pageWidth, pageHeight, sourceWidth, sourceHeight, minConfidence);
}
