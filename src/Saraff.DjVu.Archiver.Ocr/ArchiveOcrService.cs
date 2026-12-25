using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Storage;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Ocr;

/// <summary>
/// Options for archive OCR.
/// </summary>
public sealed class OcrOptions {

    public string Language { get; set; } = "rus+eng";

    public string? TessdataPath { get; set; }

    public bool ReplaceExisting { get; set; } = true;

    /// <summary>
    /// Gets or sets the minimum word confidence (0-100) kept in the text layer.
    /// </summary>
    public double MinConfidence { get; set; }

    public string? NodePath { get; set; }

    public IReadOnlyList<int>? PageIndices { get; set; }
}

/// <summary>
/// Adds recognized text layers to DjVu pages.
/// </summary>
public static class ArchiveOcrService {

    public static int Recognize(
        string archivePath,
        OcrOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        RecognizeWithEngine(archivePath, options, new TesseractOcrEngine(), cancellationToken, progress);

    internal static int RecognizeWithEngine(
        string archivePath,
        OcrOptions? options,
        IOcrEngine engine,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (engine == null) {
            throw new ArgumentNullException(nameof(engine));
        }
        options ??= new OcrOptions();
        if (double.IsNaN(options.MinConfidence)
            || double.IsInfinity(options.MinConfidence)
            || options.MinConfidence < 0
            || options.MinConfidence > 100) {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "Порог уверенности OCR должен быть в диапазоне от 0 до 100.");
        }
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(info.Tree, options.NodePath, options.PageIndices);
        if (pageIndexes.Count == 0) {
            throw new InvalidOperationException("Не выбрано ни одной страницы для OCR.");
        }
        using (DjVuDocument document = DocumentAccess.Open(archivePath)) {
            if (!pageIndexes.Any(
                pageIndex => options.ReplaceExisting
                    || string.IsNullOrWhiteSpace(document.GetPageText(pageIndex)))) {
                return 0;
            }
        }
        string? tessdataPath = options.TessdataPath;
        if (engine is TesseractOcrEngine) {
            tessdataPath = TesseractOcrEngine.ResolveTessdata(options.TessdataPath);
            TesseractOcrEngine.EnsureLanguages(tessdataPath, options.Language);
        }

        var recognized = new Dictionary<int, DjVuPageText>();
        string tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-ocr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try {
            using (DjVuDocument document = DocumentAccess.Open(archivePath)) {
                int processed = 0;
                foreach (int pageIndex in pageIndexes) {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!options.ReplaceExisting && !string.IsNullOrWhiteSpace(document.GetPageText(pageIndex))) {
                        processed++;
                        progress?.Report(new ArchiveProgress("ocr", processed, pageIndexes.Count, "Пропуск #" + (pageIndex + 1)));
                        continue;
                    }

                    DjVuPageInfo pageInfo = document.ReadPageInfo(pageIndex);
                    DjVuBitmap rendered = document.RenderPage(pageIndex, new DjVuRenderOptions {
                        PixelFormat = DjVuPixelFormat.Rgb24,
                        ApplyInitialRotation = false,
                        CancellationToken = cancellationToken,
                    });
                    string png = Path.Combine(tempDirectory, "page-" + pageIndex.ToString("D4") + ".png");
                    using (SKBitmap bitmap = SkiaPageImageEncoder.ToSkiaBitmap(rendered)) {
                        using SKImage image = SKImage.FromBitmap(bitmap);
                        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100)
                            ?? throw new InvalidOperationException("Не удалось сохранить страницу для OCR.");
                        using FileStream stream = File.Create(png);
                        data.SaveTo(stream);
                    }

                    OcrPage ocr = engine.RecognizePng(png, options.Language, tessdataPath);
                    DjVuPageText text = MapPage(
                        ocr,
                        pageInfo.Width,
                        pageInfo.Height,
                        rendered.Width,
                        rendered.Height,
                        options.MinConfidence);
                    recognized[pageIndex] = text;
                    processed++;
                    progress?.Report(new ArchiveProgress("ocr", processed, pageIndexes.Count, "Страница " + (pageIndex + 1)));
                }
            }

            ArchiveTextLayerWriter.Apply(
                archivePath,
                recognized,
                cancellationToken,
                progress);
            return recognized.Count;
        } finally {
            try {
                if (Directory.Exists(tempDirectory)) {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    public static DjVuPageText MapPage(
        OcrPage page,
        int pageWidth,
        int pageHeight,
        int sourceWidth,
        int sourceHeight,
        double minConfidence = 0) {

        double sx = (double)pageWidth / Math.Max(1, sourceWidth);
        double sy = (double)pageHeight / Math.Max(1, sourceHeight);
        var lines = new List<DjVuTextLine>();
        foreach (OcrLine line in page.Lines) {
            var words = new List<DjVuTextWord>();
            int minX = int.MaxValue;
            int minY = int.MaxValue;
            int maxX = 0;
            int maxY = 0;
            foreach (OcrWord word in line.Words) {
                if (minConfidence > 0 && word.Confidence < minConfidence) {
                    continue;
                }
                int x = Math.Clamp((int)Math.Round(word.X * sx), 0, Math.Max(0, pageWidth - 1));
                int y = Math.Clamp(
                    (int)Math.Round((sourceHeight - (word.Y + word.Height)) * sy),
                    0,
                    Math.Max(0, pageHeight - 1));
                int width = Math.Clamp((int)Math.Round(word.Width * sx), 1, Math.Max(1, pageWidth - x));
                int height = Math.Clamp((int)Math.Round(word.Height * sy), 1, Math.Max(1, pageHeight - y));
                var mapped = new DjVuTextWord(word.Text, x, y, width, height);
                words.Add(mapped);
                minX = Math.Min(minX, x);
                minY = Math.Min(minY, y);
                maxX = Math.Max(maxX, x + width);
                maxY = Math.Max(maxY, y + height);
            }
            if (words.Count != 0) {
                lines.Add(new DjVuTextLine(
                    minX,
                    minY,
                    Math.Max(1, maxX - minX),
                    Math.Max(1, maxY - minY),
                    words));
            }
        }
        return new DjVuPageText(0, 0, pageWidth, pageHeight, lines);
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
