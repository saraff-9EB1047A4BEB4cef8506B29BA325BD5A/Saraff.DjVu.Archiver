using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes an opened archive document.
/// </summary>
public sealed record ArchiveInfo(
    string Path,
    int PageCount,
    ArchiveTree Tree,
    IReadOnlyDictionary<string, string> Metadata,
    bool HasManifest,
    bool IsIndirect,
    IReadOnlyList<DjVuBookmark>? ExternalBookmarks = null,
    IReadOnlyList<string>? Warnings = null,
    IReadOnlyList<string>? IndirectPageIds = null,
    IReadOnlyList<DjVuBookmark>? OriginalBookmarks = null);

/// <summary>
/// Reads archive information from a DjVu document.
/// </summary>
public static class ArchiveInspector {

    /// <summary>
    /// Opens a document and reads its tree.
    /// </summary>
    public static ArchiveInfo Read(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }

        var warnings = new List<string>();
        int pageCount;
        IReadOnlyDictionary<string, string> metadata;
        bool isIndirect;
        IReadOnlyList<DjVuBookmark> bookmarks;
        ArchiveTree tree;
        bool hasManifest;
        IReadOnlyList<DjVuBookmark> external;
        using (DjVuDocument document = DocumentAccess.Open(path)) {
            pageCount = document.PageCount;
            try {
                metadata = document.GetDocumentMetadata();
            } catch (Exception) {
                metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            isIndirect = document.IsIndirect;
            try {
                bookmarks = document.GetBookmarks();
            } catch (Exception) {
                bookmarks = Array.Empty<DjVuBookmark>();
            }

            ArchiveTree? parsedTree = null;
            try {
                parsedTree = ArchiveManifestSerializer.TryReadFromMetadata(metadata, pageCount);
            } catch (Exception exception) when (
                exception is ArchiveManifestException
                || exception is ArchiveValidationException
                || exception is ArgumentException
                || exception is InvalidOperationException) {
                warnings.Add("The archive tree manifest could not be read: " + exception.Message);
            }
            hasManifest = parsedTree != null;
            bool usedPageMetadata = false;
            if (parsedTree == null) {
                parsedTree = BuildFromPageMetadata(document, bookmarks, pageCount);
                usedPageMetadata = parsedTree != null;
            }
            if (parsedTree == null) {
                parsedTree = BuildFromBookmarks(bookmarks, pageCount);
            }

            tree = parsedTree;
            tree.RefreshPageIndices();
            tree.Validate(pageCount, allowEmptyFolders: true);
            external = CollectExternalBookmarks(
                bookmarks,
                tree,
                includePageBookmarks: hasManifest || usedPageMetadata);
        }
        IReadOnlyList<string> indirectPageIds = Array.Empty<string>();
        if (isIndirect && bookmarks.Count != 0) {
            indirectPageIds = DocumentAccess.GetIndirectPageIds(path, out string? indirectWarning);
            if (!string.IsNullOrWhiteSpace(indirectWarning)) {
                warnings.Add(indirectWarning!);
            }
        }
        return new ArchiveInfo(
            Path.GetFullPath(path),
            pageCount,
            tree,
            metadata,
            hasManifest,
            isIndirect,
            external,
            warnings,
            indirectPageIds,
            bookmarks);
    }

