using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class CliFeatureCoreTests {

    [Fact]
    public void ImportPlanner_SortByDate_OrdersPagesByModificationTime() {
        using var temp = new TempDirectory();
        string first = temp.CreateFile("a.png");
        string second = temp.CreateFile("b.png");
        string third = temp.CreateFile("c.png");
        File.SetLastWriteTimeUtc(first, new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(second, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(third, new DateTime(2024, 2, 1, 0, 0, 0, DateTimeKind.Utc));
        var request = new ImportRequest {
            IncludeRootFolder = false,
            SortOrder = ImportSortOrder.Date,
        };
        request.Sources.Add(first);
        request.Sources.Add(second);
        request.Sources.Add(third);

        ImportPlan plan = ImportPlanner.Create(request);

        Assert.Equal(
            new[] { "b.png", "c.png", "a.png" },
            plan.Tree.EnumeratePages().Select(page => page.Name).ToArray());
    }

    [Fact]
    public void ImportPlanner_SortBySize_OrdersPagesByFileSize() {
        using var temp = new TempDirectory();
        string small = temp.CreateFile("small.png", "12");
        string large = temp.CreateFile("large.png", "123456");
        string medium = temp.CreateFile("medium.png", "1234");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            SortOrder = ImportSortOrder.Size,
        };
        request.Sources.Add(large);
        request.Sources.Add(medium);
        request.Sources.Add(small);

        ImportPlan plan = ImportPlanner.Create(request);

        Assert.Equal(
            new[] { "small.png", "medium.png", "large.png" },
            plan.Tree.EnumeratePages().Select(page => page.Name).ToArray());
    }

    [Fact]
    public void ExtractionPlanner_KeepExtension_PreservesMatchingExtensionOnly() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        ArchivePage jpeg = tree.Root.AddPage("photo.jpeg", "photo.jpeg");
        jpeg.PageIndex = 0;
        ArchivePage png = tree.Root.AddPage("scan.png", "scan.png");
        png.PageIndex = 1;
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            OutputExtension = ".jpg",
            KeepExtension = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("photo.jpeg", plan.Items[0].RelativeOutputPath);
        Assert.Equal("scan.jpg", plan.Items[1].RelativeOutputPath);
    }

    [Fact]
    public void ExtractionPlanner_WithoutKeepExtension_UsesTargetExtension() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        tree.Root.AddPage("photo.jpeg", "photo.jpeg");
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            OutputExtension = ".jpg",
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("photo.jpg", plan.Items[0].RelativeOutputPath);
    }

    [Fact]
    public void ArchiveTester_MissingFile_ReturnsInvalidResult() {
        using var temp = new TempDirectory();
        string missing = Path.Combine(temp.Root, "missing.djvu");

        ArchiveTestResult result = ArchiveTester.Test(missing);

        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [SkippableFact]
    public void ArchiveTester_ValidArchive_ReturnsValidResult() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "root/2024", new[] { "a.png", "b.png" });

        ArchiveTestResult result = ArchiveTester.Test(archive);

        Assert.True(result.IsValid);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(2, result.CheckedPages);
        Assert.Empty(result.Errors);
    }

    [SkippableFact]
    public void AddPages_FolderSource_MergesFolderByPolicy() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "2024", new[] { "a.png" });
        string source = CreateImageSource(temp, "2024", new[] { "b.png" });

        ArchiveEditor.AddPages(
            archive,
            new[] { source },
            options: CreateOptions(ArchiveMergePolicy.Merge));

        ArchiveInfo merged = ArchiveInspector.Read(archive);
        ArchiveFolder folder = Assert.Single(merged.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal("2024", folder.Name);
        Assert.Equal(
            new[] { "a.png", "b.png" },
            folder.Children.OfType<ArchivePage>().Select(page => page.Name).ToArray());
    }

    [SkippableFact]
    public void AddPages_ReplacePolicy_ReplacesCollidingFolder() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "2024", new[] { "a.png" });
        string source = CreateImageSource(temp, "2024", new[] { "b.png" });

        ArchiveEditor.AddPages(
            archive,
            new[] { source },
            options: CreateOptions(ArchiveMergePolicy.Replace));

        ArchiveInfo replaced = ArchiveInspector.Read(archive);
        ArchiveFolder folder = Assert.Single(replaced.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal("2024", folder.Name);
        Assert.Equal(
            new[] { "b.png" },
            folder.Children.OfType<ArchivePage>().Select(page => page.Name).ToArray());
    }

    [SkippableFact]
    public void AddPages_SuffixPolicy_KeepsBothFolders() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "2024", new[] { "a.png" });
        string source = CreateImageSource(temp, "2024", new[] { "b.png" });

        ArchiveEditor.AddPages(
            archive,
            new[] { source },
            options: CreateOptions(ArchiveMergePolicy.Suffix));

        ArchiveInfo suffixed = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "2024", "2024 (2)" },
            suffixed.Tree.Root.Children.OfType<ArchiveFolder>().Select(folder => folder.Name).ToArray());
        Assert.Equal(2, suffixed.PageCount);
    }

    [SkippableFact]
    public void AddPages_ReplacePolicy_KeepsImportOrderAfterReplacingPage() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "docs", new[] { "a.png", "x.png", "b.png" });
        string sourceRoot = Path.Combine(temp.Root, "replacement");
        Directory.CreateDirectory(sourceRoot);
        string x = Path.Combine(sourceRoot, "x.png");
        string y = Path.Combine(sourceRoot, "y.png");
        WritePng(x, "X2");
        WritePng(y, "Y");

        ArchiveEditor.AddPages(
            archive,
            new[] { x, y },
            folderPath: "docs",
            afterPagePath: "docs/a.png",
            options: CreateOptions(ArchiveMergePolicy.Replace));

        ArchiveInfo info = ArchiveInspector.Read(archive);
        ArchiveFolder folder = Assert.Single(info.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal(
            new[] { "a.png", "b.png", "x.png", "y.png" },
            folder.Children.OfType<ArchivePage>().Select(page => page.Name).ToArray());
    }

    [SkippableFact]
    public void Create_DjVuSource_ExpandsAllPages() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string source = CreateArchive(temp, "src", new[] { "one.png", "two.png" }, "source.djvu");
        string output = Path.Combine(temp.Root, "output.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(source);

        ArchiveCreator.Create(ImportPlanner.Create(request), output, CreateOptions());

        ArchiveInfo info = ArchiveInspector.Read(output);
        Assert.Equal(2, info.PageCount);
    }

    [SkippableFact]
    public void AddPages_DjVuSource_CopiesPagesVerbatimWhenNoReencode() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, "docs", new[] { "a.png" });
        string source = CreateArchive(temp, "src", new[] { "one.png", "two.png" }, "source.djvu");
        Assert.True(DjVuPageContainer.TryReadPages(source, out byte[][] sourcePages));

        ArchiveEditor.AddPages(
            archive,
            new[] { source },
            folderPath: "docs",
            options: CreateOptions(ArchiveMergePolicy.Merge, noReencode: true));

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(3, info.PageCount);
        Assert.True(DjVuPageContainer.TryReadPages(archive, out byte[][] archivePages));
        Assert.Equal(3, archivePages.Length);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var encodeOptions = new DjVuEncodeOptions { Lossless = true };
        using DjVuDocument document = DjVuDocument.Open(archive);
        for (int sourceIndex = 0; sourceIndex < sourcePages.Length; sourceIndex++) {
            bool matched = false;
            for (int targetIndex = 1; targetIndex < archivePages.Length && !matched; targetIndex++) {
                byte[] withTargetMetadata = encoder.SetMetadata(
                    sourcePages[sourceIndex],
                    document.GetPageMetadata(targetIndex),
                    encodeOptions);
                matched = withTargetMetadata.AsSpan().SequenceEqual(archivePages[targetIndex]);
            }
            Assert.True(matched, "Source page " + sourceIndex + " was not copied verbatim.");
        }
    }

    [SkippableFact]
    public void CreateBatch_WithParallelJobs_CreatesAllDocuments() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        for (int index = 0; index < 4; index++) {
            WritePng(Path.Combine(input, "page-" + (index + 1) + ".png"), "PAGE " + (index + 1));
        }
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);
        ArchiveCreationOptions options = CreateOptions();
        options.MaxDegreeOfParallelism = 2;

        ArchiveBatchCreationResult result = ArchiveCreator.CreateBatch(
            batch,
            Path.Combine(temp.Root, "out"),
            options);

        Assert.Equal(4, result.Documents.Count);
        Assert.All(result.Documents, document => Assert.True(File.Exists(document.Result.OutputPath)));
    }

    [SkippableFact]
    public void CreateBatch_OutputMatchingInputSource_IsRejectedBeforeWriting() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string source = CreateImageSource(temp, "", new[] { "a.png" });
        string original = CreateArchive(temp, "", new[] { "a.png" }, "original.djvu");
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        File.Copy(Path.Combine(source, "a.png"), Path.Combine(input, "a.png"));
        string sourceArchive = Path.Combine(input, "a.djvu");
        File.Copy(original, sourceArchive);
        byte[] before = File.ReadAllBytes(sourceArchive);
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.ThrowsAny<IOException>(() => ArchiveCreator.CreateBatch(
            batch,
            input,
            CreateOptions()));

        Assert.Equal(before, File.ReadAllBytes(sourceArchive));
        Assert.False(File.Exists(Path.Combine(input, "a (2).djvu")));
    }

    [SkippableFact]
    public void Create_ExpandedMultipageSiblingCollision_UsesUniqueNames() {
        RequireEnvironment();
        using var temp = new TempDirectory();
        string book = CreateArchive(temp, "book-source", new[] { "p1.png", "p2.png" }, "book-input.djvu");
        string single = CreateArchive(temp, "single-source", new[] { "only.png" }, "single-input.djvu");
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        File.Copy(book, Path.Combine(input, "book.djvu"));
        File.Copy(single, Path.Combine(input, "book (2).djvu"));
        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        string archive = Path.Combine(temp.Root, "archive.djvu");

        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(3, info.PageCount);
        Assert.Equal(3, info.Tree.EnumeratePages().Select(page => page.Name).Distinct().Count());
    }

    private static void RequireEnvironment() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(DjVuShim.IsAvailable, "native shim is not available.");
    }

    private static ArchiveCreationOptions CreateOptions(ArchiveMergePolicy policy = ArchiveMergePolicy.Suffix, bool noReencode = false) {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            MergePolicy = policy,
            NoReencode = noReencode,
        };
    }

    private static string CreateArchive(
        TempDirectory temp,
        string folder,
        string[] files,
        string archiveName = "archive.djvu") {

        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(CreateImageSource(temp, folder, files));
        string archive = Path.Combine(temp.Root, archiveName);
        if (File.Exists(archive)) {
            File.Delete(archive);
        }
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());
        return archive;
    }

    private static string CreateImageSource(TempDirectory temp, string folder, string[] files) {
        string sourceRoot = Path.Combine(temp.Root, "input-" + Guid.NewGuid().ToString("N"));
        string sourceDirectory = Path.Combine(
            sourceRoot,
            folder.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(sourceDirectory);
        foreach (string file in files) {
            WritePng(Path.Combine(sourceDirectory, file), Path.GetFileNameWithoutExtension(file));
        }
        return sourceRoot;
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
