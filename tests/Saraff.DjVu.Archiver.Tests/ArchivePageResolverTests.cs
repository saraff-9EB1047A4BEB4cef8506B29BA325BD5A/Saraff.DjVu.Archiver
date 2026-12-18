using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ArchivePageResolverTests {

    [Fact]
    public void ResolvePages_MultipleNodesDeduplicatesAndPreservesTreeOrder() {
        ArchiveTree tree = CreateTree();

        IReadOnlyList<ArchivePage> pages = ArchivePageResolver.ResolvePages(
            tree,
            new[] { "cover.tif", "2024", "2024/01/page-001.tif" });

        Assert.Equal(new[] { "page-001.tif", "page-002.tif", "cover.tif" }, pages.Select(page => page.Name));
        Assert.Equal(new[] { 0, 1, 2 }, pages.Select(page => page.PageIndex));
    }

    [Fact]
    public void ResolvePages_EmptyFolderReturnsNoPages() {
        ArchiveTree tree = CreateTree();
        tree.FindFolder("2024")!.AddFolder("empty");

        IReadOnlyList<ArchivePage> pages = ArchivePageResolver.ResolvePages(tree, new[] { "2024/empty" });

        Assert.Empty(pages);
    }

    [Fact]
    public void ResolvePages_MissingNodeThrows() {
        ArchiveTree tree = CreateTree();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => ArchivePageResolver.ResolvePages(tree, new[] { "missing" }));

        Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
    }

    private static ArchiveTree CreateTree() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("2024");
        ArchiveFolder month = folder.AddFolder("01");
        month.AddPage("page-001.tif", "2024/01/page-001.tif");
        month.AddPage("page-002.tif", "2024/01/page-002.tif");
        tree.Root.AddPage("cover.tif", "cover.tif");
        tree.RefreshPageIndices();
        return tree;
    }
}
