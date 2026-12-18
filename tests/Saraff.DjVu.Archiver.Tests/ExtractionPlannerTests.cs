using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Paths;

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
    public void Create_SelectsMultipleNodePathsWithoutDuplicates() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            NodePaths = new[] { "2024", "cover.tif", "2024/01/page-001.tif" },
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal(
            new[] { "page-001.tif", "cover.tif" },
            plan.Items.Select(item => item.Page.Name));
    }

    [Fact]
    public void Create_AddsEmptyFolderForSelectedEmptyFolder() {
        using var temp = new TempDirectory();
        ArchiveTree tree = CreateTree();
        tree.FindFolder("2024")!.AddFolder("empty");
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            NodePaths = new[] { "2024/empty", "cover.tif" },
            RestoreOriginalPaths = true,
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("cover.tif", Assert.Single(plan.Items).Page.Name);
        string expected = Path.GetFullPath(Path.Combine(temp.Root, "2024", "empty"));
        Assert.Contains(expected, plan.Directories, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_RenamesNestedEmptyFoldersUnderRenamedFolder() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        ArchivePage page = tree.Root.AddPage("scan.tif", "scan.tif");
        page.PageIndex = 0;
        ArchiveFolder folder = tree.Root.AddFolder("scan.png");
        folder.AddFolder("sub");
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            NodePaths = new[] { "scan.png", "scan.tif" },
            RestoreOriginalPaths = true,
            OutputExtension = ".png",
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        ExtractionItem item = Assert.Single(plan.Items);
        Assert.Equal("scan.png", item.RelativeOutputPath);
        string renamed = Path.GetFullPath(Path.Combine(temp.Root, "scan (2).png"));
        string nested = Path.GetFullPath(Path.Combine(temp.Root, "scan (2).png", "sub"));
        Assert.Equal(new[] { renamed, nested }, plan.Directories);
        Assert.DoesNotContain(
            Path.GetFullPath(Path.Combine(temp.Root, "scan.png", "sub")),
            plan.Directories,
            StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_EmptyNodePathsFallsBackToNodePath() {
        using var temp = new TempDirectory();
        var request = new ExtractionRequest {
            Tree = CreateTree(),
            DestinationRoot = temp.Root,
            NodePath = "cover.tif",
            NodePaths = Array.Empty<string>(),
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Equal("cover.tif", Assert.Single(plan.Items).Page.Name);
    }

    [Fact]
    public void Create_RenamesEmptyFolderCollidingWithOutputFile() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        ArchivePage page = tree.Root.AddPage("scan.tif", "scan.tif");
        page.PageIndex = 0;
        tree.Root.AddFolder("scan.png");
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            NodePaths = new[] { "scan.png", "scan.tif" },
            RestoreOriginalPaths = true,
            OutputExtension = ".png",
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        ExtractionItem item = Assert.Single(plan.Items);
        Assert.Equal("scan.png", item.RelativeOutputPath);
        string directory = Assert.Single(plan.Directories);
        Assert.False(ArchivePathSanitizer.AreSamePath(directory, item.FullOutputPath));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(temp.Root, "scan (2).png")),
            directory);
        Assert.NotEmpty(plan.Warnings);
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
