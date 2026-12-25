using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Ocr;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Exports DjVu pages to a PDF document with an optional invisible text layer.
/// </summary>
public static class SkiaPdfExporter {

    /// <summary>
    /// Exports selected pages to PDF.
    /// </summary>
    public static int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        bool includeTextLayer = true,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        bool includeOutline = true) {

        return Export(
            archivePath,
            output,
            new PdfExportOptions {
                NodePath = nodePath,
                PageIndices = pageIndices,
                IncludeTextLayer = includeTextLayer,
                IncludeOutline = includeOutline,
            },
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Exports selected pages to PDF using extended export options.
    /// </summary>
    public static int Export(
        string archivePath,
        Stream output,
        PdfExportOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ExportWithEngine(archivePath, output, options, null, cancellationToken, progress);

    internal static int ExportWithEngine(
        string archivePath,
        Stream output,
        PdfExportOptions options,
        IOcrEngine? ocrEngine,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        if (options == null) {
            throw new ArgumentNullException(nameof(options));
        }
        if (options.JpegQuality < 1 || options.JpegQuality > 100) {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Качество JPEG должно быть в диапазоне от 1 до 100.");
        }

        ArchiveInfo archive = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(
            archive.Tree,
            options.NodePath,
            options.NodePaths,
            options.PageIndices);
        if (pageIndexes.Count == 0) {
            throw new InvalidOperationException("Не выбрано ни одной страницы для экспорта в PDF.");
        }
        PdfMetadata metadata = ResolveMetadata(archive, options.Metadata);

        using DjVuDocument document = DocumentAccess.Open(archivePath);
        OcrRenderContext? ocr = null;
        if (options.Ocr && options.IncludeTextLayer && RequiresOcr(document, pageIndexes, options)) {
            string language = string.IsNullOrWhiteSpace(options.OcrLanguage)
                ? "rus+eng"
                : options.OcrLanguage;
            IOcrEngine engine = ocrEngine ?? new TesseractOcrEngine();
            string? tessdataPath = options.OcrTessdataPath;
            if (engine is TesseractOcrEngine) {
                tessdataPath = TesseractOcrEngine.ResolveTessdata(options.OcrTessdataPath);
                TesseractOcrEngine.EnsureLanguages(tessdataPath, language);
            }
            ocr = new OcrRenderContext(
                engine,
                tessdataPath,
                language,
                CreateTempDirectory());
        }
        try {
            if (options.IncludeOutline) {
                IReadOnlyList<PdfOutlineEntry> outline = BuildOutline(archive, pageIndexes);
                if (outline.Count != 0) {
                    string temporaryDirectory = ResolveStagingDirectory(output);
                    Directory.CreateDirectory(temporaryDirectory);
                    string temporary = Path.Combine(
                        temporaryDirectory,
                        "dvfolio-pdf-" + Guid.NewGuid().ToString("N") + ".tmp");
                    try {
                        int count;
                        using (FileStream stream = File.Create(temporary)) {
                            count = RenderPages(
                                archivePath,
                                document,
                                stream,
                                pageIndexes,
                                options,
                                metadata,
                                ocr,
                                cancellationToken,
                                progress);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        PdfOutlineInjector.Apply(
                            temporary,
                            output,
                            outline,
                            pageIndexes.Count,
                            cancellationToken);
                        return count;
                    } finally {
                        try {
                            if (File.Exists(temporary)) {
                                File.Delete(temporary);
                            }
                        } catch (IOException) {
                        } catch (UnauthorizedAccessException) {
                        }
                    }
                }
            }
            return RenderPages(
                archivePath,
                document,
                output,
                pageIndexes,
                options,
                metadata,
                ocr,
                cancellationToken,
                progress);
        } finally {
            if (ocr != null) {
                DeleteDirectory(ocr.TempDirectory);
            }
        }
    }

    private static bool RequiresOcr(
        DjVuDocument document,
        IReadOnlyList<int> pageIndexes,
        PdfExportOptions options) {

        foreach (int pageIndex in pageIndexes) {
            if (options.OcrReplaceExisting) {
                return true;
            }
            DjVuPageText? existing = document.GetPageTextInfo(pageIndex);
            if (existing == null || string.IsNullOrWhiteSpace(existing.Text)) {
                return true;
            }
        }
        return false;
    }

    private static int RenderPages(
        string archivePath,
        DjVuDocument document,
        Stream output,
        IReadOnlyList<int> pageIndexes,
        PdfExportOptions options,
        PdfMetadata metadata,
        OcrRenderContext? ocr,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        // Use the DPI constructor: the zero-initialized struct sets JPEG quality to 0.
        int encodingQuality = options.ImageCompression == PdfImageCompression.Jpeg
            ? options.JpegQuality
            : SKDocumentPdfMetadata.DefaultEncodingQuality;
        SKDocumentPdfMetadata pdfMetadata = new(
            SKDocumentPdfMetadata.DefaultRasterDpi,
            encodingQuality) {
            Title = metadata.Title ?? "",
            Author = metadata.Author ?? "",
            Subject = metadata.Subject ?? "",
            Keywords = metadata.Keywords ?? "",
            Creator = metadata.Creator ?? "",
            Producer = metadata.Producer ?? "",
            Creation = PdfMetadata.TryParseDate(metadata.CreationDate),
            Modified = PdfMetadata.TryParseDate(metadata.ModDate),
        };
        using SKDocument pdf = SKDocument.CreatePdf(output, pdfMetadata)
            ?? throw new InvalidOperationException("Не удалось создать PDF-документ.");
        using SKTypeface typeface = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        int count = 0;
        foreach (int pageIndex in pageIndexes) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuPageInfo pageInfo = document.ReadPageInfo(pageIndex);
            int dpi = pageInfo.Dpi > 0 ? pageInfo.Dpi : 300;
            float scale = 72f / dpi;
            int sourceWidth = pageInfo.Width;
            int sourceHeight = pageInfo.Height;
            PdfRotation rotation = options.Rotation;
            if (options.ApplyPageRotation) {
                rotation = CombineRotations(rotation, FromDjVuRotation(pageInfo.Rotation));
            }

            DjVuBitmap rendered = document.RenderPage(pageIndex, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                ApplyInitialRotation = false,
                Rotation = DjVuRotation.None,
                CancellationToken = cancellationToken,
            });
            using SKBitmap raw = SkiaPageImageEncoder.ToSkiaBitmap(rendered);
            SKBitmap? rotated = null;
            SKBitmap bitmap = raw;
            try {
                if (sourceWidth <= 0) {
                    sourceWidth = raw.Width;
                }
                if (sourceHeight <= 0) {
                    sourceHeight = raw.Height;
                }
                if (rotation != PdfRotation.None) {
                    rotated = RotateBitmap(raw, rotation);
                    bitmap = rotated;
                }
                bool swap = rotation is PdfRotation.Rotate90 or PdfRotation.Rotate270;
                int outputWidth = swap ? sourceHeight : sourceWidth;
                int outputHeight = swap ? sourceWidth : sourceHeight;
                float pageWidth = outputWidth * scale;
                float pageHeight = outputHeight * scale;

                SKCanvas canvas = pdf.BeginPage(pageWidth, pageHeight);
                canvas.DrawBitmap(bitmap, new SKRect(0, 0, pageWidth, pageHeight));

                if (options.IncludeTextLayer) {
                    DjVuPageText? existing = document.GetPageTextInfo(pageIndex);
                    if (ocr != null
                        && (options.OcrReplaceExisting
                            || existing == null
                            || string.IsNullOrWhiteSpace(existing.Text))) {
                        DjVuPageText? recognized = RecognizePage(
                            ocr,
                            bitmap,
                            pageIndex,
                            outputWidth,
                            outputHeight,
                            options,
                            cancellationToken);
                        if (recognized != null) {
                            DrawTextLayer(canvas, recognized, scale, pageHeight, typeface);
                        }
                    } else if (existing != null) {
                        DrawRotatedTextLayer(
                            canvas,
                            existing,
                            scale,
                            sourceWidth,
                            sourceHeight,
                            rotation,
                            typeface);
                    }
                }
                pdf.EndPage();
            } finally {
                rotated?.Dispose();
            }
            count++;
            progress?.Report(new ArchiveProgress("pdf", count, pageIndexes.Count, "Страница " + (pageIndex + 1)));
        }
        pdf.Close();
        return count;
    }

    private static DjVuPageText RecognizePage(
        OcrRenderContext ocr,
        SKBitmap bitmap,
        int pageIndex,
        int targetWidth,
        int targetHeight,
        PdfExportOptions options,
        CancellationToken cancellationToken) {

        cancellationToken.ThrowIfCancellationRequested();
        string png = Path.Combine(
            ocr.TempDirectory,
            "page-" + pageIndex.ToString("D4", CultureInfo.InvariantCulture) + ".png");
        using (SKImage image = SKImage.FromBitmap(bitmap))
        using (SKData data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Не удалось подготовить страницу для OCR."))
        using (FileStream stream = File.Create(png)) {
            data.SaveTo(stream);
        }
        try {
            OcrPage recognized = ocr.Engine.RecognizePng(png, ocr.Language, ocr.TessdataPath);
            return ArchiveOcrService.MapPage(
                recognized,
                targetWidth,
                targetHeight,
                bitmap.Width,
                bitmap.Height,
                options.OcrMinConfidence);
        } finally {
            try {
                if (File.Exists(png)) {
                    File.Delete(png);
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    private static SKBitmap RotateBitmap(SKBitmap source, PdfRotation rotation) {
        bool swap = rotation is PdfRotation.Rotate90 or PdfRotation.Rotate270;
        int width = swap ? source.Height : source.Width;
        int height = swap ? source.Width : source.Height;
        var result = new SKBitmap(new SKImageInfo(
            width,
            height,
            source.ColorType,
            source.AlphaType));
        try {
            using var canvas = new SKCanvas(result);
            switch (rotation) {
                case PdfRotation.Rotate90:
                    canvas.Translate(width, 0);
                    canvas.RotateDegrees(90);
                    break;
                case PdfRotation.Rotate180:
                    canvas.Translate(width, height);
                    canvas.RotateDegrees(180);
                    break;
                case PdfRotation.Rotate270:
                    canvas.Translate(0, height);
                    canvas.RotateDegrees(270);
                    break;
            }
            canvas.DrawBitmap(source, 0, 0);
            return result;
        } catch {
            result.Dispose();
            throw;
        }
    }

    private static void DrawRotatedTextLayer(
        SKCanvas canvas,
        DjVuPageText text,
        float scale,
        int sourceWidth,
        int sourceHeight,
        PdfRotation rotation,
        SKTypeface typeface) {

        float sourcePageWidth = sourceWidth * scale;
        float sourcePageHeight = sourceHeight * scale;
        if (rotation == PdfRotation.None) {
            DrawTextLayer(canvas, text, scale, sourcePageHeight, typeface);
            return;
        }
        canvas.Save();
        try {
            switch (rotation) {
                case PdfRotation.Rotate90:
                    canvas.Translate(sourcePageHeight, 0);
                    canvas.RotateDegrees(90);
                    break;
                case PdfRotation.Rotate180:
                    canvas.Translate(sourcePageWidth, sourcePageHeight);
                    canvas.RotateDegrees(180);
                    break;
                case PdfRotation.Rotate270:
                    canvas.Translate(0, sourcePageWidth);
                    canvas.RotateDegrees(270);
                    break;
            }
            DrawTextLayer(canvas, text, scale, sourcePageHeight, typeface);
        } finally {
            canvas.Restore();
        }
    }

    private static PdfRotation FromDjVuRotation(DjVuRotation rotation) {
        return rotation switch {
            DjVuRotation.Rotate90 => PdfRotation.Rotate270,
            DjVuRotation.Rotate180 => PdfRotation.Rotate180,
            DjVuRotation.Rotate270 => PdfRotation.Rotate90,
            _ => PdfRotation.None,
        };
    }

    private static PdfRotation CombineRotations(PdfRotation left, PdfRotation right) {
        int degrees = ((int)left + (int)right) % 360;
        return degrees switch {
            90 => PdfRotation.Rotate90,
            180 => PdfRotation.Rotate180,
            270 => PdfRotation.Rotate270,
            _ => PdfRotation.None,
        };
    }

    private static PdfMetadata ResolveMetadata(ArchiveInfo archive, PdfMetadata? overrides) {
        PdfMetadata archiveMetadata = PdfMetadata.FromArchiveMetadata(archive.Metadata);
        var result = new PdfMetadata {
            Title = overrides?.Title ?? archiveMetadata.Title,
            Author = overrides?.Author ?? archiveMetadata.Author,
            Subject = overrides?.Subject ?? archiveMetadata.Subject,
            Keywords = overrides?.Keywords ?? archiveMetadata.Keywords,
            Creator = overrides?.Creator ?? archiveMetadata.Creator,
            Producer = overrides?.Producer ?? archiveMetadata.Producer,
            CreationDate = overrides?.CreationDate ?? archiveMetadata.CreationDate,
            ModDate = overrides?.ModDate ?? archiveMetadata.ModDate,
        };
        if (result.Title == null) {
            result.Title = Path.GetFileNameWithoutExtension(archive.Path);
        }
        if (result.Creator == null) {
            result.Creator = "SARAFF DjVuFolio";
        }
        return result;
    }

    private static string ResolveStagingDirectory(Stream output) {
        if (output is FileStream fileStream && !string.IsNullOrWhiteSpace(fileStream.Name)) {
            string? directory = Path.GetDirectoryName(Path.GetFullPath(fileStream.Name));
            if (!string.IsNullOrWhiteSpace(directory)) {
                return directory!;
            }
        }
        return Path.GetTempPath();
    }

    private static string CreateTempDirectory() {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-pdf-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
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

    private static IReadOnlyList<PdfOutlineEntry> BuildOutline(
        ArchiveInfo archive,
        IReadOnlyList<int> pageIndexes) {

        var pageMap = new Dictionary<int, int>(pageIndexes.Count);
        for (int i = 0; i < pageIndexes.Count; i++) {
            pageMap[pageIndexes[i]] = i;
        }
        IReadOnlyList<DjVuBookmark> bookmarks =
            !archive.HasManifest && archive.OriginalBookmarks is { Count: > 0 } original
                ? original
                : ArchiveOutlineBuilder.Build(archive.Tree, archive.ExternalBookmarks);
        IReadOnlyDictionary<string, int>? targetPageMap =
            ArchiveBookmarkMapper.CreateTargetPageMap(archive);
        var result = new List<PdfOutlineEntry>(bookmarks.Count);
        foreach (DjVuBookmark bookmark in bookmarks) {
            PdfOutlineEntry? entry = ConvertBookmark(bookmark, pageMap, targetPageMap);
            if (entry != null) {
                result.Add(entry);
            }
        }
        return result;
    }

    private static PdfOutlineEntry? ConvertBookmark(
        DjVuBookmark bookmark,
        IReadOnlyDictionary<int, int> pageMap,
        IReadOnlyDictionary<string, int>? targetPageMap) {

        int? pageIndex = null;
        string? uri = null;
        int? targetPage = bookmark.PageNumber;
        if ((!targetPage.HasValue || targetPage.Value <= 0)
            && targetPageMap != null
            && ArchiveBookmarkMapper.TryGetIndirectTargetPage(
                bookmark.Target,
                targetPageMap,
                out int indirectPage)) {
            targetPage = indirectPage;
        }
        if (targetPage is int pageNumber && pageNumber > 0) {
            if (pageMap.TryGetValue(pageNumber - 1, out int pdfPage)) {
                pageIndex = pdfPage;
            }
        } else {
            uri = TryGetExternalUri(bookmark.Target);
        }
        var children = new List<PdfOutlineEntry>();
        foreach (DjVuBookmark child in bookmark.Children) {
            PdfOutlineEntry? converted = ConvertBookmark(child, pageMap, targetPageMap);
            if (converted != null) {
                children.Add(converted);
            }
        }
        if (pageIndex == null && uri == null && children.Count == 0) {
            return null;
        }
        string title = string.IsNullOrWhiteSpace(bookmark.Title) ? "Закладка" : bookmark.Title;
        return new PdfOutlineEntry(title, pageIndex, uri, children);
    }

    private static string? TryGetExternalUri(string? target) {
        if (string.IsNullOrWhiteSpace(target)) {
            return null;
        }
        if (!Uri.TryCreate(target, UriKind.Absolute, out Uri? uri)) {
            return null;
        }
        return uri.Scheme switch {
            "http" or "https" or "mailto" or "ftp" => uri.AbsoluteUri,
            _ => null,
        };
    }

    private static void DrawTextLayer(
        SKCanvas canvas,
        DjVuPageText text,
        float scale,
        float pageHeight,
        SKTypeface typeface) {

        using var paint = new SKPaint {
            Color = SKColors.Transparent,
            IsAntialias = true,
            Typeface = typeface,
        };
        foreach (DjVuTextLine line in text.Lines) {
            int index = 0;
            foreach (DjVuTextWord word in line.Words) {
                index++;
                if (string.IsNullOrWhiteSpace(word.Text)) {
                    continue;
                }
                paint.TextSize = Math.Max(1f, word.Height * scale);
                float x = word.X * scale;
                float top = pageHeight - (word.Y + word.Height) * scale;
                float baseline = top - paint.FontMetrics.Ascent;
                canvas.DrawText(word.Text, x, baseline, paint);
                if (index < line.Words.Count) {
                    canvas.DrawText(" ", x + word.Width * scale, baseline, paint);
                }
            }
        }
    }

    private static IReadOnlyList<int> ResolvePages(
        ArchiveTree tree,
        string? nodePath,
        IReadOnlyList<string>? nodePaths,
        IReadOnlyList<int>? pageIndices) {

        tree.RefreshPageIndices();
        if (pageIndices != null) {
            var pages = tree.EnumeratePages().ToDictionary(page => page.PageIndex);
            foreach (int index in pageIndices) {
                if (!pages.ContainsKey(index)) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndices));
                }
            }
            return pageIndices.Distinct().OrderBy(index => index).ToArray();
        }
        if (nodePaths is { Count: > 0 }) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    nodePaths,
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    new[] { nodePath! },
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        return tree.EnumeratePages().Select(page => page.PageIndex).ToArray();
    }

    private sealed record OcrRenderContext(
        IOcrEngine Engine,
        string? TessdataPath,
        string Language,
        string TempDirectory);
}
