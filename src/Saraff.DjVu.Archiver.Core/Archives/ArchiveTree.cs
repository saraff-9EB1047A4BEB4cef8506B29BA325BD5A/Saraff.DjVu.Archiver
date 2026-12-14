using System;
using System.Collections.Generic;
using System.Linq;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Represents the internal folder/page tree of an archive.
/// </summary>
public sealed class ArchiveTree {

    /// <summary>
    /// Initializes an empty archive tree.
    /// </summary>
    public ArchiveTree() {
        this.Root = new ArchiveFolder();
    }

    /// <summary>
    /// Initializes an archive tree with the specified root folder.
    /// </summary>
    public ArchiveTree(ArchiveFolder root) {
        this.Root = root ?? throw new ArgumentNullException(nameof(root));
        if (root.Parent != null) {
            throw new ArgumentException("The root folder must not have a parent.", nameof(root));
        }
    }

    /// <summary>
    /// Gets the root folder.
    /// </summary>
    public ArchiveFolder Root { get; }

    /// <summary>
    /// Enumerates pages in depth-first order.
    /// </summary>
    public IEnumerable<ArchivePage> EnumeratePages() {
        return EnumeratePagesCore(this.Root);
    }

    /// <summary>
    /// Enumerates pages of a folder in depth-first order.
    /// </summary>
    public IEnumerable<ArchivePage> EnumeratePages(ArchiveFolder folder) {
        if (folder == null) {
            throw new ArgumentNullException(nameof(folder));
        }
        return EnumeratePagesCore(folder);
    }

    /// <summary>
    /// Assigns zero-based physical page indices in depth-first order.
    /// </summary>
    public IReadOnlyList<ArchivePage> RefreshPageIndices() {
        var pages = new List<ArchivePage>();
        int index = 0;
        foreach (ArchivePage page in EnumeratePages()) {
            page.PageIndex = index++;
            pages.Add(page);
        }
        return pages;
    }

    /// <summary>
    /// Finds a folder by its current archive path.
    /// </summary>
    public ArchiveFolder? FindFolder(string path) {
        string[] segments = SplitPath(path);
        ArchiveFolder current = this.Root;
        foreach (string segment in segments) {
            ArchiveNode? child = current.Children.FirstOrDefault(
                node => node.Kind == ArchiveNodeKind.Folder
                    && string.Equals(node.Name, segment, StringComparison.Ordinal));
            if (child is not ArchiveFolder folder) {
                return null;
            }
            current = folder;
        }
        return current;
    }

    /// <summary>
    /// Finds a page by its current archive path.
    /// </summary>
    public ArchivePage? FindPage(string path) {
        return this.FindNode(path) as ArchivePage;
    }

    /// <summary>
    /// Finds a node by its current archive path.
    /// </summary>
    public ArchiveNode? FindNode(string path) {
        string[] segments = SplitPath(path);
        if (segments.Length == 0) {
            return this.Root;
        }
        ArchiveFolder current = this.Root;
        for (int i = 0; i < segments.Length; i++) {
            ArchiveNode? child = current.Children.FirstOrDefault(
                node => string.Equals(node.Name, segments[i], StringComparison.Ordinal));
            if (child == null) {
                return null;
            }
            if (i == segments.Length - 1) {
                return child;
            }
            if (child is not ArchiveFolder folder) {
                return null;
            }
            current = folder;
        }
        return null;
    }

    /// <summary>
    /// Finds a page by its original relative path.
    /// </summary>
    public ArchivePage? FindPageByOriginalPath(string originalPath) {
        string normalized = ArchivePage.NormalizePath(originalPath);
        return this.EnumeratePages().FirstOrDefault(
            page => string.Equals(page.OriginalPath, normalized, StringComparison.Ordinal));
    }

    /// <summary>
    /// Validates the tree and page ordering.
    /// </summary>
    public void Validate(int? expectedPageCount = null, bool allowEmptyFolders = false) {
        var errors = new List<string>();
        if (!string.IsNullOrEmpty(this.Root.Name)) {
            errors.Add("The root folder must have an empty name.");
        }
        if (this.Root.Parent != null) {
            errors.Add("The root folder must not have a parent.");
        }

        int expectedIndex = 0;
        ValidateFolder(this.Root, allowEmptyFolders, errors, ref expectedIndex);

        if (expectedPageCount.HasValue && expectedIndex != expectedPageCount.Value) {
            errors.Add(
                $"The tree contains {expectedIndex} pages, but the document contains {expectedPageCount.Value}.");
        }

        if (errors.Count != 0) {
            throw new ArchiveValidationException(errors);
        }
    }

    /// <summary>
    /// Creates a flat tree with the specified number of pages.
    /// </summary>
    public static ArchiveTree CreateFlat(int pageCount) {
        if (pageCount < 0) {
            throw new ArgumentOutOfRangeException(nameof(pageCount));
        }
        var tree = new ArchiveTree();
        for (int i = 0; i < pageCount; i++) {
            tree.Root.AddPage("page-" + (i + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
        }
        tree.RefreshPageIndices();
        return tree;
    }

    private static IEnumerable<ArchivePage> EnumeratePagesCore(ArchiveFolder folder) {
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchivePage page) {
                yield return page;
            } else if (child is ArchiveFolder childFolder) {
                foreach (ArchivePage nested in EnumeratePagesCore(childFolder)) {
                    yield return nested;
                }
            }
        }
    }

    private static void ValidateFolder(
        ArchiveFolder folder,
        bool allowEmptyFolders,
        List<string> errors,
        ref int expectedIndex) {

        if (!folder.IsRoot && !allowEmptyFolders && folder.Children.Count == 0) {
            errors.Add($"The folder '{folder.Path}' is empty.");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (ArchiveNode child in folder.Children) {
            if (string.IsNullOrWhiteSpace(child.Name)) {
                errors.Add("A node has an empty name.");
            }
            if (child.Name == "." || child.Name == ".."
                || child.Name.IndexOf('/') >= 0 || child.Name.IndexOf('\\') >= 0) {
                errors.Add($"The node name '{child.Name}' is not valid.");
            }
            if (!names.Add(child.Name)) {
                errors.Add($"The folder '{folder.Path}' contains the duplicate name '{child.Name}'.");
            }
            if (child.Parent != folder) {
                errors.Add($"The node '{child.Name}' has an inconsistent parent.");
            }

            if (child is ArchivePage page) {
                if (page.PageIndex != expectedIndex) {
                    errors.Add(
                        $"The page '{page.Path}' has index {page.PageIndex}, expected {expectedIndex}.");
                }
                expectedIndex++;
            } else if (child is ArchiveFolder childFolder) {
                ValidateFolder(childFolder, allowEmptyFolders, errors, ref expectedIndex);
            } else {
                errors.Add($"The node '{child.Name}' has an unsupported kind.");
            }
        }
    }

    private static string[] SplitPath(string path) {
        if (string.IsNullOrWhiteSpace(path) || path == "/") {
            return Array.Empty<string>();
        }
        return path
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
    }
}
