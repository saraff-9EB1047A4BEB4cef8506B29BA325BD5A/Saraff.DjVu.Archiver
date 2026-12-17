using System;
using System.Collections.Generic;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

internal static class ArchiveBookmarkMapper {

    public static IReadOnlyDictionary<string, int>? CreateTargetPageMap(ArchiveInfo info) {
        if (info.IndirectPageIds == null || info.IndirectPageIds.Count == 0) {
            return null;
        }
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < info.IndirectPageIds.Count; i++) {
            string id = info.IndirectPageIds[i];
            if (!string.IsNullOrWhiteSpace(id)) {
                map[id] = i + 1;
            }
        }
        return map;
    }

    public static IReadOnlyDictionary<int, int> CreateIdentityPageMap(int pageCount) {
        var map = new Dictionary<int, int>(pageCount);
        for (int i = 0; i < pageCount; i++) {
            map[i + 1] = i + 1;
        }
        return map;
    }

    public static IReadOnlyList<DjVuBookmark> RemapBookmarks(
        IReadOnlyList<DjVuBookmark> bookmarks,
        IReadOnlyDictionary<int, int> pageMap,
        IReadOnlyDictionary<string, int>? targetPageMap) {

        var result = new List<DjVuBookmark>(bookmarks.Count);
        foreach (DjVuBookmark bookmark in bookmarks) {
            IReadOnlyList<DjVuBookmark> children = RemapBookmarks(
                bookmark.Children,
                pageMap,
                targetPageMap);
            int? targetPage = bookmark.PageNumber;
            if (!targetPage.HasValue
                && targetPageMap != null
                && TryGetIndirectTargetPage(bookmark.Target, targetPageMap, out int indirectPage)) {
                targetPage = indirectPage;
            }
            if (targetPage.HasValue) {
                if (!pageMap.TryGetValue(targetPage.Value, out int newPage)) {
                    continue;
                }
                result.Add(new DjVuBookmark(
                    bookmark.Title,
                    "#" + newPage.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    children));
            } else {
                result.Add(new DjVuBookmark(bookmark.Title, bookmark.Target, children));
            }
        }
        return result;
    }

    private static bool TryGetIndirectTargetPage(
        string? target,
        IReadOnlyDictionary<string, int> targetPageMap,
        out int page) {

        page = 0;
        if (string.IsNullOrWhiteSpace(target) || target![0] != '#') {
            return false;
        }
        string id = target.Substring(1);
        int fragment = id.IndexOf('#');
        if (fragment >= 0) {
            id = id.Substring(0, fragment);
        }
        return id.Length != 0 && targetPageMap.TryGetValue(id, out page);
    }
}
