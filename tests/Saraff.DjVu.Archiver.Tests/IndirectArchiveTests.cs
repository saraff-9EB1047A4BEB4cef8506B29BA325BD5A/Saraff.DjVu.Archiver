using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class IndirectArchiveTests {

    [SkippableFact]
    public void Editor_EditsIndirectArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        var options = CreateOptions();
        string archive = CreateIndirectArchive(temp, 2);
        ArchiveInfo initial = ArchiveInspector.Read(archive);
        Assert.True(initial.IsIndirect);
        Assert.Equal(2, initial.PageCount);
        ArchivePage[] initialPages = initial.Tree.EnumeratePages().ToArray();
        Assert.Equal(new[] { "page-0001", "page-0002" }, initialPages.Select(page => page.Name));
        IReadOnlyList<string> pageIds = DocumentAccess.GetIndirectPageIds(archive);
        Assert.Equal(2, pageIds.Count);
        Assert.All(pageIds, id => Assert.False(string.IsNullOrWhiteSpace(id)));

        ArchiveEditor.Rename(archive, initialPages[0].Path, "cover", options);
        ArchiveInfo renamed = ArchiveInspector.Read(archive);
        Assert.False(renamed.IsIndirect);
        Assert.True(renamed.HasManifest);
        Assert.NotNull(renamed.Tree.FindPage("cover"));
        Assert.Equal("page-0002", renamed.Tree.EnumeratePages().Last().Name);

        ArchiveEditor.CreateFolder(archive, "folder", options);
        ArchiveEditor.Move(archive, "cover", "folder", options);
        ArchiveInfo moved = ArchiveInspector.Read(archive);
        Assert.False(moved.IsIndirect);
        Assert.NotNull(moved.Tree.FindPage("folder/cover"));

        string image = Path.Combine(temp.Root, "added.png");
        WritePng(image, "ADDED");
        ArchiveEditor.AddPages(archive, new[] { image }, "folder", options: options);
        ArchiveInfo added = ArchiveInspector.Read(archive);
        Assert.False(added.IsIndirect);
        Assert.Equal(3, added.PageCount);
        Assert.NotNull(added.Tree.FindPage("folder/added.png"));

        ArchiveEditor.Remove(archive, "folder/cover", options: options);
        ArchiveInfo removed = ArchiveInspector.Read(archive);
        Assert.False(removed.IsIndirect);
        Assert.Equal(2, removed.PageCount);
        Assert.Null(removed.Tree.FindPage("folder/cover"));
        Assert.Equal(2, RenderAllPages(archive).Length);
    }

    [SkippableFact]
    public void TextLayerWriter_WritesTextToIndirectArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        int width = 64;
        int height = 48;
        var text = new DjVuPageText(
            0,
            0,
            width,
            height,
            new[] {
                new DjVuTextLine(
                    10,
                    10,
                    width - 20,
                    height - 20,
                    new[] { new DjVuTextWord("HELLO", 10, 10, width - 20, height - 20) }),
            });

        ArchiveTextLayerWriteResult result = ArchiveTextLayerWriter.Apply(
            archive,
            new Dictionary<int, DjVuPageText> { [0] = text });

        Assert.Equal(1, result.PageCount);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.False(info.IsIndirect);
        Assert.True(info.HasManifest);
        Assert.Equal(2, info.PageCount);
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            Assert.Contains(
                "HELLO",
                document.GetPageTextInfo(0)?.Text ?? "",
                StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(
                "HELLO",
                document.GetPageTextInfo(1)?.Text ?? "",
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(64, document.RenderPage(1, new DjVuRenderOptions()).Width);
        }
    }

    [SkippableFact]
    public void Ocr_AddsTextLayerToIndirectArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        string? tessdata;
        try {
            tessdata = TesseractOcrEngine.ResolveTessdata();
        } catch (DirectoryNotFoundException) {
            Skip.If(true, "tessdata is not available.");
            return;
        }

        using var temp = new TempDirectory();
        string png = Path.Combine(temp.Root, "page.png");
        WritePng(png, "HELLO 123");
        string directory = Path.Combine(temp.Root, "archive");
        Directory.CreateDirectory(directory);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] page = ImagePageEncoder.EncodeFile(
            png,
            encoder,
            new DjVuEncodeOptions { Lossless = true });
        var indirect = encoder.EncodeIndirectDocument(
            directory,
            "archive.djvu",
            new[] { page },
            new DjVuEncodeOptions());

        int count = ArchiveOcrService.Recognize(indirect.DocumentPath, new OcrOptions {
            Language = "eng",
            TessdataPath = tessdata,
            ReplaceExisting = true,
        });

        Assert.Equal(1, count);
        ArchiveInfo info = ArchiveInspector.Read(indirect.DocumentPath);
        Assert.False(info.IsIndirect);
        using DjVuDocument document = DjVuDocument.Open(indirect.DocumentPath);
        string? text = document.GetPageText(0);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Contains("HELLO", text!, StringComparison.OrdinalIgnoreCase);
    }

    private static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
    }

    private static string CreateIndirectArchive(TempDirectory temp, int pageCount) {
        string directory = Path.Combine(temp.Root, "archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[][] pages = new byte[pageCount][];
        for (int i = 0; i < pageCount; i++) {
            const int width = 64;
            const int height = 48;
            int stride = DjVuBitmap.GetStride(width, DjVuPixelFormat.BilevelMsb);
            var data = new byte[stride * height];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    if ((x / 3 + y / 2 + i) % 3 == 0) {
                        data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            pages[i] = encoder.EncodePage(
                new DjVuBitmap(width, height, stride, DjVuPixelFormat.BilevelMsb, data, 300),
                new DjVuEncodeOptions { Lossless = true });
        }
        DjVuIndirectDocumentResult result = encoder.EncodeIndirectDocument(
            directory,
            "archive.djvu",
            pages,
            new DjVuEncodeOptions());
        return result.DocumentPath;
    }

    private static byte[][] RenderAllPages(string archive) {
        using DjVuDocument document = DjVuDocument.Open(archive);
        var result = new byte[document.PageCount][];
        for (int i = 0; i < result.Length; i++) {
            DjVuBitmap bitmap = document.RenderPage(i, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
            });
            result[i] = bitmap.Data.ToArray();
        }
        return result;
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(600, 200);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 64,
            Typeface = SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 30, 120, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }
}
