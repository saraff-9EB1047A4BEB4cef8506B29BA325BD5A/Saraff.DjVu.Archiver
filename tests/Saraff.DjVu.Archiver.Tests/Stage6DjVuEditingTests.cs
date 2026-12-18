using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class Stage6DjVuEditingTests {

    [SkippableFact]
    public void Editor_EditsSharedIndirectDocument_KeepsSharedComponentAndStructure() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateSharedIndirectArchive(temp, 2);
        string sharedPath = Path.Combine(Path.GetDirectoryName(archive)!, "shared.djvu");
        byte[] sharedBefore = File.ReadAllBytes(sharedPath);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? before));
        Assert.NotNull(before);
        Assert.Single(before!.Components);
        byte[] imageBefore = DjVuIndirectLayout.ReadPageImageChunks(before.ReadStandalonePage(0));

        ArchiveEditor.SetPageRotation(
            archive,
            "page-0001",
            DjVuRotation.Rotate90,
            CreateOptions());

        ArchiveInfo afterRotation = ArchiveInspector.Read(archive);
        Assert.True(afterRotation.IsIndirect);
        Assert.Equal(2, afterRotation.PageCount);
        Assert.Equal(sharedBefore, File.ReadAllBytes(sharedPath));
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? rotated));
        Assert.NotNull(rotated);
        Assert.Equal("shared.djvu", rotated!.Components.Single().Name);
        Assert.Equal(imageBefore, DjVuIndirectLayout.ReadPageImageChunks(rotated.ReadStandalonePage(0)));
        using (DjVuDocument document = DocumentAccess.Open(archive)) {
            Assert.Equal(DjVuRotation.Rotate90, document.ReadPageInfo(0).Rotation);
        }
        AssertSharedInclude(rotated!, 0, "shared.djvu");

        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        ArchiveEditor.AddPages(archive, new[] { added }, options: CreateOptions());

        ArchiveInfo afterAdd = ArchiveInspector.Read(archive);
        Assert.True(afterAdd.IsIndirect);
        Assert.Equal(3, afterAdd.PageCount);
        Assert.True(File.Exists(sharedPath));
        Assert.Equal(sharedBefore, File.ReadAllBytes(sharedPath));
        using (DjVuDocument document = DocumentAccess.Open(archive)) {
            Assert.Equal(3, document.PageCount);
            for (int i = 0; i < document.PageCount; i++) {
                Assert.True(document.RenderPage(i, new DjVuRenderOptions()).Width > 0);
            }
        }
        Assert.True(DjVuIndirectLayout.TryRead(archive, 3, out DjVuIndirectLayout? afterAddLayout));
        AssertSharedInclude(afterAddLayout!, 0, "shared.djvu");

        ArchiveOutlineService.SetPageTitle(archive, "page-0001", "Shared cover", CreateOptions());

        ArchiveInfo afterTitle = ArchiveInspector.Read(archive);
        Assert.True(afterTitle.IsIndirect);
        Assert.Equal("Shared cover", afterTitle.Tree.EnumeratePages().First().EffectiveTitle);
        Assert.True(File.Exists(sharedPath));
        Assert.Equal(sharedBefore, File.ReadAllBytes(sharedPath));
        Assert.True(DjVuIndirectLayout.TryRead(archive, 3, out DjVuIndirectLayout? afterTitleLayout));
        AssertSharedInclude(afterTitleLayout!, 0, "shared.djvu");
    }

    [SkippableFact]
    public void IndirectLayout_RecoversInterruptedPageRewriteFromBackup() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateSharedIndirectArchive(temp, 2);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? layout));
        string pagePath = layout!.Entries[0].FilePath;
        byte[] original = File.ReadAllBytes(pagePath);
        string backup = pagePath + DjVuIndirectLayout.TransactionBackupSuffix;
        string pending = pagePath + DjVuIndirectLayout.TransactionPendingSuffix;
        File.WriteAllBytes(backup, original);
        File.WriteAllText(pending, "0000000000000000000000000000000000000000000000000000000000000000");
        File.WriteAllBytes(pagePath, new byte[] { 0x01, 0x02, 0x03 });

        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? recovered));
        Assert.NotNull(recovered);
        Assert.Equal(original, File.ReadAllBytes(pagePath));
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(pending));
    }

    [SkippableFact]
    public void Editor_EditsCopiedSharedIndirectDocument_DoesNotMutateOriginal() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateSharedIndirectArchive(temp, 2);
        string directory = Path.GetDirectoryName(archive)!;
        string copy = Path.Combine(directory, "copy.djvu");
        File.Copy(archive, copy);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? originalLayout));
        string originalPagePath = originalLayout!.Entries[0].FilePath;
        string originalPage2Path = originalLayout.Entries[1].FilePath;
        byte[] originalPage = File.ReadAllBytes(originalPagePath);
        byte[] originalPage2 = File.ReadAllBytes(originalPage2Path);

        ArchiveEditor.SetPageRotation(copy, "page-0001", DjVuRotation.Rotate90, CreateOptions());

        Assert.Equal(originalPage, File.ReadAllBytes(originalPagePath));
        Assert.Equal(originalPage2, File.ReadAllBytes(originalPage2Path));
        using DjVuDocument originalDocument = DocumentAccess.Open(archive);
        Assert.Equal(DjVuRotation.None, originalDocument.ReadPageInfo(0).Rotation);
        using DjVuDocument copyDocument = DocumentAccess.Open(copy);
        Assert.Equal(DjVuRotation.Rotate90, copyDocument.ReadPageInfo(0).Rotation);
        Assert.True(copyDocument.RenderPage(0, new DjVuRenderOptions()).Width > 0);
    }

    [SkippableFact]
    public void SaveCopy_FromSharedIndirectDocument_MaterializesDependencies() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateSharedIndirectArchive(temp, 2);
        var session = ArchiveEditSession.Open(archive, CreateOptions());
        string target = Path.Combine(temp.Root, "copies", "saved.djvu");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        session.SaveCopyTo(target, CreateOptions());

        ArchiveInfo info = ArchiveInspector.Read(target);
        Assert.Equal(2, info.PageCount);
        Assert.False(info.IsIndirect);
        using DjVuDocument document = DocumentAccess.Open(target);
        for (int i = 0; i < document.PageCount; i++) {
            Assert.True(document.RenderPage(i, new DjVuRenderOptions()).Width > 0);
            Assert.Contains("background", document.GetPageAnnotations(i) ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    [SkippableFact]
    public void AddPages_FromSharedIndirectSource_CopiesWithoutReencoding() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string source = CreateSharedIndirectArchive(temp, 2);
        Assert.True(DjVuIndirectLayout.TryRead(source, 2, out DjVuIndirectLayout? sourceLayout));
        byte[][] sourcePages = Enumerable.Range(0, 2)
            .Select(index => sourceLayout!.ReadStandalonePage(index))
            .ToArray();
        byte[][] sourceImages = sourcePages
            .Select(page => DjVuIndirectLayout.ReadPageImageChunks(page))
            .ToArray();
        byte[] sourceMainBefore = File.ReadAllBytes(source);

        string target = Path.Combine(temp.Root, "target.djvu");
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "target.png"), "TARGET");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(ImportPlanner.Create(request), target, CreateOptions());

        ArchiveCreationOptions options = CreateOptions();
        options.NoReencode = true;
        ArchiveEditor.AddPages(target, new[] { source }, options: options);

        ArchiveInfo info = ArchiveInspector.Read(target);
        Assert.Equal(3, info.PageCount);
        Assert.True(DjVuPageContainer.TryReadPages(target, out byte[][] targetPages));
        for (int i = 0; i < sourceImages.Length; i++) {
            byte[] imported = targetPages[i + 1];
            Assert.Equal(sourceImages[i], DjVuIndirectLayout.ReadPageImageChunks(imported));
        }
        Assert.Equal(sourceMainBefore, File.ReadAllBytes(source));
        using DjVuDocument document = DjVuDocument.Open(target);
        Assert.Contains("background", document.GetPageAnnotations(1) ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [SkippableFact]
    public void RotatePage_ChangesOnlyInfoChunk_AndSupportsSessionUndo() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        ArchiveInfo beforeInfo = ArchiveInspector.Read(archive);
        string firstPagePath = beforeInfo.Tree.EnumeratePages().First().Path;
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] beforePages));
        byte[] beforeImage = DjVuIndirectLayout.ReadPageImageChunks(beforePages[0]);

        ArchiveEditor.RotatePage(archive, firstPagePath, clockwise: true, options: CreateOptions());

        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] rotatedPages));
        Assert.Equal(beforeImage, DjVuIndirectLayout.ReadPageImageChunks(rotatedPages[0]));
        Assert.Equal(DjVuRotation.Rotate270, DjVuIff.GetRotation(rotatedPages[0]));
        Assert.Equal(beforePages[1], rotatedPages[1]);

        ArchiveEditSession session = ArchiveEditSession.Open(archive, CreateOptions());
        session.SetPageRotation(0, DjVuRotation.Rotate180);
        Assert.True(session.HasUnsavedChanges);
        Assert.True(session.Undo());
        Assert.False(session.HasUnsavedChanges);
    }

    [SkippableFact]
    public void OutlineService_TitlesAreIndependentOfPathsAndPersisted() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        string firstPagePath = ArchiveInspector.Read(archive).Tree.EnumeratePages().First().Path;

        ArchiveOutlineService.SetPageTitle(archive, firstPagePath, "Cover", CreateOptions());

        Assert.Equal("Cover", ArchiveOutlineService.GetPageTitle(archive, firstPagePath));
        Assert.Equal("Cover", ArchiveOutlineService.GetPageTitles(archive)[0].Title);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        ArchivePage page = info.Tree.FindPage(firstPagePath)!;
        Assert.Equal("Cover", page.Title);
        Assert.Equal(firstPagePath, page.Path);
        using (DjVuDocument document = DocumentAccess.Open(archive)) {
            Assert.Contains(document.GetBookmarks(), bookmark => bookmark.Title == "Cover");
        }
        IReadOnlyList<ArchiveOutlineNode> outline = ArchiveOutlineService.Read(archive);
        Assert.Contains(outline, node => node.Title == "Cover");
        Assert.DoesNotContain(outline, node => node.Title == "page-1.png");

        ArchiveEditor.Rename(archive, firstPagePath, "renamed.png", CreateOptions());
        ArchiveInfo renamed = ArchiveInspector.Read(archive);
        ArchivePage renamedPage = renamed.Tree.EnumeratePages().First();
        Assert.Equal("Cover", renamedPage.Title);
        Assert.Equal("renamed.png", renamedPage.Name);
        using (DjVuDocument document = DocumentAccess.Open(archive)) {
            Assert.Contains(document.GetBookmarks(), bookmark => bookmark.Title == "Cover");
        }
    }

    [SkippableFact]
    public void SinglePageRotationAndTitle_PreservesRotationAcrossMetadataUpdate() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "single");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "only.png"), "ONLY");
        string archive = Path.Combine(temp.Root, "single.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = false,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());
        string pagePath = ArchiveInspector.Read(archive).Tree.EnumeratePages().Single().Path;

        ArchiveEditor.SetPageRotation(archive, pagePath, DjVuRotation.Rotate90, CreateOptions());
        ArchiveOutlineService.SetPageTitle(archive, pagePath, "Single title", CreateOptions());

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal("Single title", info.Tree.EnumeratePages().Single().Title);
        using DjVuDocument document = DocumentAccess.Open(archive);
        Assert.Equal(DjVuRotation.Rotate90, document.ReadPageInfo(0).Rotation);
        Assert.Equal("Single title", document.GetBookmarks().Single().Title);
    }

    private static void AssertSharedInclude(DjVuIndirectLayout layout, int pageIndex, string sharedName) {
        string raw = Encoding.Latin1.GetString(layout.ReadStandalonePage(pageIndex));
        Assert.Contains("INCL", raw, StringComparison.Ordinal);
        Assert.Contains(sharedName, raw, StringComparison.Ordinal);
    }

    private static void RequireEnvironment() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(Saraff.DjVu.Native.NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
    }

    private static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
    }

    private static string CreateSharedIndirectArchive(TempDirectory temp, int pageCount) {
        string directory = Path.Combine(temp.Root, "shared-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var pages = new byte[pageCount][];
        for (int i = 0; i < pageCount; i++) {
            pages[i] = EncodePage(encoder, i);
        }
        const string sharedName = "shared.djvu";
        byte[] shared = DjVuIff.BuildForm(
            DjVuChunkIds.FormDjVi,
            new[] {
                new DjVuIffChunk(
                    "ANTa",
                    Encoding.UTF8.GetBytes("(background #FFFFFF)")),
            });
        for (int i = 0; i < pages.Length; i++) {
            Assert.True(DjVuIff.TryParse(
                pages[i],
                out string formType,
                out List<DjVuIffChunk> chunks,
                out bool hasMagic));
            var withIncl = new List<DjVuIffChunk> {
                new DjVuIffChunk(DjVuChunkIds.Incl, Encoding.UTF8.GetBytes(sharedName)),
            };
            withIncl.AddRange(chunks);
            pages[i] = DjVuIff.BuildForm(formType, withIncl, hasMagic);
        }
        Assert.True(DjVuShim.TryEncodeIndirectDirmShared(
            pages.Select(page => page.Length - 4).ToArray(),
            shared.Length - 4,
            sharedName,
            out byte[] dirm,
            out string? error), error);
        string archive = Path.Combine(directory, "archive.djvu");
        File.WriteAllBytes(archive, DjVuIndirectLayout.BuildMain(dirm, null));
        File.WriteAllBytes(Path.Combine(directory, sharedName), shared);
        for (int i = 0; i < pages.Length; i++) {
            File.WriteAllBytes(
                Path.Combine(directory, "page" + (i + 1).ToString("D4") + ".djvu"),
                pages[i]);
        }
        return archive;
    }

    private static string CreateBundledArchive(TempDirectory temp, int pageCount) {
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        for (int i = 0; i < pageCount; i++) {
            WritePng(Path.Combine(input, "page-" + (i + 1) + ".png"), "PAGE " + (i + 1));
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());
        return archive;
    }

    private static byte[] EncodePage(DjVuEncoder encoder, int seed) {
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
}
