using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Parses 1-based page selections such as "1-5, 8".
/// </summary>
public static class PageSelectionParser {

    public static IReadOnlyList<int>? Parse(string? value) {
        if (!TryParse(value, out IReadOnlyList<int>? pages, out string? error)) {
            throw new ArgumentException(error);
        }
        return pages;
    }

    public static bool TryParse(
        string? value,
        out IReadOnlyList<int>? pages,
        out string? error) {

        pages = null;
        error = null;
        if (string.IsNullOrWhiteSpace(value)
            || string.Equals(value!.Trim(), "all", StringComparison.OrdinalIgnoreCase)) {
            return true;
        }
        var result = new List<int>();
        foreach (string part in value.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
            string range = part.Trim();
            if (range.Length == 0) {
                continue;
            }
            int dash = range.IndexOf('-');
            if (dash > 0) {
                if (!int.TryParse(range.Substring(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out int start)
                    || !int.TryParse(range.Substring(dash + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int end)
                    || start <= 0
                    || end < start) {
                    error = "Некорректный диапазон страниц: " + part;
                    pages = null;
                    return false;
                }
                for (int page = start; page <= end; page++) {
                    result.Add(page - 1);
                }
            } else {
                if (!int.TryParse(range, NumberStyles.Integer, CultureInfo.InvariantCulture, out int page)
                    || page <= 0) {
                    error = "Некорректный номер страницы: " + part;
                    pages = null;
                    return false;
                }
                result.Add(page - 1);
            }
        }
        pages = result.Distinct().OrderBy(index => index).ToArray();
        return true;
    }

    public static string Format(IEnumerable<int> pageIndices) {
        if (pageIndices == null) {
            throw new ArgumentNullException(nameof(pageIndices));
        }
        int[] sorted = pageIndices.Distinct().OrderBy(index => index).ToArray();
        if (sorted.Length == 0) {
            return "";
        }
        var parts = new List<string>();
        int start = sorted[0];
        int previous = start;
        for (int i = 1; i <= sorted.Length; i++) {
            bool hasCurrent = i < sorted.Length;
            int current = hasCurrent ? sorted[i] : int.MinValue;
            if (hasCurrent && current == previous + 1) {
                previous = current;
                continue;
            }
            parts.Add(start == previous
                ? (start + 1).ToString(CultureInfo.InvariantCulture)
                : (start + 1).ToString(CultureInfo.InvariantCulture)
                    + "-"
                    + (previous + 1).ToString(CultureInfo.InvariantCulture));
            if (hasCurrent) {
                start = current;
                previous = current;
            }
        }
        return string.Join(", ", parts);
    }
}

/// <summary>
/// Resolves page indices, node paths, or the whole archive into physical page indices.
/// </summary>
public static class ArchivePageSelection {

    public static IReadOnlyList<int> Resolve(
        ArchiveTree tree,
        IReadOnlyList<int>? pageIndices = null,
        IReadOnlyList<string>? nodePaths = null,
        bool allPages = false) {

        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        if (pageIndices != null && nodePaths is { Count: > 0 }) {
            throw new ArgumentException("Нельзя одновременно указывать диапазон страниц и узлы архива.");
        }
        tree.RefreshPageIndices();
        IReadOnlyList<ArchivePage> pages = tree.EnumeratePages().ToArray();
        if (pageIndices != null) {
            var known = new HashSet<int>(pages.Select(page => page.PageIndex));
            foreach (int index in pageIndices) {
                if (!known.Contains(index)) {
                    throw new ArgumentOutOfRangeException(
                        nameof(pageIndices),
                        "Страница " + (index + 1).ToString(CultureInfo.InvariantCulture)
                            + " вне диапазона архива (всего "
                            + pages.Count.ToString(CultureInfo.InvariantCulture) + ").");
                }
            }
            return pageIndices.Distinct().OrderBy(index => index).ToArray();
        }
        if (nodePaths is { Count: > 0 }) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    nodePaths,
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .Distinct()
                .OrderBy(index => index)
                .ToArray();
        }
        if (allPages || pageIndices == null) {
            return pages.Select(page => page.PageIndex).ToArray();
        }
        return Array.Empty<int>();
    }
}
