using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the kind of a document outline target.
/// </summary>
public enum ArchiveOutlineTargetKind {
    None,
    Page,
    NamedPage,
    Url,
}

/// <summary>
/// Represents an outline (bookmark) node with its title and target.
/// </summary>
public sealed class ArchiveOutlineNode {

    /// <summary>
    /// Gets the stable identifier of the node when available.
    /// </summary>
    public string Id { get; init; } = "";

    /// <summary>
    /// Gets the archive tree path of the corresponding page or folder when available.
    /// </summary>
    public string? Path { get; init; }

    /// <summary>
    /// Gets the display title (heading) of the node.
    /// </summary>
    public string Title { get; init; } = "";

    /// <summary>
    /// Gets the raw bookmark target, for example <c>#1</c> or a URL.
    /// </summary>
    public string Target { get; init; } = "";

    /// <summary>
    /// Gets the parsed target kind.
    /// </summary>
    public ArchiveOutlineTargetKind TargetKind { get; init; }

    /// <summary>
    /// Gets the one-based page number for page targets.
    /// </summary>
    public int? PageNumber { get; init; }

    /// <summary>
    /// Gets the child outline nodes.
    /// </summary>
    public IReadOnlyList<ArchiveOutlineNode> Children { get; init; } =
        Array.Empty<ArchiveOutlineNode>();
}

/// <summary>
/// Describes the title of a page independently of its file name and path.
/// </summary>
public sealed record ArchivePageTitle(
    int PageIndex,
    string PagePath,
    string PageName,
    string Title);

/// <summary>
/// Public API for reading page titles and outline node headings.
/// </summary>
public static class ArchiveOutlineService {

    /// <summary>
    /// Reads the document outline.
    /// </summary>
    public static IReadOnlyList<ArchiveOutlineNode> Read(string archivePath) {
        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        IReadOnlyList<DjVuBookmark> bookmarks = info.OriginalBookmarks is { Count: > 0 }
            ? info.OriginalBookmarks!
            : ArchiveOutlineBuilder.Build(info.Tree, info.ExternalBookmarks);
        var pages = info.Tree.EnumeratePages().ToList();
        var namedPages = new Dictionary<string, ArchivePage>(StringComparer.Ordinal);
        if (info.IndirectPageIds != null) {
            for (int i = 0; i < info.IndirectPageIds.Count && i < pages.Count; i++) {
                if (!string.IsNullOrWhiteSpace(info.IndirectPageIds[i])) {
                    namedPages[info.IndirectPageIds[i]] = pages[i];
                }
            }
        }
        return bookmarks.Select(item => ConvertBookmark(item, info, pages, namedPages)).ToList();
    }

    /// <summary>
    /// Reads page titles, independent of page file names.
    /// </summary>
    public static IReadOnlyList<ArchivePageTitle> GetPageTitles(string archivePath) {
        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        var result = new List<ArchivePageTitle>();
        foreach (ArchivePage page in info.Tree.EnumeratePages()) {
            result.Add(new ArchivePageTitle(
                page.PageIndex,
                page.Path,
                page.Name,
                page.EffectiveTitle));
        }
        return result;
    }

    /// <summary>
    /// Reads page titles indexed by zero-based page index.
    /// </summary>
    public static IReadOnlyDictionary<int, string> GetPageTitleMap(string archivePath) {
        var result = new Dictionary<int, string>();
        foreach (ArchivePageTitle item in GetPageTitles(archivePath)) {
            result[item.PageIndex] = item.Title;
        }
        return result;
    }

    /// <summary>
    /// Gets the effective title of a page by its zero-based index.
    /// </summary>
    public static string? GetPageTitle(string archivePath, int pageIndex) {
        IReadOnlyList<ArchivePageTitle> titles = GetPageTitles(archivePath);
        return titles.FirstOrDefault(item => item.PageIndex == pageIndex)?.Title;
    }

    /// <summary>
    /// Gets the effective title of a page by its tree path.
    /// </summary>
    public static string? GetPageTitle(string archivePath, string pagePath) {
        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (pagePath == null) {
            throw new ArgumentNullException(nameof(pagePath));
        }
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        ArchivePage? page = info.Tree.FindPage(pagePath);
        return page?.EffectiveTitle;
    }

