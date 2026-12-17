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

public sealed class Stage1EditingTests {

    [SkippableFact]
    public void PageContainer_ReadsBundledAndSinglePagesVerbatim() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[][] pages = Enumerable.Range(0, 3)
            .Select(index => EncodeTestPage(encoder, index))
            .ToArray();
        byte[] document = encoder.EncodeDocument(pages, new DjVuEncodeOptions());

        Assert.True(DjVuPageContainer.TryReadPages(document, out byte[][] bundled));
        Assert.Equal(pages.Length, bundled.Length);
        for (int i = 0; i < pages.Length; i++) {
            Assert.Equal(pages[i], bundled[i]);
        }

        Assert.True(DjVuPageContainer.TryReadPages(pages[0], out byte[][] single));
        Assert.Single(single);
        Assert.Equal(pages[0], single[0]);
    }

    [SkippableFact]
    public void Editor_Rename_KeepsUntouchedPageChunksAndMetadata() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 3);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        string[] custom = { "page-1", "page-2", "page-3" };
        byte[] bytes = File.ReadAllBytes(archive);
        using (DjVuDocument source = DjVuDocument.Open(archive)) {
            for (int i = 0; i < custom.Length; i++) {
                var metadata = new Dictionary<string, string>(
                    source.GetPageMetadata(i),
                    System.StringComparer.Ordinal) {
                    ["custom"] = custom[i],
                };
                bytes = encoder.SetMetadata(bytes, i, metadata);
            }
        }
        File.WriteAllBytes(archive, bytes);

        ArchiveInfo before = ArchiveInspector.Read(archive);
        ArchivePage[] ordered = before.Tree.EnumeratePages().ToArray();
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] beforePages));

        ArchiveEditor.Rename(
            archive,
            ordered[0].Path,
            "renamed.png",
            CreateOptions());

        ArchiveInfo after = ArchiveInspector.Read(archive);
        Assert.NotNull(after.Tree.FindPage("input/renamed.png"));
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] afterPages));
        Assert.Equal(beforePages.Length, afterPages.Length);
        for (int i = 1; i < beforePages.Length; i++) {
            Assert.Equal(beforePages[i], afterPages[i]);
        }
        using DjVuDocument document = DjVuDocument.Open(archive);
        for (int i = 0; i < custom.Length; i++) {
            Assert.Equal(custom[i], document.GetPageMetadata(i)["custom"]);
        }
    }

    [SkippableFact]
    public void TextLayerWriter_MultiplePages_PreservesBookmarks() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 2);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var bookmarks = new[] {
            new DjVuBookmark("Chapter 1", "#1"),
            new DjVuBookmark("Chapter 2", "#2"),
        };
        File.WriteAllBytes(
            archive,
            encoder.SetBookmarks(File.ReadAllBytes(archive), bookmarks));

        var texts = new Dictionary<int, DjVuPageText>();
        for (int i = 0; i < 2; i++) {
            string word = i == 0 ? "FIRST" : "SECOND";
            texts[i] = new DjVuPageText(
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

        ArchiveTextLayerWriteResult result = ArchiveTextLayerWriter.Apply(archive, texts);

        Assert.Equal(2, result.PageCount);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.True(info.HasManifest);
        IReadOnlyList<DjVuBookmark> restored = ReadBookmarks(archive);
        Assert.Contains(restored, bookmark => bookmark.Title == "Chapter 1" && bookmark.Target == "#1");
        Assert.Contains(restored, bookmark => bookmark.Title == "Chapter 2" && bookmark.Target == "#2");
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains("FIRST", document.GetPageTextInfo(0)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains("SECOND", document.GetPageTextInfo(1)?.Text ?? "", System.StringComparison.OrdinalIgnoreCase);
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

    private static byte[] EncodeTestPage(DjVuEncoder encoder, int seed) {
        const int width = 64;
        const int height = 48;
        int stride = DjVuBitmap.GetStride(width, DjVuPixelFormat.BilevelMsb);
        var data = new byte[stride * height];
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                if ((x / 3 + y / 2 + seed) % 3 == 0) {
                    data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                }
            }
        }
        return encoder.EncodePage(
            new DjVuBitmap(width, height, stride, DjVuPixelFormat.BilevelMsb, data, 300),
            new DjVuEncodeOptions { Lossless = true });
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

    private static IReadOnlyList<DjVuBookmark> ReadBookmarks(string archive) {
        using DjVuDocument document = DjVuDocument.Open(archive);
        return document.GetBookmarks();
    }
}
