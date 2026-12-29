using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Printing;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Composes selected archive pages into sheet-sized PDF pages according to a print layout.
/// </summary>
public static class PrintSheetPdfComposer {

    private const double MillimetersPerInch = 25.4;
    private const double PointsPerInch = 72.0;

    public static IReadOnlyList<PrintSheet> Compose(
        string archivePath,
        Stream output,
        IReadOnlyList<int> pageIndices,
        PrintLayoutOptions layoutOptions,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        if (pageIndices == null) {
            throw new ArgumentNullException(nameof(pageIndices));
        }
        if (layoutOptions == null) {
            throw new ArgumentNullException(nameof(layoutOptions));
        }
        if (pageIndices.Count == 0) {
            throw new InvalidOperationException("Не выбрано ни одной страницы для печати.");
        }

        using DjVuDocument document = DocumentAccess.Open(archivePath);
        var pageInfos = new Dictionary<int, PageMetrics>();
        var layoutPages = new List<PrintLayoutPage>(pageIndices.Count);
        foreach (int pageIndex in pageIndices) {
            cancellationToken.ThrowIfCancellationRequested();
            PageMetrics metrics = ReadMetrics(document, pageIndex);
            pageInfos[pageIndex] = metrics;
            layoutPages.Add(new PrintLayoutPage(metrics.PageIndex, metrics.WidthMm, metrics.HeightMm));
        }
        IReadOnlyList<PrintSheet> sheets = PrintLayoutEngine.Calculate(layoutPages, layoutOptions);
        var metadata = new SKDocumentPdfMetadata(SKDocumentPdfMetadata.DefaultRasterDpi, SKDocumentPdfMetadata.DefaultEncodingQuality) {
            Title = Path.GetFileNameWithoutExtension(archivePath),
            Creator = "SARAFF DjVuFolio",
            Producer = "SARAFF DjVuFolio",
        };
        using SKDocument pdf = SKDocument.CreatePdf(output, metadata)
            ?? throw new InvalidOperationException("Не удалось создать PDF-документ для печати.");
        int completed = 0;
        foreach (PrintSheet sheet in sheets) {
            cancellationToken.ThrowIfCancellationRequested();
            float pageWidth = (float)(sheet.WidthMm / MillimetersPerInch * PointsPerInch);
            float pageHeight = (float)(sheet.HeightMm / MillimetersPerInch * PointsPerInch);
            SKCanvas canvas = pdf.BeginPage(pageWidth, pageHeight);
            canvas.Clear(SKColors.White);
            foreach (PrintPagePlacement placement in sheet.Pages) {
                cancellationToken.ThrowIfCancellationRequested();
                PageMetrics metrics = pageInfos[placement.PageIndex];
                using SKBitmap bitmap = RenderPageBitmap(document, metrics, cancellationToken);
                var destination = new SKRect(
                    (float)(placement.XMm / MillimetersPerInch * PointsPerInch),
                    (float)(placement.YMm / MillimetersPerInch * PointsPerInch),
                    (float)((placement.XMm + placement.WidthMm) / MillimetersPerInch * PointsPerInch),
                    (float)((placement.YMm + placement.HeightMm) / MillimetersPerInch * PointsPerInch));
                using var paint = new SKPaint {
                    IsAntialias = true,
                    FilterQuality = SKFilterQuality.High,
                };
                canvas.DrawBitmap(bitmap, destination, paint);
                completed++;
                progress?.Report(new ArchiveProgress(
                    "print",
                    completed,
                    pageIndices.Count,
                    "Страница " + (placement.PageIndex + 1)));
            }
            pdf.EndPage();
        }
        pdf.Close();
        return sheets;
    }

    public static IReadOnlyList<PrintLayoutPage> ReadLayoutPages(
        string archivePath,
        IReadOnlyList<int> pageIndices,
        CancellationToken cancellationToken = default) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (pageIndices == null) {
            throw new ArgumentNullException(nameof(pageIndices));
        }
        using DjVuDocument document = DocumentAccess.Open(archivePath);
        var result = new List<PrintLayoutPage>(pageIndices.Count);
        foreach (int pageIndex in pageIndices) {
            cancellationToken.ThrowIfCancellationRequested();
            PageMetrics metrics = ReadMetrics(document, pageIndex);
            result.Add(new PrintLayoutPage(metrics.PageIndex, metrics.WidthMm, metrics.HeightMm));
        }
        return result;
    }

    private static PageMetrics ReadMetrics(DjVuDocument document, int pageIndex) {
        DjVuPageInfo pageInfo = document.ReadPageInfo(pageIndex);
        int dpi = pageInfo.Dpi > 0 ? pageInfo.Dpi : 300;
        int sourceWidth = pageInfo.Width > 0 ? pageInfo.Width : 1;
        int sourceHeight = pageInfo.Height > 0 ? pageInfo.Height : 1;
        PdfRotation rotation = FromDjVuRotation(pageInfo.Rotation);
        bool swap = rotation is PdfRotation.Rotate90 or PdfRotation.Rotate270;
        double widthPx = swap ? sourceHeight : sourceWidth;
        double heightPx = swap ? sourceWidth : sourceHeight;
        return new PageMetrics(
            pageIndex,
            widthPx / dpi * MillimetersPerInch,
            heightPx / dpi * MillimetersPerInch,
            rotation);
    }

    private static SKBitmap RenderPageBitmap(
        DjVuDocument document,
        PageMetrics metrics,
        CancellationToken cancellationToken) {

        DjVuBitmap rendered = document.RenderPage(metrics.PageIndex, new DjVuRenderOptions {
            PixelFormat = DjVuPixelFormat.Rgb24,
            ApplyInitialRotation = false,
            Rotation = DjVuRotation.None,
            CancellationToken = cancellationToken,
        });
        using SKBitmap raw = SkiaPageImageEncoder.ToSkiaBitmap(rendered);
        if (metrics.Rotation == PdfRotation.None) {
            return raw.Copy();
        }
        return RotateBitmap(raw, metrics.Rotation);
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

    private static PdfRotation FromDjVuRotation(DjVuRotation rotation) {
        return rotation switch {
            DjVuRotation.Rotate90 => PdfRotation.Rotate270,
            DjVuRotation.Rotate180 => PdfRotation.Rotate180,
            DjVuRotation.Rotate270 => PdfRotation.Rotate90,
            _ => PdfRotation.None,
        };
    }

    private sealed record PageMetrics(
        int PageIndex,
        double WidthMm,
        double HeightMm,
        PdfRotation Rotation);
}
