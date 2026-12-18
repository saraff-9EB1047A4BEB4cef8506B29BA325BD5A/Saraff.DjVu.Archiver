using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Tiff;
using Saraff.Tiff;
using Saraff.Tiff.Core;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Describes non-destructive adjustments applied to an acquired scan page.
/// </summary>
public sealed class ScanPageEditState {

    /// <summary>
    /// Gets or sets the clockwise rotation in quarter turns (0..3).
    /// </summary>
    public int RotationQuarterTurns { get; set; }

    /// <summary>
    /// Gets or sets the brightness adjustment in the range -100..100.
    /// </summary>
    public double Brightness { get; set; }

    /// <summary>
    /// Gets or sets the contrast adjustment in the range -100..100.
    /// </summary>
    public double Contrast { get; set; }

    /// <summary>
    /// Gets a value indicating whether the state does not change the page.
    /// </summary>
    public bool IsIdentity => this.RotationQuarterTurns % 4 == 0 && this.Brightness == 0 && this.Contrast == 0;

    /// <summary>
    /// Creates a copy of the edit state.
    /// </summary>
    public ScanPageEditState Clone() {
        return new ScanPageEditState {
            RotationQuarterTurns = this.RotationQuarterTurns,
            Brightness = this.Brightness,
            Contrast = this.Contrast,
        };
    }

    /// <summary>
    /// Normalizes rotation and clamps brightness/contrast ranges.
    /// </summary>
    public void Normalize() {
        this.RotationQuarterTurns = ((this.RotationQuarterTurns % 4) + 4) % 4;
        this.Brightness = Clamp(this.Brightness);
        this.Contrast = Clamp(this.Contrast);
    }

    private static double Clamp(double value) {
        if (double.IsNaN(value) || double.IsInfinity(value)) {
            return 0;
        }
        return Math.Min(100, Math.Max(-100, value));
    }
}

/// <summary>
/// Describes decoded scan page dimensions and resolution.
/// </summary>
public sealed record ScanPageInfo(int Width, int Height, int Dpi);

/// <summary>
/// Loads, previews and applies non-destructive edits to acquired scan pages.
/// </summary>
public static class ScanPageEditor {

    /// <summary>
    /// Reads the basic page dimensions and resolution without applying edits.
    /// </summary>
    public static ScanPageInfo ReadInfo(string path, int defaultDpi = 300, CancellationToken cancellationToken = default) {
        using SKBitmap bitmap = LoadBitmap(path, defaultDpi, cancellationToken, out int dpi);
        return new ScanPageInfo(bitmap.Width, bitmap.Height, dpi);
    }

    /// <summary>
    /// Renders a scaled preview with the supplied edits applied.
    /// </summary>
    public static SKBitmap RenderPreview(
        string path,
        ScanPageEditState state,
        int maxDimension = 1200,
        int defaultDpi = 300,
        CancellationToken cancellationToken = default) {

        if (state == null) {
            throw new ArgumentNullException(nameof(state));
        }
        using SKBitmap source = LoadBitmap(path, defaultDpi, cancellationToken, out _);
        using SKBitmap edited = Apply(source, state, cancellationToken);
        int max = Math.Max(1, maxDimension);
        if (edited.Width <= max && edited.Height <= max) {
            return edited.Copy();
        }
        double scale = Math.Min((double)max / edited.Width, (double)max / edited.Height);
        int width = Math.Max(1, (int)Math.Round(edited.Width * scale));
        int height = Math.Max(1, (int)Math.Round(edited.Height * scale));
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        using (var canvas = new SKCanvas(target)) {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(edited, new SKRect(0, 0, width, height), paint);
        }
        return target;
    }

