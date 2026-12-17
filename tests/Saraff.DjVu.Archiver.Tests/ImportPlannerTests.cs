using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ImportPlannerTests {

    [Fact]
    public void Create_OneDocument_PreservesFolderHierarchyAndNaturalOrder() {
        using var temp = new TempDirectory();
        temp.CreateFile("2024/01/page-10.tif");
        temp.CreateFile("2024/01/page-2.tif");
        temp.CreateFile("2024/cover.tif");
        temp.CreateFile("notes.txt");

        var request = new ImportRequest {
            Mode = ImportMode.OneDocument,
            IncludeRootFolder = true,
            Recursive = true,
        };
        request.Sources.Add(temp.Root);

        ImportPlan plan = ImportPlanner.Create(request);

        ArchiveFolder rootFolder = Assert.Single(plan.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal(Path.GetFileName(temp.Root), rootFolder.Name);
        ArchiveFolder year = Assert.Single(rootFolder.Children.OfType<ArchiveFolder>());
        Assert.Equal("2024", year.Name);
        ArchiveFolder month = Assert.Single(year.Children.OfType<ArchiveFolder>());
        Assert.Equal("01", month.Name);
        Assert.Equal(
            new[] { "page-2.tif", "page-10.tif" },
            month.Children.OfType<ArchivePage>().Select(page => page.Name));
        Assert.Equal(3, plan.Tree.EnumeratePages().Count());
        Assert.Equal(
            new[] { "page-2.tif", "page-10.tif", "cover.tif" },
            plan.Tree.EnumeratePages().Select(page => page.Name));
    }

    [Fact]
    public void Create_WithoutRootFolder_PlacesPagesAtRoot() {
        using var temp = new TempDirectory();
        temp.CreateFile("page.tif");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(temp.Root);

        ImportPlan plan = ImportPlanner.Create(request);

        ArchivePage page = Assert.Single(plan.Tree.Root.Children.OfType<ArchivePage>());
        Assert.Equal("page.tif", page.Name);
        Assert.Equal("page.tif", page.OriginalPath);
    }

    [Fact]
    public void Create_Flat_RemovesSubdirectories() {
        using var temp = new TempDirectory();
        temp.CreateFile("a/page.tif");
        temp.CreateFile("b/page.tif");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            PreserveHierarchy = false,
        };
        request.Sources.Add(temp.Root);

        ImportPlan plan = ImportPlanner.Create(request);

        Assert.All(plan.Tree.Root.Children.OfType<ArchivePage>(), page => Assert.Contains("page", page.Name));
        Assert.Equal(2, plan.Tree.EnumeratePages().Count());
        Assert.Contains(plan.Tree.EnumeratePages(), page => page.Name == "page (2).tif");
    }

    [Fact]
    public void Create_NonRecursive_DoesNotIncludeSubfolders() {
        using var temp = new TempDirectory();
        temp.CreateFile("top.tif");
        temp.CreateFile("nested/inner.tif");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = false,
        };
        request.Sources.Add(temp.Root);

        ImportPlan plan = ImportPlanner.Create(request);

        Assert.Single(plan.Tree.EnumeratePages());
        Assert.Equal("top.tif", plan.Tree.EnumeratePages().Single().Name);
    }

    [Fact]
    public void Create_ThrowsWhenNoSupportedFiles() {
        using var temp = new TempDirectory();
        temp.CreateFile("notes.txt");
        var request = new ImportRequest();
        request.Sources.Add(temp.Root);

        Assert.Throws<ImportPlanException>(() => ImportPlanner.Create(request));
    }

    [Fact]
    public void Create_PreservesSourceMetadata() {
        using var temp = new TempDirectory();
        string path = temp.CreateFile("page.tif", "content");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(path);

        ImportPlan plan = ImportPlanner.Create(request);

        ArchivePage page = plan.Tree.EnumeratePages().Single();
        Assert.Equal(7, page.SourceSize);
        Assert.NotNull(page.SourceModifiedUtc);
    }

    [Fact]
    public void CreateBatch_PerFile_CreatesFlatDocumentsWithUniqueNames() {
        using var temp = new TempDirectory();
        temp.CreateFile("a/cover.png");
        temp.CreateFile("a/page.tif");
        temp.CreateFile("b/page.tif");
        temp.CreateFile("notes.txt");
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(temp.Root);

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.Equal(
            new[] { "cover.djvu", "page.djvu", "page (2).djvu" },
            batch.Documents.Select(document => document.RelativeOutputPath).ToArray());
        Assert.All(batch.Documents, document => {
            ArchivePage page = Assert.Single(document.Plan.Tree.EnumeratePages());
            Assert.Equal(page.Name, document.Plan.Files.Single().Name);
        });
        Assert.Equal(
            new[] { "cover.png", "page.tif", "page.tif" },
            batch.Documents.Select(document => document.Plan.Files.Single().Name).ToArray());
    }

    [Fact]
    public void CreateBatch_Mirror_PreservesRelativeDirectories() {
        using var temp = new TempDirectory();
        temp.CreateFile("2024/01/page-2.tif");
        temp.CreateFile("2024/01/page-10.tif");
        temp.CreateFile("2024/cover.tif");
        var request = new ImportRequest {
            Mode = ImportMode.Mirror,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(temp.Root);

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.Equal(
            new[] {
                "2024/01/page-2.djvu",
                "2024/01/page-10.djvu",
                "2024/cover.djvu",
            },
            batch.Documents.Select(document => document.RelativeOutputPath).ToArray());
        Assert.All(batch.Documents, document =>
            Assert.Single(document.Plan.Tree.EnumeratePages()));
        Assert.Equal(
            "2024/01/page-2.tif",
            batch.Documents[0].Plan.Tree.EnumeratePages().Single().OriginalPath);
    }

    [Fact]
    public void CreateBatch_Mirror_ResolvesSameBaseNameCollisions() {
        using var temp = new TempDirectory();
        temp.CreateFile("a/page.png");
        temp.CreateFile("a/page.tif");
        var request = new ImportRequest {
            Mode = ImportMode.Mirror,
            IncludeRootFolder = false,
        };
        request.Sources.Add(temp.Root);

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.Equal(
            new[] { "a/page.djvu", "a/page (2).djvu" },
            batch.Documents.Select(document => document.RelativeOutputPath).ToArray());
    }

    [Fact]
    public void CreateBatch_Mirror_AvoidsFileAndDirectoryPathConflicts() {
        using var temp = new TempDirectory();
        temp.CreateFile("scan.png");
        temp.CreateFile("scan.djvu/page.png");
        var request = new ImportRequest {
            Mode = ImportMode.Mirror,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(temp.Root);

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        string[] paths = batch.Documents
            .Select(document => document.RelativeOutputPath)
            .ToArray();
        Assert.Equal(2, paths.Length);
        Assert.Equal(2, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (string path in paths) {
            Assert.EndsWith(".djvu", path, StringComparison.OrdinalIgnoreCase);
            foreach (string other in paths) {
                Assert.False(
                    other.Length > path.Length
                    && other.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase),
                    $"'{path}' must not be both a file and a directory prefix of '{other}'.");
            }
        }
    }

    [Fact]
    public void CreateBatch_PerFolder_GroupsPagesByDirectory() {
        using var temp = new TempDirectory();
        temp.CreateFile("scans/root.tif");
        temp.CreateFile("scans/2024/cover.tif");
        temp.CreateFile("scans/2024/01/page-2.tif");
        temp.CreateFile("scans/2024/01/page-10.tif");
        var request = new ImportRequest {
            Mode = ImportMode.PerFolder,
            IncludeRootFolder = true,
            Recursive = true,
        };
        request.Sources.Add(Path.Combine(temp.Root, "scans"));

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.Equal(
            new[] { "scans.djvu", "2024.djvu", "01.djvu" },
            batch.Documents.Select(document => document.RelativeOutputPath).ToArray());
        ImportDocumentPlan root = batch.Documents[0];
        Assert.Equal("scans/root.tif", Assert.Single(root.Plan.Tree.EnumeratePages()).OriginalPath);
        ImportDocumentPlan month = batch.Documents[2];
        Assert.Equal(
            new[] { "page-2.tif", "page-10.tif" },
            month.Plan.Tree.EnumeratePages().Select(page => page.Name).ToArray());
        Assert.Equal(
            new[] { "scans/2024/01/page-2.tif", "scans/2024/01/page-10.tif" },
            month.Plan.Tree.EnumeratePages().Select(page => page.OriginalPath).ToArray());
    }

    [Fact]
    public void CreateBatch_PerFolder_ResolvesFolderNameCollisions() {
        using var temp = new TempDirectory();
        temp.CreateFile("a/sub/one.tif");
        temp.CreateFile("b/sub/two.tif");
        var request = new ImportRequest {
            Mode = ImportMode.PerFolder,
            IncludeRootFolder = false,
        };
        request.Sources.Add(temp.Root);

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.Equal(
            new[] { "sub.djvu", "sub (2).djvu" },
            batch.Documents.Select(document => document.RelativeOutputPath).ToArray());
    }

    [Fact]
    public void CreateBatch_OneDocument_ReturnsSingleSuggestedOutput() {
        using var temp = new TempDirectory();
        temp.CreateFile("input/page.tif");
        var request = new ImportRequest {
            Mode = ImportMode.OneDocument,
            IncludeRootFolder = true,
        };
        request.Sources.Add(Path.Combine(temp.Root, "input"));

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        ImportDocumentPlan document = Assert.Single(batch.Documents);
        Assert.Equal("input.djvu", document.RelativeOutputPath);
        Assert.Equal("input", document.Plan.RootName);
    }
}
