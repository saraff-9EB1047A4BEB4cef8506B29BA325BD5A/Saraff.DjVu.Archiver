using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Import;

/// <summary>
/// Builds an archive tree and file plan from import sources.
/// </summary>
public static class ImportPlanner {

    /// <summary>
    /// Creates an import plan.
    /// </summary>
    public static ImportPlan Create(ImportRequest request) {
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (request.Mode != ImportMode.OneDocument) {
            throw new NotSupportedException(
                "Only the one-document import mode is implemented in the current milestone.");
        }

        ScanResult scan = SourceScanner.Scan(request);
        var tree = new ArchiveTree();
        ArchiveFolder container = tree.Root;
        if (request.IncludeRootFolder && !string.IsNullOrWhiteSpace(scan.RootName)) {
            container = tree.Root.AddFolder(scan.RootName!);
        }

        foreach (SourceFile file in scan.Files) {
            string[] segments = request.PreserveHierarchy
                ? file.RelativePath.Split('/', StringSplitOptions.RemoveEmptyEntries)
                : new[] { file.Name };
            if (segments.Length == 0) {
                continue;
            }

            ArchiveFolder folder = container;
            for (int i = 0; i < segments.Length - 1; i++) {
                folder = FindOrCreateFolder(folder, segments[i]);
            }

            string pageName = EnsureUniqueName(folder, segments[^1]);
            string originalPath = request.IncludeRootFolder && !string.IsNullOrWhiteSpace(scan.RootName)
                ? scan.RootName + "/" + file.RelativePath
                : file.RelativePath;
            ArchivePage page = folder.AddPage(pageName, originalPath);
            page.SourceSize = file.Length;
            page.SourceModifiedUtc = file.LastWriteTimeUtc;
        }

        SortTree(tree.Root);
        tree.RefreshPageIndices();
        tree.Validate(allowEmptyFolders: false);

        return new ImportPlan(
            request,
            tree,
            scan.Files,
            scan.Skipped,
            scan.RootName);
    }

    private static ArchiveFolder FindOrCreateFolder(ArchiveFolder parent, string name) {
        foreach (ArchiveNode child in parent.Children) {
            if (child is ArchiveFolder folder
                && string.Equals(folder.Name, name, StringComparison.Ordinal)) {
                return folder;
            }
        }
        return parent.AddFolder(name);
    }

    private static string EnsureUniqueName(ArchiveFolder folder, string name) {
        if (!HasName(folder, name)) {
            return name;
        }

        string baseName = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        int suffix = 2;
        while (true) {
            string candidate = baseName + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            if (!HasName(folder, candidate)) {
                return candidate;
            }
            suffix++;
        }
    }

    private static bool HasName(ArchiveFolder folder, string name) {
        return folder.Children.Any(child => string.Equals(child.Name, name, StringComparison.Ordinal));
    }

    private static void SortTree(ArchiveFolder folder) {
        folder.SortChildren();
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchiveFolder nested) {
                SortTree(nested);
            }
        }
    }
}
