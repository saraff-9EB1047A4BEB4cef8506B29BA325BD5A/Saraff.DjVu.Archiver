using System;
using System.IO;
using System.Runtime.InteropServices;
using Saraff.DjVu;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Extraction;

/// <summary>
/// Defines a raster image format for extracted pages.
/// </summary>
public enum RasterImageFormat {
    Png,
    Jpeg,
    Bmp,
    WebP,
}

/// <summary>
/// Encodes rendered DjVu pages with SkiaSharp.
/// </summary>
public static class SkiaPageImageEncoder {

    /// <summary>
    /// Encodes a rendered page into an image stream.
    /// </summary>
    public static void Encode(
        DjVuBitmap source,
        Stream output,
        RasterImageFormat format,
        int quality = 90) {

        if (source == null) {
            throw new ArgumentNullException(nameof(source));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }

        if (format == RasterImageFormat.Bmp) {
            WriteBmp(source, output);
            return;
        }

        SKEncodedImageFormat skiaFormat = format switch {
            RasterImageFormat.Png => SKEncodedImageFormat.Png,
            RasterImageFormat.Jpeg => SKEncodedImageFormat.Jpeg,
            RasterImageFormat.WebP => SKEncodedImageFormat.Webp,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        using SKBitmap bitmap = ToSkiaBitmap(source);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(
            skiaFormat,
            format == RasterImageFormat.Png ? 100 : quality)
            ?? throw new InvalidOperationException("SkiaSharp failed to encode the image as " + format + ".");
        data.SaveTo(output);
    }

    /// <summary>
    /// Creates a Skia bitmap from a rendered DjVu page.
    /// </summary>
    public static SKBitmap ToSkiaBitmap(DjVuBitmap source) {
        if (source == null) {
            throw new ArgumentNullException(nameof(source));
        }
        var info = new SKImageInfo(
            source.Width,
            source.Height,
            SKColorType.Bgra8888,
            SKAlphaType.Opaque);
        var bitmap = new SKBitmap(info);
        IntPtr destination = bitmap.GetPixels();
        if (destination == IntPtr.Zero) {
            bitmap.Dispose();
            throw new InvalidOperationException("Unable to allocate an image bitmap.");
        }
        int rowBytes = source.Width * 4;
        var row = new byte[rowBytes];
        for (int y = 0; y < source.Height; y++) {
            FillRow(source, y, row);
            Marshal.Copy(row, 0, IntPtr.Add(destination, y * bitmap.RowBytes), rowBytes);
        }
        return bitmap;
    }

    private static void WriteBmp(DjVuBitmap source, Stream output) {
        int rowSize = ((source.Width * 3 + 3) / 4) * 4;
        int pixelBytes = rowSize * source.Height;
        int fileSize = 54 + pixelBytes;
        using var writer = new BinaryWriter(output, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write((byte)'B');
        writer.Write((byte)'M');
        writer.Write(fileSize);
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(source.Width);
        writer.Write(source.Height);
        writer.Write((short)1);
        writer.Write((short)24);
        writer.Write(0);
        writer.Write(pixelBytes);
        writer.Write(2835);
        writer.Write(2835);
        writer.Write(0);
        writer.Write(0);

        var bgra = new byte[source.Width * 4];
        var bmpRow = new byte[rowSize];
        for (int y = source.Height - 1; y >= 0; y--) {
            FillRow(source, y, bgra);
            Array.Clear(bmpRow, 0, bmpRow.Length);
            for (int x = 0; x < source.Width; x++) {
                int sourceOffset = x * 4;
                int targetOffset = x * 3;
                bmpRow[targetOffset] = bgra[sourceOffset];
                bmpRow[targetOffset + 1] = bgra[sourceOffset + 1];
                bmpRow[targetOffset + 2] = bgra[sourceOffset + 2];
            }
            writer.Write(bmpRow);
        }
        writer.Flush();
    }

    private static void FillRow(DjVuBitmap source, int y, byte[] row) {
        int sourceRow = y * source.Stride;
        switch (source.PixelFormat) {
            case DjVuPixelFormat.BilevelMsb:
            case DjVuPixelFormat.BilevelLsb:
                for (int x = 0; x < source.Width; x++) {
                    int bit = source.PixelFormat == DjVuPixelFormat.BilevelMsb
                        ? (source.Data[sourceRow + (x >> 3)] >> (7 - (x & 7))) & 1
                        : (source.Data[sourceRow + (x >> 3)] >> (x & 7)) & 1;
                    byte value = bit == 0 ? (byte)255 : (byte)0;
                    Set(row, x, value, value, value);
                }
                break;
            case DjVuPixelFormat.Grey8:
                for (int x = 0; x < source.Width; x++) {
                    byte value = source.Data[sourceRow + x];
                    Set(row, x, value, value, value);
                }
                break;
            case DjVuPixelFormat.Rgb24:
                for (int x = 0; x < source.Width; x++) {
                    int offset = sourceRow + x * 3;
                    Set(row, x, source.Data[offset], source.Data[offset + 1], source.Data[offset + 2]);
                }
                break;
            case DjVuPixelFormat.Bgr24:
                for (int x = 0; x < source.Width; x++) {
                    int offset = sourceRow + x * 3;
                    Set(row, x, source.Data[offset + 2], source.Data[offset + 1], source.Data[offset]);
                }
                break;
            default:
                throw new NotSupportedException("Unsupported DjVu pixel format: " + source.PixelFormat);
        }
    }

    private static void Set(byte[] row, int x, byte red, byte green, byte blue) {
        int offset = x * 4;
        row[offset] = blue;
        row[offset + 1] = green;
        row[offset + 2] = red;
        row[offset + 3] = 255;
    }
}