    private static ArchiveTree? BuildFromPageMetadata(
        DjVuDocument document,
        IReadOnlyList<DjVuBookmark> bookmarks,
        int pageCount) {

        var titles = new Dictionary<int, string>();
        CollectTitles(bookmarks, titles);
        var paths = new List<string?>(pageCount);
        bool hasPaths = false;
        for (int i = 0; i < pageCount; i++) {
            string? path = null;
            try {
                if (document.GetPageMetadata(i).TryGetValue(
                    ArchiveManifestSerializer.PagePathMetadataKey,
                    out string? value)
                    && !string.IsNullOrWhiteSpace(value)) {
                    path = ArchivePage.NormalizePath(value!);
                }
            } catch (Exception exception) when (exception is not OutOfMemoryException) {
                path = null;
            }
            paths.Add(path);
            hasPaths |= path != null;
        }
        if (!hasPaths) {
            return null;
        }

        var entries = new List<(string[] Folders, string PageName, string SourcePath)>(pageCount);
        for (int i = 0; i < pageCount; i++) {
            string fallback = "page-" + (i + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            string title = titles.TryGetValue(i + 1, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value!
                : fallback;
            string sourcePath = paths[i] ?? title;
            string[] segments = sourcePath
                .Replace('\\', '/')
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0 || segments.Any(IsInvalidSegment)) {
                segments = new[] { SafeNodeName(title, fallback) };
            }

            var folders = new string[segments.Length - 1];
            for (int index = 0; index < folders.Length; index++) {
                folders[index] = SafeNodeName(segments[index], "_");
            }
            entries.Add((folders, SafeNodeName(segments[^1], fallback), sourcePath));
        }

        var tree = new ArchiveTree();
        var physicalPages = new List<ArchivePage>(pageCount);
        foreach (var entry in entries) {
            ArchiveFolder folder = tree.Root;
            foreach (string name in entry.Folders) {
                ArchiveFolder? existing = folder.Children.FirstOrDefault(
                    child => child is ArchiveFolder
                        && string.Equals(child.Name, name, StringComparison.Ordinal)) as ArchiveFolder;
                if (existing != null) {
                    folder = existing;
                    continue;
                }
                folder = folder.AddFolder(MakeUniqueName(folder, name));
            }

            string uniqueName = MakeUniqueName(folder, entry.PageName);
            ArchivePage page = folder.AddPage(uniqueName, entry.SourcePath);
            page.OriginalPath = ArchivePage.NormalizePath(entry.SourcePath);
            physicalPages.Add(page);
        }
        tree.RefreshPageIndices();
        if (PreservesPhysicalOrder(tree, physicalPages)) {
            return tree;
        }

        var flat = new ArchiveTree();
        foreach (var entry in entries) {
            ArchivePage page = flat.Root.AddPage(MakeUniqueName(flat.Root, entry.PageName), entry.SourcePath);
            page.OriginalPath = ArchivePage.NormalizePath(entry.SourcePath);
        }
        flat.RefreshPageIndices();
        return flat;
    }

    private static bool PreservesPhysicalOrder(ArchiveTree tree, IReadOnlyList<ArchivePage> physicalPages) {
        int index = 0;
        foreach (ArchivePage page in tree.EnumeratePages()) {
            if (index >= physicalPages.Count || !ReferenceEquals(page, physicalPages[index])) {
                return false;
            }
            index++;
        }
        return index == physicalPages.Count;
    }

    private static ArchiveTree BuildFromBookmarks(
        IReadOnlyList<DjVuBookmark> bookmarks,
        int pageCount) {

        var titles = new Dictionary<int, string>();
        CollectTitles(bookmarks, titles);
        var tree = new ArchiveTree();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < pageCount; i++) {
            string fallback = "page-" + (i + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            string title = titles.TryGetValue(i + 1, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value!
                : fallback;
            string name = SafeNodeName(title, fallback);
            string candidate = name;
            int suffix = 2;
            while (!used.Add(candidate)) {
                candidate = name + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
                suffix++;
            }
            ArchivePage page = tree.Root.AddPage(candidate);
            page.OriginalPath = candidate;
        }
        tree.RefreshPageIndices();
        return tree;
    }

    private static IReadOnlyList<DjVuBookmark> CollectExternalBookmarks(
        IReadOnlyList<DjVuBookmark> bookmarks,
        ArchiveTree tree,
        bool includePageBookmarks) {

        var generated = new HashSet<(string Title, string Target)>();
        CollectBookmarkKeys(ArchiveOutlineBuilder.Build(tree), generated);
        var result = new List<DjVuBookmark>();
        CollectExternalBookmarks(bookmarks, generated, includePageBookmarks, result);
        return result;
    }

    private static void CollectExternalBookmarks(
        IEnumerable<DjVuBookmark> bookmarks,
        HashSet<(string Title, string Target)> generated,
        bool includePageBookmarks,
        List<DjVuBookmark> result) {

        foreach (DjVuBookmark bookmark in bookmarks) {
            if (string.Equals(
                bookmark.Title,
                ArchiveOutlineBuilder.PreservedBookmarksTitle,
                StringComparison.Ordinal)
                && bookmark.PageNumber == null) {
                result.AddRange(bookmark.Children);
                continue;
            }

            var children = new List<DjVuBookmark>();
            CollectExternalBookmarks(bookmark.Children, generated, includePageBookmarks, children);
            bool represented = generated.Contains((bookmark.Title, bookmark.Target));
            if (represented || (!includePageBookmarks && bookmark.PageNumber.HasValue)) {
                result.AddRange(children);
            } else {
                result.Add(new DjVuBookmark(bookmark.Title, bookmark.Target, children));
            }
        }
    }

    private static void CollectBookmarkKeys(
        IEnumerable<DjVuBookmark> bookmarks,
        HashSet<(string Title, string Target)> keys) {

        foreach (DjVuBookmark bookmark in bookmarks) {
            keys.Add((bookmark.Title, bookmark.Target));
            CollectBookmarkKeys(bookmark.Children, keys);
        }
    }

    private static void CollectTitles(IEnumerable<DjVuBookmark> bookmarks, Dictionary<int, string> titles) {
        foreach (DjVuBookmark bookmark in bookmarks) {
            int? page = bookmark.PageNumber;
            if (page.HasValue && page.Value > 0 && !titles.ContainsKey(page.Value)) {
                titles[page.Value] = bookmark.Title;
            }
            CollectTitles(bookmark.Children, titles);
        }
    }

    private static string MakeUniqueName(ArchiveFolder folder, string name) {
        string candidate = name;
        int suffix = 2;
        while (folder.Children.Any(child => string.Equals(child.Name, candidate, StringComparison.Ordinal))) {
            candidate = name + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            suffix++;
        }
        return candidate;
    }

    private static string SafeNodeName(string value, string fallback) {
        string name = value.Replace('/', '_').Replace('\\', '_').Trim();
        if (name.Length == 0 || name == "." || name == "..") {
            return fallback;
        }
        return name;
    }

    private static bool IsInvalidSegment(string segment) {
        return string.IsNullOrWhiteSpace(segment) || segment == "." || segment == "..";
    }
}
