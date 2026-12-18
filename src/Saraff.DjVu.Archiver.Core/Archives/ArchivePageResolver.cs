using System;
using System.Collections.Generic;
using System.Linq;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Resolves archive node paths into a deduplicated page list in tree order.
/// </summary>
public static class ArchivePageResolver {

    /// <summary>
    /// Resolves one or more archive node paths to pages.
    /// </summary>
    public static IReadOnlyList<ArchivePage> ResolvePages(
        ArchiveTree tree,
        IReadOnlyList<string> nodePaths,
        Func<string, Exception>? nodeNotFound = null,
        Func<string, Exception>? unsupportedNode = null) {

        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        if (nodePaths == null) {
            throw new ArgumentNullException(nameof(nodePaths));
        }
        tree.RefreshPageIndices();
        var selected = new HashSet<int>();
        foreach (string nodePath in nodePaths) {
            if (string.IsNullOrWhiteSpace(nodePath)) {
                throw (nodeNotFound ?? DefaultNotFound)(nodePath ?? "");
            }
            ArchiveNode? node = tree.FindNode(nodePath);
            if (node == null) {
                throw (nodeNotFound ?? DefaultNotFound)(nodePath);
            }
            switch (node) {
                case ArchivePage page:
                    selected.Add(page.PageIndex);
                    break;
                case ArchiveFolder folder:
                    foreach (ArchivePage page in tree.EnumeratePages(folder)) {
                        selected.Add(page.PageIndex);
                    }
                    break;
                default:
                    throw (unsupportedNode ?? DefaultUnsupported)(nodePath);
            }
        }
        return tree.EnumeratePages()
            .Where(page => selected.Contains(page.PageIndex))
            .ToArray();
    }

    private static Exception DefaultNotFound(string nodePath) {
        return new InvalidOperationException("The archive node '" + nodePath + "' was not found.");
    }

    private static Exception DefaultUnsupported(string nodePath) {
        return new InvalidOperationException(
            "The archive node '" + nodePath + "' has an unsupported kind.");
    }
}
