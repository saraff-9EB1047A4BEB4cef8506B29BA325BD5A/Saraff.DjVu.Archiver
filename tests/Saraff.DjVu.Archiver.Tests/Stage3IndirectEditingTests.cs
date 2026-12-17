using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class Stage3IndirectEditingTests {

    [SkippableFact]
    public void Editor_EditsKeepIndirectStructureAndPageFiles() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 3);
        ArchiveCreationOptions options = CreateOptions();
        Assert.True(DjVuIndirectLayout.TryRead(archive, 3, out DjVuIndirectLayout? layout));
        string[] initialNames = layout!.Entries.Select(entry => Path.GetFileName(entry.FilePath)).ToArray();

        ArchiveEditor.Rename(archive, "page-0001", "cover", options);
        ArchiveEditor.CreateFolder(archive, "folder", options);
        ArchiveEditor.Move(archive, "cover", "folder", options);
        ArchiveInfo moved = ArchiveInspector.Read(archive);
        Assert.True(moved.IsIndirect);
        Assert.Equal(new[] { "folder/cover", "page-0002", "page-0003" },
            moved.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(DjVuIndirectLayout.TryRead(archive, 3, out layout));
        Assert.Equal(3, layout!.Entries.Count);
        Assert.Equal(3, CountPageFiles(archive));
        Assert.All(layout.Entries, entry => Assert.True(File.Exists(entry.FilePath)));

        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        ArchiveEditor.AddPages(archive, new[] { added }, "folder", options: options);
        ArchiveInfo afterAdd = ArchiveInspector.Read(archive);
        Assert.True(afterAdd.IsIndirect);
        Assert.Equal(4, afterAdd.PageCount);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 4, out layout));
        Assert.Equal(4, layout!.Entries.Count);
        Assert.Equal(4, CountPageFiles(archive));
        Assert.All(layout.Entries, entry => Assert.True(File.Exists(entry.FilePath)));

        ArchiveEditor.Remove(archive, "folder/cover", options: options);
        ArchiveInfo afterRemove = ArchiveInspector.Read(archive);
        Assert.True(afterRemove.IsIndirect);
        Assert.Equal(3, afterRemove.PageCount);
        Assert.Equal(
            new[] { "folder/added.png", "page-0002", "page-0003" },
            afterRemove.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(DjVuIndirectLayout.TryRead(archive, 3, out layout));
        Assert.Equal(3, layout!.Entries.Count);
        Assert.Equal(3, CountPageFiles(archive));
        Assert.All(layout.Entries, entry => Assert.True(File.Exists(entry.FilePath)));
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Equal(3, document.PageCount);
        for (int i = 0; i < document.PageCount; i++) {
            Assert.True(document.RenderPage(i, new DjVuRenderOptions()).Width > 0);
        }
        for (int i = 0; i < 5; i++) {
            ArchiveInfo reread = ArchiveInspector.Read(archive);
            Assert.True(reread.IsIndirect);
            Assert.Equal(3, reread.PageCount);
        }
    }

    [SkippableFact]
    public void Editor_ReorderPreservesPageContentOrder() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        byte[][] before = RenderAllPages(archive);
        Assert.NotEqual(before[0], before[1]);

        ArchiveEditor.MoveRelative(
            archive,
            "page-0002",
            "",
            beforePath: "page-0001",
            afterPath: null,
            CreateOptions());

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.True(info.IsIndirect);
        Assert.Equal(new[] { "page-0002", "page-0001" },
            info.Tree.EnumeratePages().Select(page => page.Name));
        byte[][] after = RenderAllPages(archive);
        Assert.Equal(before[1], after[0]);
        Assert.Equal(before[0], after[1]);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? layout));
        Assert.Equal(2, layout!.Entries.Count);
    }

    [SkippableFact]
    public void Editor_EditingIndirectIndex_DoesNotMutateSharedCopy() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 3);
        string copy = Path.Combine(Path.GetDirectoryName(archive)!, "copy.djvu");
        File.Copy(archive, copy);
        byte[][] copyBefore = RenderAllPages(copy);

        ArchiveEditor.Remove(archive, "page-0001", options: CreateOptions());

        ArchiveInfo edited = ArchiveInspector.Read(archive);
        Assert.True(edited.IsIndirect);
        Assert.Equal(2, edited.PageCount);
        byte[][] editedPages = RenderAllPages(archive);
        Assert.Equal(2, editedPages.Length);

        ArchiveInfo copyInfo = ArchiveInspector.Read(copy);
        Assert.True(copyInfo.IsIndirect);
        Assert.Equal(3, copyInfo.PageCount);
        byte[][] copyAfter = RenderAllPages(copy);
        Assert.Equal(copyBefore.Length, copyAfter.Length);
        for (int i = 0; i < copyBefore.Length; i++) {
            Assert.Equal(copyBefore[i], copyAfter[i]);
        }
    }

    [SkippableFact]
    public void TextLayerWriter_KeepsIndirectAndUntouchedPageFile() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        ArchiveEditor.Rename(archive, "page-0001", "cover", CreateOptions());
        ArchiveInfo before = ArchiveInspector.Read(archive);
        Assert.True(before.IsIndirect);
        Assert.True(before.HasManifest);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? layout));
        byte[] untouchedBefore = File.ReadAllBytes(layout!.Entries[1].FilePath);
        string previousPagePath = layout.Entries[1].FilePath;
        byte[]? navmBefore = ReadRawNavm(archive);

        var text = new DjVuPageText(
            0,
            0,
            64,
            48,
            new[] {
                new DjVuTextLine(
                    0,
                    0,
                    64,
                    48,
                    new[] { new DjVuTextWord("HELLO", 4, 4, 56, 40) }),
            });
        ArchiveTextLayerWriteResult result = ArchiveTextLayerWriter.Apply(
            archive,
            new Dictionary<int, DjVuPageText> { [0] = text });

        Assert.Equal(1, result.PageCount);
        ArchiveInfo after = ArchiveInspector.Read(archive);
        Assert.True(after.IsIndirect);
        Assert.True(after.HasManifest);
        Assert.Equal(new[] { "cover", "page-0002" },
            after.Tree.EnumeratePages().Select(page => page.Path));
        byte[]? navmAfter = ReadRawNavm(archive);
        Assert.Equal(navmBefore, navmAfter);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out layout));
        Assert.Equal(untouchedBefore, File.ReadAllBytes(layout!.Entries[1].FilePath));
        Assert.False(File.Exists(previousPagePath));
        Assert.Equal(
            new[] { "cover", "page-0002" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Path));
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains("HELLO", document.GetPageTextInfo(0)?.Text ?? "", StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("HELLO", document.GetPageTextInfo(1)?.Text ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static int CountPageFiles(string archive) {
        string mainName = Path.GetFileName(archive);
        return Directory.GetFiles(Path.GetDirectoryName(archive)!)
            .Select(Path.GetFileName)
            .Count(name => !string.Equals(name, mainName, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[]? ReadRawNavm(string archive) {
        using var stream = new MemoryStream(File.ReadAllBytes(archive), writable: false);
        using var reader = DjVuReader.Create(stream, new DjVuReaderOptions());
        DjVuHeader header = reader.ReadHeader();
        Assert.Equal(DjVuChunkIds.FormDjVm, header.FormType);
        while (true) {
            DjVuChunk? chunk = reader.ReadChunk();
            if (chunk == null) {
                return null;
            }
            if (chunk.IsForm) {
                reader.SkipForm();
                continue;
            }
            byte[] data = reader.ReadChunkData();
            if (chunk.Id == DjVuChunkIds.Navm) {
                return data;
            }
        }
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
        using DjVuDocument document = DocumentAccess.Open(archive);
        var result = new byte[document.PageCount][];
        for (int i = 0; i < result.Length; i++) {
            DjVuBitmap bitmap = document.RenderPage(i, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
            });
            result[i] = bitmap.Data.ToArray();
        }
        return result;
    }

    private static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SkiaSharp.SKBitmap(64, 48);
        using var canvas = new SkiaSharp.SKCanvas(bitmap);
        canvas.Clear(SkiaSharp.SKColors.White);
        using var paint = new SkiaSharp.SKPaint {
            Color = SkiaSharp.SKColors.Black,
            TextSize = 16,
            Typeface = SkiaSharp.SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 4, 28, paint);
        using SkiaSharp.SKImage image = SkiaSharp.SKImage.FromBitmap(bitmap);
        using SkiaSharp.SKData data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }
}
