using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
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

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }

        ArchiveInfo archive = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(archive.Tree, nodePath, pageIndices);
        if (pageIndexes.Count == 0) {
            throw new InvalidOperationException("Не выбрано ни одной страницы для экспорта в PDF.");
        }

        using DjVuDocument document = DocumentAccess.Open(archivePath);
        if (includeOutline) {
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
                            includeTextLayer,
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
            includeTextLayer,
            cancellationToken,
            progress);
    }

    private static int RenderPages(
        string archivePath,
        DjVuDocument document,
        Stream output,
        IReadOnlyList<int> pageIndexes,
        bool includeTextLayer,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        // Use the DPI constructor: the zero-initialized struct sets JPEG quality to 0.
        SKDocumentPdfMetadata metadata = new(SKDocumentPdfMetadata.DefaultRasterDpi) {
            Title = Path.GetFileNameWithoutExtension(archivePath),
            Creator = "SARAFF DjVuFolio",
        };
        using SKDocument pdf = SKDocument.CreatePdf(output, metadata)
            ?? throw new InvalidOperationException("Не удалось создать PDF-документ.");
        using SKTypeface typeface = SKTypeface.FromFamilyName("Arial") ?? SKTypeface.Default;
        int count = 0;
        foreach (int pageIndex in pageIndexes) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuPageInfo pageInfo = document.ReadPageInfo(pageIndex);
            int dpi = pageInfo.Dpi > 0 ? pageInfo.Dpi : 300;
            float scale = 72f / dpi;
            float pageWidth = pageInfo.Width * scale;
            float pageHeight = pageInfo.Height * scale;

            DjVuBitmap rendered = document.RenderPage(pageIndex, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                ApplyInitialRotation = false,
                CancellationToken = cancellationToken,
            });
            using SKBitmap bitmap = SkiaPageImageEncoder.ToSkiaBitmap(rendered);
            SKCanvas canvas = pdf.BeginPage(pageWidth, pageHeight);
            canvas.DrawBitmap(bitmap, new SKRect(0, 0, pageWidth, pageHeight));

            if (includeTextLayer) {
                DjVuPageText? text = document.GetPageTextInfo(pageIndex);
                if (text != null) {
                    DrawTextLayer(canvas, text, scale, pageHeight, typeface);
                }
            }
            pdf.EndPage();
            count++;
            progress?.Report(new ArchiveProgress("pdf", count, pageIndexes.Count, "Страница " + (pageIndex + 1)));
        }
        pdf.Close();
        return count;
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
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            ArchiveNode? node = tree.FindNode(nodePath!);
            if (node == null) {
                throw new InvalidOperationException("Узел архива не найден: " + nodePath);
            }
            return node switch {
                ArchivePage page => new[] { page.PageIndex },
                ArchiveFolder folder => tree.EnumeratePages(folder).Select(page => page.PageIndex).ToArray(),
                _ => Array.Empty<int>(),
            };
        }
        return tree.EnumeratePages().Select(page => page.PageIndex).ToArray();
    }
}
