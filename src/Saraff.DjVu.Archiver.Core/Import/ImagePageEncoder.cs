using System;
using System.IO;
using Saraff.DjVu;
using Saraff.DjVu.Cli;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Import;

/// <summary>
/// Encodes ordinary image files (PNG, JPEG, BMP, WebP, PNM) as DjVu pages.
/// </summary>
public static class ImagePageEncoder {

    /// <summary>
    /// Encodes one image file as a single DjVu page.
    /// </summary>
    public static byte[] EncodeFile(
        string path,
        DjVuEncoder encoder,
        DjVuEncodeOptions? options = null) {

        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (encoder == null) {
            throw new ArgumentNullException(nameof(encoder));
        }
        if (!File.Exists(path)) {
            throw new FileNotFoundException("Image file was not found.", path);
        }

        options ??= new DjVuEncodeOptions();
        options.CancellationToken.ThrowIfCancellationRequested();

        if (IsPnmExtension(Path.GetExtension(path))) {
            return EncodePnmFile(path, encoder, options);
        }

        using SKBitmap? image = SKBitmap.Decode(path);
        if (image == null || image.Width <= 0 || image.Height <= 0) {
            throw new ImageDecodeException(path);
        }

        SKColor[] pixels = image.Pixels;
        bool bilevel = true;
        bool grayscale = true;
        foreach (SKColor color in pixels) {
            (byte red, byte green, byte blue) = Composite(color);
            if (red != green || green != blue) {
                grayscale = false;
                bilevel = false;
                break;
            }
            if (red != 0 && red != 255) {
                bilevel = false;
            }
        }

        int dpi = options.Dpi > 0 ? options.Dpi : 300;
        if (bilevel) {
            int stride = (image.Width + 7) / 8;
            var data = new byte[stride * image.Height];
            for (int y = 0; y < image.Height; y++) {
                int row = y * stride;
                for (int x = 0; x < image.Width; x++) {
                    (byte red, _, _) = Composite(pixels[y * image.Width + x]);
                    if (red < 128) {
                        data[row + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            return encoder.EncodePage(
                new DjVuBitmap(
                    image.Width,
                    image.Height,
                    stride,
                    DjVuPixelFormat.BilevelMsb,
                    data,
                    dpi),
                options);
        }

        if (grayscale) {
            var data = new byte[image.Width * image.Height];
            for (int i = 0; i < pixels.Length; i++) {
                data[i] = Composite(pixels[i]).Red;
            }
            return encoder.EncodePhotoPage(
                new DjVuBitmap(
                    image.Width,
                    image.Height,
                    image.Width,
                    DjVuPixelFormat.Grey8,
                    data,
                    dpi),
                options);
        }

        int rgbStride = image.Width * 3;
        var rgb = new byte[rgbStride * image.Height];
        for (int y = 0; y < image.Height; y++) {
            int row = y * rgbStride;
            for (int x = 0; x < image.Width; x++) {
                (byte red, byte green, byte blue) = Composite(pixels[y * image.Width + x]);
                int offset = row + x * 3;
                rgb[offset] = red;
                rgb[offset + 1] = green;
                rgb[offset + 2] = blue;
            }
        }
        return encoder.EncodePhotoPage(
            new DjVuBitmap(
                image.Width,
                image.Height,
                rgbStride,
                DjVuPixelFormat.Rgb24,
                rgb,
                dpi),
            options);
    }

    private static bool IsPnmExtension(string extension) {
        return extension.Equals(".pbm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pgm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pnm", StringComparison.OrdinalIgnoreCase);
    }

    private static byte[] EncodePnmFile(string path, DjVuEncoder encoder, DjVuEncodeOptions options) {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        PnmImage image = PnmCodec.Read(stream);
        int dpi = options.Dpi > 0 ? options.Dpi : 300;
        DjVuBitmap bitmap = image.ToBitmap(dpi);
        return image.Format == PnmFormat.Pbm
            ? encoder.EncodePage(bitmap, options)
            : encoder.EncodePhotoPage(bitmap, options);
    }

    private static (byte Red, byte Green, byte Blue) Composite(SKColor color) {
        if (color.Alpha == 255) {
            return (color.Red, color.Green, color.Blue);
        }
        int alpha = color.Alpha;
        int inverse = 255 - alpha;
        byte red = (byte)((color.Red * alpha + 255 * inverse) / 255);
        byte green = (byte)((color.Green * alpha + 255 * inverse) / 255);
        byte blue = (byte)((color.Blue * alpha + 255 * inverse) / 255);
        return (red, green, blue);
    }
}

internal sealed class ImageDecodeException : NotSupportedException {
    public ImageDecodeException(string path)
        : base("The image could not be decoded; it may be damaged or in an unsupported format: " + path) {
    }
}
