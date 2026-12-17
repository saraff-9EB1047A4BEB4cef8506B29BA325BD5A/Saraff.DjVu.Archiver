using System;
using System.Collections.Generic;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class IndirectBookmarkTests {

    [Fact]
    public void RemapBookmarks_MapsIndirectPageIdsToRebuiltPageNumbers() {
        var info = new ArchiveInfo(
            "archive.djvu",
            2,
            new ArchiveTree(),
            new Dictionary<string, string>(),
            HasManifest: false,
            IsIndirect: true,
            ExternalBookmarks: Array.Empty<DjVuBookmark>(),
            Warnings: null,
            IndirectPageIds: new[] { "chapter1.djvu", "chapter2.djvu" },
            OriginalBookmarks: Array.Empty<DjVuBookmark>());
        var bookmarks = new[] {
            new DjVuBookmark("Chapter 2", "#chapter2.djvu", new[] {
                new DjVuBookmark("Chapter 1", "#chapter1.djvu"),
                new DjVuBookmark("Site", "https://example.com"),
            }),
            new DjVuBookmark("Missing", "#missing.djvu"),
        };
        var pageMap = new Dictionary<int, int> {
            [1] = 2,
            [2] = 1,
        };

        IReadOnlyList<DjVuBookmark> remapped = ArchiveBookmarkMapper.RemapBookmarks(
            bookmarks,
            pageMap,
            ArchiveBookmarkMapper.CreateTargetPageMap(info));

        Assert.Equal("#1", remapped[0].Target);
        Assert.Equal("#2", remapped[0].Children[0].Target);
        Assert.Equal("https://example.com", remapped[0].Children[1].Target);
        Assert.Equal("#missing.djvu", remapped[1].Target);
    }
}