    /// <summary>
    /// Sets the display title of a page by its tree path without changing its path or file name.
    /// </summary>
    public static ArchiveEditResult SetPageTitle(
        string archivePath,
        string pagePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (string.IsNullOrWhiteSpace(pagePath)) {
            throw new ArgumentException("A page path is required.", nameof(pagePath));
        }
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        ArchivePage page = info.Tree.FindPage(pagePath)
            ?? throw new InvalidOperationException("The page was not found: " + pagePath);
        return ArchiveEditor.SetNodeTitle(
            archivePath,
            page.Path,
            title,
            options,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Sets the display title of a page by its zero-based index.
    /// </summary>
    public static ArchiveEditResult SetPageTitle(
        string archivePath,
        int pageIndex,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        ArchivePage page = info.Tree.EnumeratePages().ElementAtOrDefault(pageIndex)
            ?? throw new ArgumentOutOfRangeException(nameof(pageIndex));
        return ArchiveEditor.SetNodeTitle(
            archivePath,
            page.Path,
            title,
            options,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Sets the heading of a tree node (page or folder) independently of its file name.
    /// </summary>
    public static ArchiveEditResult SetNodeTitle(
        string archivePath,
        string nodePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (string.IsNullOrWhiteSpace(nodePath)) {
            throw new ArgumentException("An archive node path is required.", nameof(nodePath));
        }
        return ArchiveEditor.SetNodeTitle(
            archivePath,
            nodePath,
            title,
            options,
            cancellationToken,
            progress);
    }

    private static ArchiveOutlineNode ConvertBookmark(
        DjVuBookmark bookmark,
        ArchiveInfo info,
        IReadOnlyList<ArchivePage> pages,
        IReadOnlyDictionary<string, ArchivePage> namedPages) {

        string target = bookmark.Target ?? "";
        ArchiveOutlineTargetKind kind = ArchiveOutlineTargetKind.None;
        int? pageNumber = bookmark.PageNumber;
        ArchivePage? page = null;
        ArchiveNode? treeNode = null;
        if (!string.IsNullOrWhiteSpace(target)) {
            if (target[0] == '#' && target.Length > 1) {
                string reference = target.Substring(1);
                int fragment = reference.IndexOf('#');
                if (fragment >= 0) {
                    reference = reference.Substring(0, fragment);
                }
                if (int.TryParse(reference, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
                    && number > 0) {
                    kind = ArchiveOutlineTargetKind.Page;
                    pageNumber = number;
                    page = pages.ElementAtOrDefault(number - 1);
                    treeNode = page;
                } else {
                    kind = ArchiveOutlineTargetKind.NamedPage;
                    namedPages.TryGetValue(reference, out page);
                    if (page != null) {
                        pageNumber = page.PageIndex + 1;
                        treeNode = page;
                    }
                }
            } else {
                kind = ArchiveOutlineTargetKind.Url;
            }
        }
        if (treeNode == null) {
            treeNode = info.Tree.FindNode(bookmark.Title)
                ?? FindNodeByTitle(info.Tree.Root, bookmark.Title);
            if (page == null && treeNode is ArchivePage resolvedPage) {
                page = resolvedPage;
            }
        }
        string title = bookmark.Title ?? "";
        ArchiveNode? titleSource = treeNode ?? page;
        if (titleSource != null && !string.IsNullOrWhiteSpace(titleSource.Title)) {
            title = titleSource.EffectiveTitle;
        }
        string? path = page?.Path ?? treeNode?.Path;
        string id = !string.IsNullOrWhiteSpace(treeNode?.Id)
            ? treeNode!.Id!
            : !string.IsNullOrWhiteSpace(path)
                ? path!
                : (pageNumber.HasValue
                    ? "page:" + pageNumber.Value.ToString(CultureInfo.InvariantCulture)
                    : title);
        return new ArchiveOutlineNode {
            Id = id,
            Path = path,
            Title = title,
            Target = target,
            TargetKind = kind,
            PageNumber = pageNumber,
            Children = bookmark.Children
                .Select(child => ConvertBookmark(child, info, pages, namedPages))
                .ToList(),
        };
    }

    private static ArchiveNode? FindNodeByTitle(ArchiveFolder folder, string title) {
        if (string.IsNullOrWhiteSpace(title)) {
            return null;
        }
        foreach (ArchiveNode child in folder.Children) {
            if (string.Equals(child.EffectiveTitle, title, StringComparison.Ordinal)
                || string.Equals(child.Name, title, StringComparison.Ordinal)) {
                return child;
            }
            if (child is ArchiveFolder nested) {
                ArchiveNode? found = FindNodeByTitle(nested, title);
                if (found != null) {
                    return found;
                }
            }
        }
        return null;
    }
}
