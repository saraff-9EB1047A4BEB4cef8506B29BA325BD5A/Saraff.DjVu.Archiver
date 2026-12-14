using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ExtractionPlannerTests {

    [Fact]
    public void Create_RestoresOriginalPaths() {
        using var temp = new TempDirectory();
        ArchiveTree tree = CreateTree();
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            RestoreOriginalPaths = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal(2, plan.Items.Count);
        Assert.Equal("2024/01/page-001.tif", plan.Items[0].RelativeOutputPath);
        Assert.Equal("cover.tif", plan.Items[1].RelativeOutputPath);
        Assert.All(plan.Items, item => Assert.StartsWith(temp.Root, item.FullOutputPath, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Create_StripRoot_RemovesFirstSegment() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            StripRoot = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("01/page-001.tif", plan.Items[0].RelativeOutputPath);
    }

    [Fact]
    public void Create_Flat_UsesOnlyFileName() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            Flat = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("page-001.tif", plan.Items[0].RelativeOutputPath);
        Assert.Equal("cover.tif", plan.Items[1].RelativeOutputPath);
    }

    [Fact]
    public void Create_SelectsFolderSubtree() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            NodePath = "2024",
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        ArchivePage page = Assert.Single(plan.Items).Page;
        Assert.Equal("page-001.tif", page.Name);
    }

    [Fact]
    public void Create_ResolvesPathCollisions() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        ArchivePage first = tree.Root.AddPage("page.tif", "same/page.tif");
        ArchivePage second = tree.Root.AddPage("page.tif", "same/page.tif");
        tree.RefreshPageIndices();
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("same/page.tif", plan.Items[0].RelativeOutputPath);
        Assert.Equal("same/page (2).tif", plan.Items[1].RelativeOutputPath);
        Assert.NotEmpty(plan.Warnings);
    }

    [Fact]
    public void Create_RejectsPathTraversal() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        ArchivePage page = tree.Root.AddPage("page.tif", "page.tif");
        page.OriginalPath = "../escape.tif";
        tree.RefreshPageIndices();
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
        };

        Assert.Throws<ArgumentException>(() => ExtractionPlanner.Create(request));
    }

    [Fact]
    public void Create_AddsEmptyFolderDirectories() {
        using var temp = new TempDirectory();
        ArchiveTree tree = CreateTree();
        tree.FindFolder("2024")!.AddFolder("empty");
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            RestoreOriginalPaths = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        string expected = Path.GetFullPath(Path.Combine(temp.Root, "2024", "empty"));
        Assert.Contains(expected, plan.Directories, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_AppliesNamePatternAndExtension() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            FileNamePattern = "{name}-{page}",
            OutputExtension = ".png",
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("page-001-0001.png", plan.Items[0].RelativeOutputPath);
        Assert.Equal("cover-0002.png", plan.Items[1].RelativeOutputPath);
    }

    private static ArchiveTree CreateTree() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("2024");
        ArchiveFolder month = folder.AddFolder("01");
        ArchivePage page = month.AddPage("page-001.tif", "2024/01/page-001.tif");
        page.PageIndex = 0;
        ArchivePage cover = tree.Root.AddPage("cover.tif", "cover.tif");
        cover.PageIndex = 1;
        return tree;
    }
}