    /// <summary>
    /// Applies edits and writes the result as a TIFF file with preserved DPI.
    /// </summary>
    public static void Materialize(
        string sourcePath,
        ScanPageEditState state,
        string outputPath,
        int defaultDpi = 300,
        CancellationToken cancellationToken = default) {

        if (sourcePath == null) {
            throw new ArgumentNullException(nameof(sourcePath));
        }
        if (state == null) {
            throw new ArgumentNullException(nameof(state));
        }
        if (outputPath == null) {
            throw new ArgumentNullException(nameof(outputPath));
        }
        cancellationToken.ThrowIfCancellationRequested();
        bool isTiff = IsTiffPath(sourcePath);
        int tiffPageCount = isTiff ? CountTiffPages(sourcePath) : 1;
        string? directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporaryPath = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) {
                if (isTiff && tiffPageCount > 1) {
                    EncodeMultiPageTiff(
                        sourcePath,
                        tiffPageCount,
                        state,
                        defaultDpi,
                        stream,
                        cancellationToken);
                } else {
                    using SKBitmap source = LoadBitmap(sourcePath, defaultDpi, cancellationToken, out int dpi);
                    using SKBitmap edited = Apply(source, state, cancellationToken);
                    DjVuBitmap bitmap = ToDjVuBitmap(edited, dpi);
                    TiffPageEncoder.EncodePage(
                        bitmap,
                        stream,
                        new DjVuToTiffOptions {
                            Compression = TiffCompression.ADOBE_DEFLATE,
                        },
                        cancellationToken);
                }
                stream.Flush();
            }
            if (File.Exists(outputPath)) {
                File.Replace(temporaryPath, outputPath, null);
            } else {
                File.Move(temporaryPath, outputPath);
            }
        } catch {
            TryDelete(temporaryPath);
            throw;
        }
    }

    private static bool IsTiffPath(string path) {
        string extension = Path.GetExtension(path);
        return extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountTiffPages(string path) {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using TiffReader reader = TiffReader.Create(stream);
        reader.ReadHeader();
        int count = 0;
        while (reader.ReadImageFileDirectory() > 0) {
            count++;
            while (reader.ReadTag() != null) {
                while (reader.ReadValue() != null) {
                }
            }
        }
        return Math.Max(1, count);
    }

    private static void EncodeMultiPageTiff(
        string sourcePath,
        int pageCount,
        ScanPageEditState state,
        int defaultDpi,
        Stream output,
        CancellationToken cancellationToken) {

        var options = new DjVuToTiffOptions {
            Compression = TiffCompression.ADOBE_DEFLATE,
        };
        TiffCompression compression = options.Compression;
        using var writer = TiffWriter.Create(output, new TiffWriterOptions {
            LeaveOpen = true,
            Codecs = options.Codecs,
        });
        TiffHandle owner = writer.WriteHeader();
        for (int pageIndex = 0; pageIndex < pageCount; pageIndex++) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuBitmap decoded = TiffPageDecoder.DecodeFile(
                sourcePath,
                pageIndex,
                cancellationToken: cancellationToken);
            int dpi = decoded.Dpi > 0 ? decoded.Dpi : defaultDpi;
            using SKBitmap raster = SkiaPageImageEncoder.ToSkiaBitmap(decoded);
            using SKBitmap edited = Apply(raster, state, cancellationToken);
            byte[] rgb = ToRgb24(edited, cancellationToken);
            int width = edited.Width;
            int height = edited.Height;
            bool predictor = options.Predictor
                && (compression == TiffCompression.LZW
                    || compression == TiffCompression.ADOBE_DEFLATE
                    || compression == TiffCompression.DEFLATE);
            var contextTags = new Dictionary<TiffTags, object> {
                [TiffTags.ImageWidth] = width,
                [TiffTags.ImageLength] = height,
                [TiffTags.BitsPerSample] = new[] { 8, 8, 8 },
                [TiffTags.SamplesPerPixel] = 3,
                [TiffTags.PlanarConfiguration] = 1,
                [TiffTags.RowsPerStrip] = height,
                [TiffTags.PhotometricInterpretation] = TiffPhotoMetric.RGB,
                [TiffTags.Compression] = compression,
            };
            if (predictor) {
                contextTags[TiffTags.Predictor] = TiffPredictor.HORIZONTAL;
            }
            var context = new TiffCodecContext(
                TiffByteOrder.LittleEndian,
                contextTags,
                0,
                new TiffCodecBlockInfo(height, 0));
            long start = writer.BaseStream.Position;
            TiffHandle strip = writer.WriteData(rgb, compression, context);
            long end = writer.BaseStream.Position;
            var tags = new List<ITag> {
                Tag<uint>.Create(TiffTags.ImageWidth, (uint)width),
                Tag<uint>.Create(TiffTags.ImageLength, (uint)height),
                Tag<ushort>.Create(TiffTags.BitsPerSample, 8, 8, 8),
                Tag<TiffCompression>.Create(TiffTags.Compression, compression),
                Tag<TiffPhotoMetric>.Create(TiffTags.PhotometricInterpretation, TiffPhotoMetric.RGB),
                Tag<TiffHandle>.Create(TiffTags.StripOffsets, strip),
                Tag<ushort>.Create(TiffTags.SamplesPerPixel, 3),
                Tag<uint>.Create(TiffTags.RowsPerStrip, (uint)height),
                Tag<uint>.Create(TiffTags.StripByteCounts, (uint)(end - start)),
                Tag<ushort>.Create(TiffTags.PlanarConfiguration, 1),
                Tag<TiffRational>.Create(TiffTags.XResolution, new TiffRational(dpi, 1)),
                Tag<TiffRational>.Create(TiffTags.YResolution, new TiffRational(dpi, 1)),
                Tag<TiffResolutionUnit>.Create(TiffTags.ResolutionUnit, TiffResolutionUnit.INCH),
            };
            if (predictor) {
                tags.Add(Tag<TiffPredictor>.Create(TiffTags.Predictor, TiffPredictor.HORIZONTAL));
            }
            try {
                owner = writer.WriteImageFileDirectory(owner, tags);
            } finally {
                strip.Dispose();
            }
        }
        writer.Flush();
    }

    private static byte[] ToRgb24(SKBitmap bitmap, CancellationToken cancellationToken) {
        int width = bitmap.Width;
        int height = bitmap.Height;
        byte[] rgb = new byte[checked(width * height * 3)];
        IntPtr pixels = bitmap.GetPixels();
        if (pixels == IntPtr.Zero) {
            throw new InvalidOperationException("Не удалось получить пиксели изображения скана.");
        }
        int rowBytes = bitmap.RowBytes;
        byte[] row = new byte[rowBytes];
        for (int y = 0; y < height; y++) {
            cancellationToken.ThrowIfCancellationRequested();
            System.Runtime.InteropServices.Marshal.Copy(
                IntPtr.Add(pixels, y * rowBytes),
                row,
                0,
                rowBytes);
            int destinationRow = y * width * 3;
            for (int x = 0; x < width; x++) {
                int source = x * 4;
                int destination = destinationRow + x * 3;
                rgb[destination] = row[source + 2];
                rgb[destination + 1] = row[source + 1];
                rgb[destination + 2] = row[source];
            }
        }
        return rgb;
    }

    private static SKBitmap LoadBitmap(string path, int defaultDpi, CancellationToken cancellationToken, out int dpi) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (IsTiffPath(path)) {
            DjVuBitmap decoded = TiffPageDecoder.DecodeFile(path, 0, cancellationToken: cancellationToken);
            dpi = decoded.Dpi > 0 ? decoded.Dpi : defaultDpi;
            return SkiaPageImageEncoder.ToSkiaBitmap(decoded);
        }
        SKBitmap? bitmap = SKBitmap.Decode(path);
        if (bitmap == null) {
            throw new InvalidOperationException("Не удалось декодировать изображение скана: " + path);
        }
        if (bitmap.ColorType != SKColorType.Bgra8888) {
            SKBitmap converted = bitmap.Copy(SKColorType.Bgra8888);
            bitmap.Dispose();
            bitmap = converted;
        }
        dpi = defaultDpi;
        return bitmap;
    }

    private static SKBitmap Apply(SKBitmap source, ScanPageEditState state, CancellationToken cancellationToken) {
        state.Normalize();
        cancellationToken.ThrowIfCancellationRequested();
        int turns = state.RotationQuarterTurns;
        int width = turns % 2 == 0 ? source.Width : source.Height;
        int height = turns % 2 == 0 ? source.Height : source.Width;
        var target = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        try {
            using (var canvas = new SKCanvas(target)) {
                canvas.Clear(SKColors.White);
                switch (turns) {
                    case 1:
                        canvas.Translate(width, 0);
                        canvas.RotateDegrees(90);
                        break;
                    case 2:
                        canvas.Translate(width, height);
                        canvas.RotateDegrees(180);
                        break;
                    case 3:
                        canvas.Translate(0, height);
                        canvas.RotateDegrees(270);
                        break;
                }
                canvas.DrawBitmap(source, 0, 0);
            }
            if (state.Brightness != 0 || state.Contrast != 0) {
                ApplyBrightnessContrast(target, state.Brightness, state.Contrast, cancellationToken);
            }
            return target;
        } catch {
            target.Dispose();
            throw;
        }
    }

    private static void ApplyBrightnessContrast(
        SKBitmap bitmap,
        double brightness,
        double contrast,
        CancellationToken cancellationToken) {

        double factor = (100.0 + contrast) / 100.0;
        double offset = brightness * 2.55;
        var lookup = new byte[256];
        for (int value = 0; value < 256; value++) {
            double adjusted = (value - 128) * factor + 128 + offset;
            lookup[value] = adjusted < 0 ? (byte)0 : adjusted > 255 ? (byte)255 : (byte)Math.Round(adjusted);
        }
        IntPtr pixels = bitmap.GetPixels();
        if (pixels == IntPtr.Zero) {
            throw new InvalidOperationException("Не удалось получить пиксели изображения скана.");
        }
        int rowBytes = bitmap.RowBytes;
        var row = new byte[rowBytes];
        for (int y = 0; y < bitmap.Height; y++) {
            cancellationToken.ThrowIfCancellationRequested();
            IntPtr rowPointer = IntPtr.Add(pixels, y * rowBytes);
            System.Runtime.InteropServices.Marshal.Copy(rowPointer, row, 0, rowBytes);
            for (int x = 0; x < bitmap.Width; x++) {
                int offsetInRow = x * 4;
                row[offsetInRow] = lookup[row[offsetInRow]];
                row[offsetInRow + 1] = lookup[row[offsetInRow + 1]];
                row[offsetInRow + 2] = lookup[row[offsetInRow + 2]];
                row[offsetInRow + 3] = 255;
            }
            System.Runtime.InteropServices.Marshal.Copy(row, 0, rowPointer, rowBytes);
        }
    }

    private static DjVuBitmap ToDjVuBitmap(SKBitmap bitmap, int dpi) {
        int width = bitmap.Width;
        int height = bitmap.Height;
        bool grayscale = true;
        bool bilevel = true;
        var pixels = new byte[checked(width * height * 4)];
        IntPtr pointer = bitmap.GetPixels();
        int rowBytes = bitmap.RowBytes;
        var row = new byte[rowBytes];
        for (int y = 0; y < height; y++) {
            System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(pointer, y * rowBytes), row, 0, rowBytes);
            Buffer.BlockCopy(row, 0, pixels, y * width * 4, width * 4);
        }
        for (int i = 0; i < pixels.Length; i += 4) {
            byte blue = pixels[i];
            byte green = pixels[i + 1];
            byte red = pixels[i + 2];
            if (red != green || green != blue) {
                grayscale = false;
                bilevel = false;
                break;
            }
            if (red != 0 && red != 255) {
                bilevel = false;
            }
        }
        if (bilevel) {
            int stride = (width + 7) / 8;
            var data = new byte[stride * height];
            for (int y = 0; y < height; y++) {
                int rowOffset = y * width * 4;
                for (int x = 0; x < width; x++) {
                    if (pixels[rowOffset + x * 4] < 128) {
                        data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            return new DjVuBitmap(width, height, stride, DjVuPixelFormat.BilevelMsb, data, dpi);
        }
        if (grayscale) {
            var data = new byte[width * height];
            for (int i = 0, j = 0; i < pixels.Length; i += 4, j++) {
                data[j] = pixels[i + 2];
            }
            return new DjVuBitmap(width, height, width, DjVuPixelFormat.Grey8, data, dpi);
        }
        int rgbStride = width * 3;
        var rgb = new byte[rgbStride * height];
        for (int y = 0; y < height; y++) {
            int rowOffset = y * width * 4;
            int destinationRow = y * rgbStride;
            for (int x = 0; x < width; x++) {
                int source = rowOffset + x * 4;
                int destination = destinationRow + x * 3;
                rgb[destination] = pixels[source + 2];
                rgb[destination + 1] = pixels[source + 1];
                rgb[destination + 2] = pixels[source];
            }
        }
        return new DjVuBitmap(width, height, rgbStride, DjVuPixelFormat.Rgb24, rgb, dpi);
    }

    private static void TryDelete(string path) {
        try {
            if (File.Exists(path)) {
                File.Delete(path);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
