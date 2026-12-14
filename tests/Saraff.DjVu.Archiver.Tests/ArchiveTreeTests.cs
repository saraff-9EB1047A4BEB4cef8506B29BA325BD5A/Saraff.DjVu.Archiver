using System;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ArchiveTreeTests {

    [Fact]
    public void RefreshPageIndices_UsesDepthFirstOrder() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("2024");
        ArchivePage first = folder.AddPage("page-001.tif");
        ArchivePage second = folder.AddPage("page-002.tif");
        ArchivePage cover = tree.Root.AddPage("cover.tif");

        var pages = tree.RefreshPageIndices();

        Assert.Equal(new[] { first, second, cover }, pages);
        Assert.Equal(0, first.PageIndex);
        Assert.Equal(1, second.PageIndex);
        Assert.Equal(2, cover.PageIndex);
        Assert.Equal("2024/page-001.tif", first.Path);
        tree.Validate(expectedPageCount: 3);
    }

    [Fact]
    public void Validate_RejectsWrongPageIndex() {
        var tree = new ArchiveTree();
        ArchivePage page = tree.Root.AddPage("page.tif");
        page.PageIndex = 5;

        ArchiveValidationException exception = Assert.Throws<ArchiveValidationException>(
            () => tree.Validate(expectedPageCount: 1));

        Assert.Contains(exception.Errors, error => error.Contains("expected 0", StringComparison.Ordinal));
    }

    [Fact]
    public void Validate_RejectsEmptyFolder() {
        var tree = new ArchiveTree();
        tree.Root.AddFolder("empty");
        tree.RefreshPageIndices();

        ArchiveValidationException exception = Assert.Throws<ArchiveValidationException>(
            () => tree.Validate(allowEmptyFolders: false));

        Assert.Contains(exception.Errors, error => error.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void FindNode_ReturnsFolderAndPage() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("2024");
        ArchivePage page = folder.AddPage("page.tif");
        tree.RefreshPageIndices();

        Assert.Same(folder, tree.FindFolder("2024"));
        Assert.Same(page, tree.FindPage("2024/page.tif"));
        Assert.Null(tree.FindNode("2024/missing.tif"));
    }

    [Fact]
    public void CreateFlat_ProducesSequentialPageNames() {
        ArchiveTree tree = ArchiveTree.CreateFlat(3);

        Assert.Equal(3, tree.EnumeratePages().Count());
        Assert.Equal("page-0001", tree.Root.Children[0].Name);
        Assert.Equal("page-0003", tree.Root.Children[2].Name);
    }

    [Fact]
    public void OutlineBuilder_SkipsEmptyFoldersAndKeepsExternalBookmarks() {
        var tree = new ArchiveTree();
        ArchivePage page = tree.Root.AddPage("page.tif");
        tree.Root.AddFolder("empty");
        tree.RefreshPageIndices();
        var external = new[] {
            new DjVuBookmark("External", "https://example.com"),
        };

        var outline = ArchiveOutlineBuilder.Build(tree, external);

        Assert.Contains(outline, bookmark => bookmark.Title == page.Name);
        Assert.DoesNotContain(outline, bookmark => bookmark.Title == "empty");
        DjVuBookmark preserved = Assert.Single(
            outline,
            bookmark => bookmark.Title == ArchiveOutlineBuilder.PreservedBookmarksTitle);
        Assert.Contains(preserved.Children, bookmark => bookmark.Target == "https://example.com");
    }
}
