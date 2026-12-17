using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Storage;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Extraction;

/// <summary>
/// Defines the output format of an archive extraction.
/// </summary>
public enum ArchiveExtractionFormat {
    DjVuPage,
    TiffImage,
    PngImage,
    JpegImage,
    BmpImage,
    WebPImage,
}

/// <summary>
/// Describes the result of an archive extraction.
/// </summary>
public sealed record ArchiveExtractionResult(
    int FileCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Extracts archive pages to files.
/// </summary>
public static class ArchiveExtractor {

    /// <summary>
    /// Extracts pages according to a plan.
    /// </summary>
    public static ArchiveExtractionResult Extract(
        ArchiveInfo info,
        ExtractionPlan plan,
        ArchiveExtractionFormat format,
        DjVuEncoderOptions? encoderOptions = null,
        DjVuToTiffOptions? tiffOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (info == null) {
            throw new ArgumentNullException(nameof(info));
        }
        if (plan == null) {
            throw new ArgumentNullException(nameof(plan));
        }

        ValidateOutputPaths(info, plan);
        CreateDirectories(plan, cancellationToken);

        return format switch {
            ArchiveExtractionFormat.DjVuPage => ExtractDjVuPages(
                info,
                plan,
                encoderOptions,
                cancellationToken,
                progress),
            ArchiveExtractionFormat.TiffImage => ExtractTiffImages(
                info,
                plan,
                tiffOptions,
                cancellationToken,
                progress),
            ArchiveExtractionFormat.PngImage => ExtractRasterImages(
                info,
                plan,
                RasterImageFormat.Png,
                cancellationToken,
                progress),
            ArchiveExtractionFormat.JpegImage => ExtractRasterImages(
                info,
                plan,
                RasterImageFormat.Jpeg,
                cancellationToken,
                progress),
            ArchiveExtractionFormat.BmpImage => ExtractRasterImages(
                info,
                plan,
                RasterImageFormat.Bmp,
                cancellationToken,
                progress),
            ArchiveExtractionFormat.WebPImage => ExtractRasterImages(
                info,
                plan,
                RasterImageFormat.WebP,
                cancellationToken,
                progress),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
    }

    private static void ValidateOutputPaths(ArchiveInfo info, ExtractionPlan plan) {
        if (string.IsNullOrWhiteSpace(info.Path)) {
            return;
        }
        foreach (ExtractionItem item in plan.Items) {
            if (ArchivePathSanitizer.AreSamePath(item.FullOutputPath, info.Path)) {
                throw new InvalidOperationException(
                    $"The extraction output path '{item.FullOutputPath}' matches the source archive. "
                    + "Choose a different destination or output name.");
            }
        }
    }

    private static void CreateDirectories(ExtractionPlan plan, CancellationToken cancellationToken) {
        foreach (string directory in plan.Directories) {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
        }
    }

    private static ArchiveExtractionResult ExtractDjVuPages(
        ArchiveInfo info,
        ExtractionPlan plan,
        DjVuEncoderOptions? encoderOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        var encoder = new DjVuEncoder(encoderOptions ?? DjVuEnvironment.CreateEncoderOptions());
        var warnings = new List<string>();
        int count = 0;
        DocumentAccess.WithReadPath(info.Path, sourcePath => {
            foreach (ExtractionItem item in plan.Items) {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] page = encoder.ExtractPage(
                    sourcePath,
                    item.Page.PageIndex,
                    new DjVuEncodeOptions { CancellationToken = cancellationToken });
                AtomicFile.WriteAllBytes(item.FullOutputPath, page);
                count++;
                progress?.Report(new ArchiveProgress("extract", count, plan.Items.Count, item.RelativeOutputPath));
            }
        });
        return new ArchiveExtractionResult(count, warnings);
    }

    private static ArchiveExtractionResult ExtractRasterImages(
        ArchiveInfo info,
        ExtractionPlan plan,
        RasterImageFormat format,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        var warnings = new List<string>();
        int count = 0;
        using DjVuDocument document = DocumentAccess.Open(info.Path);
        foreach (ExtractionItem item in plan.Items) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuBitmap bitmap = document.RenderPage(item.Page.PageIndex, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                CancellationToken = cancellationToken,
            });
            AtomicFile.Write(item.FullOutputPath, stream => {
                SkiaPageImageEncoder.Encode(bitmap, stream, format);
            });
            count++;
            progress?.Report(new ArchiveProgress("extract", count, plan.Items.Count, item.RelativeOutputPath));
        }
        return new ArchiveExtractionResult(count, warnings);
    }

    private static ArchiveExtractionResult ExtractTiffImages(
        ArchiveInfo info,
        ExtractionPlan plan,
        DjVuToTiffOptions? tiffOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        DjVuToTiffOptions options = tiffOptions ?? new DjVuToTiffOptions();
        var warnings = new List<string>();
        int count = 0;
        using DjVuDocument document = DocumentAccess.Open(info.Path);
        var converter = new DjVuToTiffConverter(options);
        foreach (ExtractionItem item in plan.Items) {
            cancellationToken.ThrowIfCancellationRequested();
            AtomicFile.Write(item.FullOutputPath, stream => {
                converter.ConvertPage(document, item.Page.PageIndex, stream, options);
            });
            count++;
            progress?.Report(new ArchiveProgress("extract", count, plan.Items.Count, item.RelativeOutputPath));
        }
        return new ArchiveExtractionResult(count, warnings);
    }
}
