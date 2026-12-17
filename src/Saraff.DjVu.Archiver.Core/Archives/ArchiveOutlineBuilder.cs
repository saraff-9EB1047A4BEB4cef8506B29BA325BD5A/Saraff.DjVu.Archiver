using System;
using System.Collections.Generic;
using System.Linq;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Builds DjVu outline bookmarks from an archive tree.
/// </summary>
public static class ArchiveOutlineBuilder {

    /// <summary>
    /// The title of the outline branch that keeps bookmarks not represented by the archive tree.
    /// </summary>
    public const string PreservedBookmarksTitle = "Ссылки/Прочее";

    /// <summary>
    /// Builds the outline entries for the tree.
    /// </summary>
    public static IReadOnlyList<DjVuBookmark> Build(
        ArchiveTree tree,
        IEnumerable<DjVuBookmark>? preservedBookmarks = null) {

        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        tree.RefreshPageIndices();
        var bookmarks = tree.Root.Children
            .Select(BuildNode)
            .Where(bookmark => bookmark != null)
            .Select(bookmark => bookmark!)
            .ToList();
        if (preservedBookmarks != null) {
            bookmarks.RemoveAll(bookmark =>
                bookmark.PageNumber == null
                && string.Equals(bookmark.Title, PreservedBookmarksTitle, StringComparison.Ordinal));
            var preserved = preservedBookmarks.Where(bookmark => bookmark != null).ToList();
            if (preserved.Count != 0) {
                bookmarks.Add(new DjVuBookmark(PreservedBookmarksTitle, "", preserved));
            }
        }
        return bookmarks;
    }

    private static DjVuBookmark? BuildNode(ArchiveNode node) {
        if (node is ArchivePage page) {
            return new DjVuBookmark(
                page.EffectiveTitle,
                "#" + (page.PageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var folder = (ArchiveFolder)node;
        ArchivePage? first = FirstPage(folder);
        if (first == null) {
            return null;
        }
        return new DjVuBookmark(
            folder.EffectiveTitle,
            "#" + (first.PageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            folder.Children.Select(BuildNode).Where(bookmark => bookmark != null).Select(bookmark => bookmark!));
    }

    private static ArchivePage? FirstPage(ArchiveFolder folder) {
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchivePage page) {
                return page;
            }
            if (child is ArchiveFolder nested) {
                ArchivePage? nestedPage = FirstPage(nested);
                if (nestedPage != null) {
                    return nestedPage;
                }
            }
        }
        return null;
    }
}
