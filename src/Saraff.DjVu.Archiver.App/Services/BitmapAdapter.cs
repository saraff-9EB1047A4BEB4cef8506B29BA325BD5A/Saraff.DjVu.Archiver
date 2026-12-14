using System;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.App.Services;

internal static class BitmapAdapter {

    public static unsafe WriteableBitmap ToBitmap(DjVuBitmap source) {
        var target = new WriteableBitmap(
            new PixelSize(source.Width, source.Height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);

        using ILockedFramebuffer framebuffer = target.Lock();
        for (int y = 0; y < source.Height; y++) {
            var destination = new Span<byte>(
                (byte*)framebuffer.Address + y * framebuffer.RowBytes,
                source.Width * 4);
            int sourceRow = y * source.Stride;
            switch (source.PixelFormat) {
                case DjVuPixelFormat.BilevelMsb:
                case DjVuPixelFormat.BilevelLsb:
                    for (int x = 0; x < source.Width; x++) {
                        int bit = source.PixelFormat == DjVuPixelFormat.BilevelMsb
                            ? (source.Data[sourceRow + (x >> 3)] >> (7 - (x & 7))) & 1
                            : (source.Data[sourceRow + (x >> 3)] >> (x & 7)) & 1;
                        byte value = bit == 0 ? (byte)255 : (byte)0;
                        Set(destination, x, value, value, value);
                    }
                    break;
                case DjVuPixelFormat.Grey8:
                    for (int x = 0; x < source.Width; x++) {
                        byte value = source.Data[sourceRow + x];
                        Set(destination, x, value, value, value);
                    }
                    break;
                case DjVuPixelFormat.Rgb24:
                    for (int x = 0; x < source.Width; x++) {
                        int offset = sourceRow + x * 3;
                        Set(destination, x, source.Data[offset], source.Data[offset + 1], source.Data[offset + 2]);
                    }
                    break;
                case DjVuPixelFormat.Bgr24:
                    for (int x = 0; x < source.Width; x++) {
                        int offset = sourceRow + x * 3;
                        Set(destination, x, source.Data[offset + 2], source.Data[offset + 1], source.Data[offset]);
                    }
                    break;
                default:
                    throw new NotSupportedException("Unsupported DjVu pixel format: " + source.PixelFormat);
            }
        }
        return target;
    }

    private static void Set(Span<byte> row, int x, byte red, byte green, byte blue) {
        int offset = x * 4;
        row[offset] = blue;
        row[offset + 1] = green;
        row[offset + 2] = red;
        row[offset + 3] = 255;
    }
}
