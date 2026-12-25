using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Runtime;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Defines how PDF text is transferred to DjVu.
/// </summary>
public enum PdfTextMode {
    None,
    PdfText,
}

/// <summary>
/// Options for rendering PDF pages.
/// </summary>
public sealed class PdfRenderOptions {

    public int Dpi { get; set; } = 300;

    public string? Password { get; set; }

    /// <summary>First page (1-based), inclusive.</summary>
    public int? FirstPage { get; set; }

    /// <summary>Last page (1-based), inclusive.</summary>
    public int? LastPage { get; set; }

    /// <summary>Explicit 1-based page numbers. When set, FirstPage/LastPage are ignored.</summary>
    public IReadOnlyList<int>? Pages { get; set; }

    /// <summary>Controls extraction of the existing PDF text layer.</summary>
    public PdfTextMode TextMode { get; set; } = PdfTextMode.PdfText;

    /// <summary>Controls whether document metadata is copied from the PDF.</summary>
    public bool ImportMetadata { get; set; } = true;

    /// <summary>Controls whether pages without a text layer are recognized with OCR.</summary>
    public bool Ocr { get; set; }

    public string OcrLanguage { get; set; } = "rus+eng";

    public string? OcrTessdataPath { get; set; }

    public double OcrMinConfidence { get; set; }

    public bool OcrReplaceExisting { get; set; }
}

/// <summary>
/// Imports PDF pages into DjVu archives.
/// </summary>
public static class PdfArchiveService {

    public static int GetPageCount(string pdfPath, string? password = null) {
        return PdfiumRasterizer.GetPageCount(pdfPath, password);
    }

    /// <summary>
    /// Extracts the text layer of one PDF page.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="dpi">Render DPI used to convert PDF points to pixels.</param>
    /// <param name="password">Optional document password.</param>
    /// <returns>
    /// The extracted page text in bottom-left pixel coordinates,
    /// or <see langword="null"/> when the page has no extractable text.
    /// </returns>
    public static DjVuPageText? ExtractTextLayer(
        string pdfPath,
        int pageIndex,
        int dpi,
        string? password = null) {

        return PdfiumRasterizer.ExtractTextLayer(pdfPath, pageIndex, dpi, password);
    }

    /// <summary>
    /// Checks whether one PDF page contains any extractable text.
    /// </summary>
    /// <param name="pdfPath">Path to the PDF document.</param>
    /// <param name="pageIndex">Zero-based page index.</param>
    /// <param name="password">Optional document password.</param>
    public static bool HasExtractableText(
        string pdfPath,
        int pageIndex,
        string? password = null) {

        return PdfiumRasterizer.HasExtractableText(pdfPath, pageIndex, password);
    }

