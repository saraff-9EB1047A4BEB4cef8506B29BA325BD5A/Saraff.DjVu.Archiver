using System;
using System.IO;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.App.Services;

internal static class SkiaBitmapAdapter {

    public static byte[] EncodePng(SKBitmap bitmap) {
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100)
            ?? throw new InvalidOperationException("Не удалось закодировать предпросмотр скана.");
        return data.ToArray();
    }
}
