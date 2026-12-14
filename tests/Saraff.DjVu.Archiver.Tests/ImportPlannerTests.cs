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
}