    public static ArchiveCreationResult CreateArchive(
        string pdfPath,
        string outputPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        CreateArchiveCore(pdfPath, outputPath, renderOptions, creationOptions, null, cancellationToken, progress);

    internal static ArchiveCreationResult CreateArchiveWithEngine(
        string pdfPath,
        string outputPath,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        IOcrEngine ocrEngine,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        CreateArchiveCore(pdfPath, outputPath, renderOptions, creationOptions, ocrEngine, cancellationToken, progress);

    private static ArchiveCreationResult CreateArchiveCore(
        string pdfPath,
        string outputPath,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        IOcrEngine? ocrEngine,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        renderOptions ??= new PdfRenderOptions();
        creationOptions ??= new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
        };
        creationOptions = WithRenderDpi(creationOptions, renderOptions.Dpi);
        if (renderOptions.ImportMetadata) {
            PdfMetadata metadata = PdfiumRasterizer.GetMetadata(pdfPath, renderOptions.Password);
            creationOptions = WithDocumentMetadata(creationOptions, metadata.ToArchiveMetadata());
        }

        string tempDirectory = CreateTempDirectory();
        string targetPath = Path.GetFullPath(outputPath);
        bool needsPostProcessing = renderOptions.TextMode == PdfTextMode.PdfText || renderOptions.Ocr;
        string? stagingPath = needsPostProcessing
            ? CreateSiblingTempPath(targetPath)
            : null;
        try {
            IReadOnlyList<string> pages = RenderPagesToFiles(
                pdfPath,
                tempDirectory,
                renderOptions,
                cancellationToken,
                progress);
            var request = new ImportRequest {
                IncludeRootFolder = false,
                Recursive = false,
                PreserveHierarchy = false,
            };
            foreach (string page in pages) {
                request.Sources.Add(page);
            }
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationResult result = ArchiveCreator.Create(
                plan,
                stagingPath ?? targetPath,
                creationOptions,
                cancellationToken,
                progress);
            if (stagingPath != null) {
                IReadOnlyList<int> pageNumbers = ResolvePageNumbers(
                    PdfiumRasterizer.GetPageCount(pdfPath, renderOptions.Password),
                    renderOptions);
                if (renderOptions.TextMode == PdfTextMode.PdfText) {
                    var texts = new Dictionary<int, DjVuPageText>();
                    for (int i = 0; i < pageNumbers.Count; i++) {
                        cancellationToken.ThrowIfCancellationRequested();
                        DjVuPageText? text = PdfTextLayerExtractor.ExtractTextLayer(
                            pdfPath,
                            pageNumbers[i] - 1,
                            renderOptions.Dpi,
                            renderOptions.Password);
                        if (text != null) {
                            texts[i] = text;
                        }
                    }
                    if (texts.Count != 0) {
                        ArchiveTextLayerWriter.Apply(stagingPath, texts, cancellationToken, progress);
                    }
                }
                if (renderOptions.Ocr) {
                    ArchiveOcrService.RecognizeWithEngine(
                        stagingPath,
                        new OcrOptions {
                            Language = renderOptions.OcrLanguage,
                            TessdataPath = renderOptions.OcrTessdataPath,
                            ReplaceExisting = renderOptions.OcrReplaceExisting,
                            MinConfidence = renderOptions.OcrMinConfidence,
                        },
                        ocrEngine ?? new TesseractOcrEngine(),
                        cancellationToken,
                        progress);
                }
                PublishArchive(stagingPath, targetPath, creationOptions.AllowOverwrite);
                stagingPath = null;
                return result with { OutputPath = targetPath };
            }
            return result;
        } finally {
            DeleteDirectory(tempDirectory);
            if (stagingPath != null) {
                DeleteFile(stagingPath);
            }
        }
    }

    public static ArchiveEditResult AddToArchive(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        AddToArchiveCore(archivePath, pdfPath, folderPath, renderOptions, creationOptions, null, cancellationToken, progress);

    internal static ArchiveEditResult AddToArchiveWithEngine(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        IOcrEngine ocrEngine,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        AddToArchiveCore(archivePath, pdfPath, folderPath, renderOptions, creationOptions, ocrEngine, cancellationToken, progress);

    private static ArchiveEditResult AddToArchiveCore(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        IOcrEngine? ocrEngine,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        renderOptions ??= new PdfRenderOptions();
        creationOptions ??= new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
        };
        creationOptions = WithRenderDpi(creationOptions, renderOptions.Dpi);
        PdfMetadata? importedMetadata = renderOptions.ImportMetadata
            ? PdfiumRasterizer.GetMetadata(pdfPath, renderOptions.Password)
            : null;
        bool needsMetadata = importedMetadata != null && !importedMetadata.IsEmpty;
        string tempDirectory = CreateTempDirectory();
        string targetPath = Path.GetFullPath(archivePath);
        ArchiveFileSnapshot snapshot = ArchiveFileSnapshot.Capture(targetPath);
        try {
            IReadOnlyList<string> pages = RenderPagesToFiles(
                pdfPath,
                tempDirectory,
                renderOptions,
                cancellationToken,
                progress);
            (ArchiveEditResult editResult, IReadOnlyDictionary<string, int> pageIndices) =
                ArchiveEditor.AddPagesWithPageIndices(
                    archivePath,
                    pages,
                    folderPath,
                    creationOptions,
                    cancellationToken,
                    progress);
            if (needsMetadata) {
                ArchiveEditor.SetDocumentMetadata(
                    archivePath,
                    importedMetadata!.ToArchiveMetadata(),
                    overwriteExisting: false,
                    options: creationOptions,
                    cancellationToken: cancellationToken,
                    progress: progress);
            }
            if (renderOptions.TextMode == PdfTextMode.PdfText || renderOptions.Ocr) {
                IReadOnlyList<int> pageNumbers = ResolvePageNumbers(
                    PdfiumRasterizer.GetPageCount(pdfPath, renderOptions.Password),
                    renderOptions);
                int[] targetPages = ResolveAddedPageIndices(pages, pageIndices);
                int count = Math.Min(targetPages.Length, pageNumbers.Count);
                if (renderOptions.TextMode == PdfTextMode.PdfText) {
                    var texts = new Dictionary<int, DjVuPageText>();
                    for (int i = 0; i < count; i++) {
                        cancellationToken.ThrowIfCancellationRequested();
                        DjVuPageText? text = PdfTextLayerExtractor.ExtractTextLayer(
                            pdfPath,
                            pageNumbers[i] - 1,
                            renderOptions.Dpi,
                            renderOptions.Password);
                        if (text != null) {
                            texts[targetPages[i]] = text;
                        }
                    }
                    if (texts.Count != 0) {
                        ArchiveTextLayerWriter.Apply(archivePath, texts, cancellationToken, progress);
                    }
                }
                if (renderOptions.Ocr) {
                    int[] ocrPages = targetPages.Take(count).ToArray();
                    if (ocrPages.Length != 0) {
                        ArchiveOcrService.RecognizeWithEngine(
                            archivePath,
                            new OcrOptions {
                                Language = renderOptions.OcrLanguage,
                                TessdataPath = renderOptions.OcrTessdataPath,
                                ReplaceExisting = renderOptions.OcrReplaceExisting,
                                MinConfidence = renderOptions.OcrMinConfidence,
                                PageIndices = ocrPages,
                            },
                            ocrEngine ?? new TesseractOcrEngine(),
                            cancellationToken,
                            progress);
                    }
                }
            }
            return editResult;
        } catch {
            snapshot.Restore();
            throw;
        } finally {
            snapshot.Dispose();
            DeleteDirectory(tempDirectory);
        }
    }

    private static IReadOnlyList<string> RenderPagesToFiles(
        string pdfPath,
        string directory,
        PdfRenderOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        int pageCount = PdfiumRasterizer.GetPageCount(pdfPath, options.Password);
        IReadOnlyList<int> pages = ResolvePageNumbers(pageCount, options);
        var files = new List<string>();
        int total = pages.Count;
        foreach (int page in pages) {
            cancellationToken.ThrowIfCancellationRequested();
            using SKBitmap bitmap = PdfiumRasterizer.RenderPage(
                pdfPath,
                page - 1,
                options.Dpi,
                options.Password,
                cancellationToken);
            string file = Path.Combine(
                directory,
                "page-" + page.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".png");
            using (SKImage image = SKImage.FromBitmap(bitmap))
            using (SKData data = image.Encode(SKEncodedImageFormat.Png, 100)
                ?? throw new InvalidOperationException("Не удалось закодировать страницу PDF."))
            using (FileStream stream = File.Create(file)) {
                data.SaveTo(stream);
            }
            files.Add(file);
            progress?.Report(new ArchiveProgress("pdf", files.Count, total, "Страница " + page));
        }
        return files;
    }

    private static int[] ResolveAddedPageIndices(
        IReadOnlyList<string> sourceFiles,
        IReadOnlyDictionary<string, int> pageIndices) {

        var result = new int[sourceFiles.Count];
        for (int i = 0; i < sourceFiles.Count; i++) {
            string key = ArchivePage.NormalizePath(Path.GetFileName(sourceFiles[i]));
            if (!pageIndices.TryGetValue(key, out int index)) {
                throw new InvalidOperationException("The added page was not found: " + key);
            }
            result[i] = index;
        }
        return result;
    }

    private static IReadOnlyList<int> ResolvePageNumbers(int pageCount, PdfRenderOptions options) {
        IReadOnlyList<int> pages;
        if (options.Pages != null) {
            pages = options.Pages
                .Where(page => page >= 1 && page <= pageCount)
                .Distinct()
                .OrderBy(page => page)
                .ToArray();
        } else {
            int first = Math.Max(1, options.FirstPage ?? 1);
            int last = Math.Min(pageCount, options.LastPage ?? pageCount);
            pages = Enumerable.Range(first, Math.Max(0, last - first + 1)).ToArray();
        }
        if (pages.Count == 0) {
            throw new ArgumentOutOfRangeException(nameof(options), "Некорректный диапазон страниц PDF.");
        }
        return pages;
    }

    private static ArchiveCreationOptions WithRenderDpi(
        ArchiveCreationOptions options,
        int renderDpi) {

        if (options.EncodeOptions.Dpi > 0) {
            return options;
        }
        var encode = new DjVuEncodeOptions {
            Dpi = renderDpi,
            Lossless = options.EncodeOptions.Lossless,
            Quality = options.EncodeOptions.Quality,
            LossLevel = options.EncodeOptions.LossLevel,
            Clean = options.EncodeOptions.Clean,
            PaletteColors = options.EncodeOptions.PaletteColors,
            CancellationToken = options.EncodeOptions.CancellationToken,
        };
        return CopyOptions(options, encode, options.DocumentMetadata);
    }

    private static ArchiveCreationOptions WithDocumentMetadata(
        ArchiveCreationOptions options,
        IReadOnlyDictionary<string, string> metadata) {

        if (metadata == null || metadata.Count == 0) {
            return options;
        }
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> item in metadata) {
            merged[item.Key] = item.Value;
        }
        if (options.DocumentMetadata != null) {
            foreach (KeyValuePair<string, string> item in options.DocumentMetadata) {
                merged[item.Key] = item.Value;
            }
        }
        return CopyOptions(options, options.EncodeOptions, merged);
    }

    private static ArchiveCreationOptions CopyOptions(
        ArchiveCreationOptions options,
        DjVuEncodeOptions encodeOptions,
        IReadOnlyDictionary<string, string>? documentMetadata) {

        return new ArchiveCreationOptions {
            AllowOverwrite = options.AllowOverwrite,
            EncoderOptions = options.EncoderOptions,
            EncodeOptions = encodeOptions,
            RequireOutline = options.RequireOutline,
            TempDirectory = options.TempDirectory,
            MergePolicy = options.MergePolicy,
            MaxDegreeOfParallelism = options.MaxDegreeOfParallelism,
            NoReencode = options.NoReencode,
            SortOrder = options.SortOrder,
            ConfirmSkipImage = options.ConfirmSkipImage,
            DocumentMetadata = documentMetadata,
        };
    }

    private static string CreateTempDirectory() {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-pdf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static string CreateSiblingTempPath(string targetPath) {
        string directory = Path.GetDirectoryName(targetPath) ?? Path.GetTempPath();
        Directory.CreateDirectory(directory);
        return Path.Combine(
            directory,
            "." + Path.GetFileName(targetPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
    }

    private static void PublishArchive(string sourcePath, string targetPath, bool allowOverwrite) {
        if (File.Exists(targetPath)) {
            if (!allowOverwrite) {
                throw new IOException("Файл уже существует. Перезапись не разрешена: " + targetPath);
            }
            try {
                File.Replace(sourcePath, targetPath, null);
            } catch (PlatformNotSupportedException) {
                File.Move(sourcePath, targetPath, overwrite: true);
            }
        } else {
            File.Move(sourcePath, targetPath);
        }
    }

    private sealed class ArchiveFileSnapshot : IDisposable {

        private readonly string directory;
        private readonly List<(string OriginalPath, string BackupPath)> files;

        private ArchiveFileSnapshot(
            string directory,
            List<(string OriginalPath, string BackupPath)> files) {

            this.directory = directory;
            this.files = files;
        }

        public static ArchiveFileSnapshot Capture(string targetPath) {
            string tempDirectory = CreateTempDirectory();
            var files = new List<(string OriginalPath, string BackupPath)>();
            try {
                var paths = new List<string> { targetPath };
                paths.AddRange(DocumentAccess.GetIndirectDependencyPaths(targetPath));
                StringComparer comparer = OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                int index = 0;
                foreach (string path in paths.Distinct(comparer)) {
                    if (!File.Exists(path)) {
                        continue;
                    }
                    string backup = Path.Combine(
                        tempDirectory,
                        (index++).ToString("D8", System.Globalization.CultureInfo.InvariantCulture) + ".bin");
                    File.Copy(path, backup, overwrite: false);
                    files.Add((path, backup));
                }
            } catch {
                DeleteDirectory(tempDirectory);
                throw;
            }
            return new ArchiveFileSnapshot(tempDirectory, files);
        }

        public void Restore() {
            foreach ((string originalPath, string backupPath) in this.files) {
                try {
                    if (File.Exists(backupPath)) {
                        string? parent = Path.GetDirectoryName(originalPath);
                        if (!string.IsNullOrEmpty(parent)) {
                            Directory.CreateDirectory(parent);
                        }
                        File.Copy(backupPath, originalPath, overwrite: true);
                    }
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
            }
        }

        public void Dispose() {
            DeleteDirectory(this.directory);
        }
    }

    private static void DeleteFile(string path) {
        try {
            if (File.Exists(path)) {
                File.Delete(path);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static void DeleteDirectory(string directory) {
        try {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
