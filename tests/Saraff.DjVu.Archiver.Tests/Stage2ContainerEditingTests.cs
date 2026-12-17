using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class Stage2ContainerEditingTests {

    [SkippableFact]
    public void Editor_DirectRewrite_UpdatesDirmOffsetsAndKeepsCleanPage() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        Assert.True(DjVuShim.IsAvailable);
        Assert.True(DjVuShim.TryEncodeDirm(new[] { 286, 284, 282 }, out byte[] dirm, out string? error));
        Assert.True(dirm.Length > 15);
        Assert.Null(error);
        Assert.True(DjVuShim.TryEncodeOutline(
            new[] { new DjVuBookmark("Chapter", "#1") },
            out byte[] navm,
            out string? outlineError));
        Assert.NotEmpty(navm);
        Assert.Null(outlineError);

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 3);
        Assert.True(DjVuBundledLayout.TryRead(archive, 3, out DjVuBundledLayout? before));
        Assert.NotNull(before);
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] beforePages));

        ArchiveEditor.Rename(archive, "input/page-3.png", "renamed.png", CreateOptions());

        Assert.True(DjVuBundledLayout.TryRead(archive, 3, out DjVuBundledLayout? after));
        Assert.NotNull(after);
        Assert.Equal(3, after!.PageCount);
        AssertDirmOffsetsMatchLayout(archive, after!);
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] afterPages));
        Assert.Equal(beforePages.Length, afterPages.Length);
        Assert.Equal(beforePages[1], afterPages[1]);
        Assert.NotEqual(beforePages[0], afterPages[0]);
        Assert.NotEqual(beforePages[2], afterPages[2]);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.NotNull(info.Tree.FindPage("input/renamed.png"));
        IReadOnlyList<DjVuBookmark> bookmarks = ReadBookmarks(archive);
        Assert.Contains(bookmarks, bookmark => bookmark.Title == "input");
        Assert.Contains(
            bookmarks.SelectMany(bookmark => bookmark.Children),
            bookmark => bookmark.Title == "renamed.png");
    }

    [SkippableFact]
    public void Editor_DirectAddMoveRemove_KeepsDirmConsistent() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 3);
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        ArchiveCreationOptions options = CreateOptions();

        ArchiveEditor.AddPages(archive, new[] { added }, "input", options: options);
        ArchiveEditor.MoveRelative(
            archive,
            "input/added.png",
            "input",
            beforePath: "input/page-1.png",
            afterPath: null,
            options);
        ArchiveEditor.Remove(archive, "input/page-2.png", options: options);

        Assert.True(DjVuBundledLayout.TryRead(archive, 3, out DjVuBundledLayout? layout));
        Assert.NotNull(layout);
        AssertDirmOffsetsMatchLayout(archive, layout!);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "added.png", "page-1.png", "page-3.png" },
            info.Tree.EnumeratePages().Select(page => page.Name));
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Equal(3, document.PageCount);
        for (int i = 0; i < document.PageCount; i++) {
            DjVuBitmap bitmap = document.RenderPage(i, new DjVuRenderOptions());
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
        }
    }

    [SkippableFact]
    public void TextLayerWriter_Direct_PreservesRawNavm() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 2);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var bookmarks = new[] {
            new DjVuBookmark("Chapter 1", "#1", new[] {
                new DjVuBookmark("Раздел", "#2"),
            }),
            new DjVuBookmark("Chapter 2", "#2"),
        };
        File.WriteAllBytes(
            archive,
            encoder.SetBookmarks(File.ReadAllBytes(archive), bookmarks));
        byte[]? beforeNavm = ReadNavmData(archive);
        Assert.NotNull(beforeNavm);

        var texts = new Dictionary<int, DjVuPageText> {
            [0] = CreateText("FIRST"),
            [1] = CreateText("SECOND"),
        };
        ArchiveTextLayerWriter.Apply(archive, texts);

        byte[]? afterNavm = ReadNavmData(archive);
        Assert.Equal(beforeNavm, afterNavm);
        Assert.True(DjVuBundledLayout.TryRead(archive, 2, out DjVuBundledLayout? layout));
        Assert.NotNull(layout);
        AssertDirmOffsetsMatchLayout(archive, layout!);
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains("FIRST", document.GetPageTextInfo(0)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SECOND", document.GetPageTextInfo(1)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
        IReadOnlyList<DjVuBookmark> restored = document.GetBookmarks();
        Assert.Contains(restored, bookmark => bookmark.Title == "Chapter 1");
        Assert.Contains(
            restored.SelectMany(bookmark => bookmark.Children),
            bookmark => bookmark.Title == "Раздел");
    }

    [SkippableFact]
    public void TextLayerWriter_Direct_PreservesDirmIdsAndIdBookmarks() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string source = CreateArchive(temp, 2);
        Assert.True(DjVuPageContainer.TryReadPages(source, out byte[][] pages));
        int[] sizes = pages.Select(page => page.Length - 4).ToArray();
        Assert.True(DjVuShim.TryEncodeDirm(
            sizes,
            bundled: true,
            prefix: "cover",
            out byte[] customDirm,
            out string? dirmError));
        Assert.Null(dirmError);
        Assert.True(DjVuShim.TryDecodeDirm(customDirm, out IReadOnlyList<DjVuDirmEntry> initialEntries, out _));
        string[] aliases = initialEntries.Select(entry => entry.Name).ToArray();
        Assert.DoesNotContain(aliases, name => name.StartsWith("page", System.StringComparison.Ordinal));
        string archive = Path.Combine(temp.Root, "custom.djvu");
        WriteBundledArchive(archive, customDirm, pages);
        Assert.True(DjVuBundledLayout.TryRead(archive, 2, out DjVuBundledLayout? assembled));
        Assert.Equal(2, ArchiveInspector.Read(archive).PageCount);

        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        File.WriteAllBytes(
            archive,
            encoder.SetBookmarks(
                File.ReadAllBytes(archive),
                new[] {
                    new DjVuBookmark("Cover", "#" + aliases[0]),
                    new DjVuBookmark("Second", "#" + aliases[1]),
                }));

        Assert.True(DjVuBundledLayout.TryRead(archive, 2, out DjVuBundledLayout? before));
        Assert.True(DjVuShim.TryDecodeDirm(before!.DirmData, out IReadOnlyList<DjVuDirmEntry> beforeEntries, out _));
        Assert.Equal(aliases, beforeEntries.Select(entry => entry.Name));

        var texts = new Dictionary<int, DjVuPageText> {
            [0] = CreateText("FIRST"),
            [1] = CreateText("SECOND"),
        };
        ArchiveTextLayerWriter.Apply(archive, texts);

        Assert.True(DjVuBundledLayout.TryRead(archive, 2, out DjVuBundledLayout? after));
        Assert.NotNull(after);
        Assert.True(DjVuShim.TryDecodeDirm(after!.DirmData, out IReadOnlyList<DjVuDirmEntry> afterEntries, out _));
        Assert.Equal(aliases, afterEntries.Select(entry => entry.Name));
        AssertDirmOffsetsMatchLayout(archive, after);
        IReadOnlyList<DjVuBookmark> bookmarks = ReadBookmarks(archive);
        Assert.Contains(bookmarks, bookmark => bookmark.Target == "#" + aliases[0]);
        Assert.Contains(bookmarks, bookmark => bookmark.Target == "#" + aliases[1]);
    }

    [SkippableFact]
    public void TextLayerWriter_Direct_UsesConsistentSnapshotWhenSourceIsReplaced() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        using var replacementTemp = new TempDirectory();
        string archive = CreateArchive(temp, 2);
        string replacement = CreateArchive(replacementTemp, 2);
        byte[] originalBytes = File.ReadAllBytes(archive);
        byte[] replacementBytes = File.ReadAllBytes(replacement);
        Assert.NotEqual(originalBytes, replacementBytes);
        byte[][] before = RenderAllPages(archive);

        var progress = new ReplacingProgress(archive, replacementBytes);
        var texts = new Dictionary<int, DjVuPageText> {
            [0] = CreateText("FIRST"),
            [1] = CreateText("SECOND"),
        };
        ArchiveTextLayerWriter.Apply(archive, texts, progress: progress);

        byte[][] after = RenderAllPages(archive);
        Assert.Equal(before.Length, after.Length);
        for (int i = 0; i < before.Length; i++) {
            Assert.Equal(before[i], after[i]);
        }
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains("FIRST", document.GetPageTextInfo(0)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SECOND", document.GetPageTextInfo(1)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public void Editor_DirectRewrite_PreservesCustomDirmIds() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string source = CreateArchive(temp, 2);
        Assert.True(DjVuPageContainer.TryReadPages(source, out byte[][] pages));
        int[] sizes = pages.Select(page => page.Length - 4).ToArray();
        Assert.True(DjVuShim.TryEncodeDirm(
            sizes,
            bundled: true,
            prefix: "cover",
            out byte[] customDirm,
            out string? dirmError));
        Assert.Null(dirmError);
        Assert.True(DjVuShim.TryDecodeDirm(customDirm, out IReadOnlyList<DjVuDirmEntry> entries, out _));
        string[] aliases = entries.Select(entry => entry.Name).ToArray();
        string archive = Path.Combine(temp.Root, "custom.djvu");
        WriteBundledArchive(archive, customDirm, pages);

        ArchiveEditor.Rename(archive, "input/page-2.png", "renamed.png", CreateOptions());

        Assert.True(DjVuBundledLayout.TryRead(archive, 2, out DjVuBundledLayout? after));
        Assert.NotNull(after);
        Assert.True(DjVuShim.TryDecodeDirm(after!.DirmData, out IReadOnlyList<DjVuDirmEntry> afterEntries, out _));
        Assert.Equal(aliases, afterEntries.Select(entry => entry.Name));
        AssertDirmOffsetsMatchLayout(archive, after);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.NotNull(info.Tree.FindPage("input/renamed.png"));
    }

    private static void WriteBundledArchive(string path, byte[] dirm, byte[][] pages) {
        byte[] patchedDirm = (byte[])dirm.Clone();
        long offset = 16 + 8 + patchedDirm.Length + (patchedDirm.Length & 1);
        for (int i = 0; i < pages.Length; i++) {
            BinaryPrimitives.WriteUInt32BigEndian(patchedDirm.AsSpan(3 + 4 * i, 4), (uint)offset);
            offset += pages[i].Length - 4;
        }
        using var stream = new MemoryStream();
        stream.Write(new byte[] { 0x41, 0x54, 0x26, 0x54 });
        stream.Write(new byte[] { (byte)'F', (byte)'O', (byte)'R', (byte)'M' });
        stream.Write(new byte[4]);
        stream.Write(new byte[] { (byte)'D', (byte)'J', (byte)'V', (byte)'M' });
        WriteChunk(stream, "DIRM", patchedDirm);
        foreach (byte[] page in pages) {
            stream.Write(page, 4, page.Length - 4);
        }
        byte[] bytes = stream.ToArray();
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), (uint)(bytes.Length - 12));
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteChunk(Stream stream, string id, byte[] data) {
        foreach (char ch in id) {
            stream.WriteByte((byte)ch);
        }
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(length, (uint)data.Length);
        stream.Write(length);
        stream.Write(data, 0, data.Length);
        if ((data.Length & 1) != 0) {
            stream.WriteByte(0);
        }
    }

    [SkippableFact]
    public void TextLayerWriter_Fallback_PreservesThumbnailChunk() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 2);
        AddTopLevelForm(archive, "THUM");
        Assert.True(HasTopLevelForm(archive, "THUM"));
        Assert.False(DjVuPageContainer.TryReadPages(archive, out _));

        var texts = new Dictionary<int, DjVuPageText> {
            [0] = CreateText("FIRST"),
            [1] = CreateText("SECOND"),
        };
        ArchiveTextLayerWriter.Apply(archive, texts);

        Assert.True(HasTopLevelForm(archive, "THUM"));
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains("FIRST", document.GetPageTextInfo(0)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SECOND", document.GetPageTextInfo(1)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
    }

    private static void AddTopLevelForm(string archive, string formType) {
        byte[] bytes = File.ReadAllBytes(archive);
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(8, 4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), declared + 12);
        byte[] chunk = {
            (byte)'F', (byte)'O', (byte)'R', (byte)'M',
            0, 0, 0, 4,
            (byte)formType[0], (byte)formType[1], (byte)formType[2], (byte)formType[3],
        };
        File.WriteAllBytes(archive, bytes.Concat(chunk).ToArray());
    }

    private static bool HasTopLevelForm(string archive, string formType) {
        using var stream = new MemoryStream(File.ReadAllBytes(archive), writable: false);
        using var reader = DjVuReader.Create(stream, new DjVuReaderOptions());
        reader.ReadHeader();
        while (true) {
            DjVuChunk? chunk = reader.ReadChunk();
            if (chunk == null) {
                return false;
            }
            if (chunk.IsForm) {
                if (string.Equals(chunk.FormType, formType, StringComparison.Ordinal)) {
                    return true;
                }
                reader.SkipForm();
                continue;
            }
            reader.ReadChunkData();
        }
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

    private sealed class ReplacingProgress : IProgress<ArchiveProgress> {

        private readonly string archivePath;
        private readonly byte[] replacement;
        private bool replaced;

        public ReplacingProgress(string archivePath, byte[] replacement) {
            this.archivePath = archivePath;
            this.replacement = replacement;
        }

        public void Report(ArchiveProgress value) {
            if (this.replaced || !string.Equals(value.Stage, "text", System.StringComparison.Ordinal)) {
                return;
            }
            this.replaced = true;
            File.WriteAllBytes(this.archivePath, this.replacement);
        }
    }

    private static DjVuPageText CreateText(string word) {
        return new DjVuPageText(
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
                    new[] { new DjVuTextWord(word, 4, 4, 56, 40) }),
            });
    }

    private static void AssertDirmOffsetsMatchLayout(string archive, DjVuBundledLayout layout) {
        using var stream = new MemoryStream(File.ReadAllBytes(archive), writable: false);
        using DjVuDocument document = DjVuDocument.Open(stream);
        DjVuChunkNode dirm = document.Chunks.First(
            chunk => !chunk.IsForm && chunk.Id == DjVuChunkIds.Dirm);
        long dataOffset = dirm.DataOffset;
        byte[] bytes = stream.ToArray();
        Assert.NotEqual(0, bytes[dataOffset] & 0x80);
        int count = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan((int)dataOffset + 1, 2));
        Assert.Equal(layout.PageCount, count);
        for (int i = 0; i < count; i++) {
            long offset = BinaryPrimitives.ReadUInt32BigEndian(
                bytes.AsSpan((int)dataOffset + 3 + 4 * i, 4));
            Assert.Equal(layout.GetPageRange(i).Offset, offset);
        }
    }

    private static byte[]? ReadNavmData(string archive) {
        using var stream = new MemoryStream(File.ReadAllBytes(archive), writable: false);
        using DjVuDocument document = DjVuDocument.Open(stream);
        DjVuChunkNode? navm = document.Descendants().FirstOrDefault(
            chunk => !chunk.IsForm && chunk.Id == DjVuChunkIds.Navm);
        return navm == null ? null : document.ReadChunkData(navm);
    }

    private static IReadOnlyList<DjVuBookmark> ReadBookmarks(string archive) {
        using DjVuDocument document = DjVuDocument.Open(archive);
        return document.GetBookmarks();
    }

    private static string CreateArchive(TempDirectory temp, int pageCount) {
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        for (int i = 0; i < pageCount; i++) {
            WritePng(Path.Combine(input, "page-" + (i + 1) + ".png"), "PAGE " + (i + 1));
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());
        return archive;
    }

    private static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(64, 48);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 16,
            Typeface = SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 4, 28, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }
}
