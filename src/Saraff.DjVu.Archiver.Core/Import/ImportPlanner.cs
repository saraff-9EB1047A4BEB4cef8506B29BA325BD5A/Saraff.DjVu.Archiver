using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Import;

/// <summary>
/// Builds an archive tree and file plan from import sources.
/// </summary>
public static class ImportPlanner {

    /// <summary>
    /// Creates a single-document import plan.
    /// </summary>
    public static ImportPlan Create(ImportRequest request) {
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (request.Mode != ImportMode.OneDocument) {
            throw new NotSupportedException(
                $"The '{request.Mode}' import mode produces multiple documents; "
                + "use ImportPlanner.CreateBatch instead.");
        }

        ScanResult scan = SourceScanner.Scan(request);
        return BuildOneDocumentPlan(request, scan);
    }

    /// <summary>
    /// Creates a plan that contains one or more archive documents.
    /// </summary>
    public static ImportBatchPlan CreateBatch(ImportRequest request) {
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }

        ScanResult scan = SourceScanner.Scan(request);
        if (request.Mode == ImportMode.OneDocument) {
            ImportPlan plan = BuildOneDocumentPlan(request, scan);
            string outputName = ArchivePathSanitizer.SanitizeSegment(
                string.IsNullOrWhiteSpace(scan.RootName) ? "archive" : scan.RootName!) + ".djvu";
            return new ImportBatchPlan(
                request,
                new[] { new ImportDocumentPlan(outputName, plan) },
                scan.Skipped,
                scan.RootName);
        }

        IReadOnlyList<ImportDocumentPlan> documents = request.Mode switch {
            ImportMode.PerFile => BuildPerFileDocuments(request, scan),
            ImportMode.Mirror => BuildMirrorDocuments(request, scan),
            ImportMode.PerFolder => BuildPerFolderDocuments(request, scan),
            _ => throw new NotSupportedException("Unsupported import mode: " + request.Mode),
        };
        return new ImportBatchPlan(request, documents, scan.Skipped, scan.RootName);
    }

    private static ImportPlan BuildOneDocumentPlan(ImportRequest request, ScanResult scan) {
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
            string originalPath = GetOriginalPath(request, scan.RootName, file);
            ArchivePage page = folder.AddPage(pageName, originalPath);
            page.SourceSize = file.Length;
            page.SourceModifiedUtc = file.LastWriteTimeUtc;
        }

        SortTree(tree.Root, request.SortOrder);
        tree.RefreshPageIndices();
        tree.Validate(allowEmptyFolders: false);

        return new ImportPlan(
            request,
            tree,
            scan.Files,
            scan.Skipped,
            scan.RootName);
    }

    private static IReadOnlyList<ImportDocumentPlan> BuildPerFileDocuments(
        ImportRequest request,
        ScanResult scan) {

        var used = new HashSet<string>(ArchivePathSanitizer.OutputPathComparer);
        var documents = new List<ImportDocumentPlan>(scan.Files.Count);
        foreach (SourceFile file in scan.Files) {
            string candidate = OutputNameForFile(file.Name);
            string relativePath = ArchivePathSanitizer.MakeUniqueRelativePath(candidate, used);
            documents.Add(BuildDocument(request, scan, new[] { file }, relativePath));
        }
        return documents;
    }

    private static IReadOnlyList<ImportDocumentPlan> BuildMirrorDocuments(
        ImportRequest request,
        ScanResult scan) {

        var comparer = ArchivePathSanitizer.OutputPathComparer;
        var usedFiles = new HashSet<string>(comparer);
        var usedDirectories = new HashSet<string>(comparer);
        var mappedDirectories = new Dictionary<string, string>(comparer);
        var documents = new List<ImportDocumentPlan>(scan.Files.Count);
        foreach (SourceFile file in scan.Files) {
            string[] segments = SplitRelativePath(file.RelativePath);
            string sourceDirectory = segments.Length > 1
                ? string.Join(
                    "/",
                    segments[..^1].Select(ArchivePathSanitizer.SanitizeSegment))
                : "";
            string directory = MapMirrorDirectory(
                sourceDirectory,
                mappedDirectories,
                usedFiles,
                usedDirectories);
            string fileName = OutputNameForFile(file.Name);
            string candidate = string.IsNullOrEmpty(directory)
                ? fileName
                : directory + "/" + fileName;
            string relativePath = MakeUniqueMirrorFilePath(
                candidate,
                usedFiles,
                usedDirectories);
            documents.Add(BuildDocument(request, scan, new[] { file }, relativePath));
        }
        return documents;
    }

    private static string MapMirrorDirectory(
        string sourceDirectory,
        Dictionary<string, string> mappedDirectories,
        HashSet<string> usedFiles,
        HashSet<string> usedDirectories) {

        if (sourceDirectory.Length == 0) {
            return "";
        }
        if (mappedDirectories.TryGetValue(sourceDirectory, out string? existing)) {
            return existing;
        }
        string mapped = "";
        foreach (string segment in SplitRelativePath(sourceDirectory)) {
            string candidateSegment = segment;
            int suffix = 2;
            string candidate = string.IsNullOrEmpty(mapped)
                ? candidateSegment
                : mapped + "/" + candidateSegment;
            while (usedFiles.Contains(candidate)) {
                candidateSegment = AddSuffix(segment, suffix++);
                candidate = string.IsNullOrEmpty(mapped)
                    ? candidateSegment
                    : mapped + "/" + candidateSegment;
            }
            mapped = candidate;
            AddDirectoryPrefixes(mapped, usedDirectories);
        }
        mappedDirectories[sourceDirectory] = mapped;
        return mapped;
    }

    private static string MakeUniqueMirrorFilePath(
        string candidate,
        HashSet<string> usedFiles,
        HashSet<string> usedDirectories) {

        string? directory = Path.GetDirectoryName(candidate)?.Replace('\\', '/') ?? "";
        string name = Path.GetFileNameWithoutExtension(candidate);
        string extension = Path.GetExtension(candidate);
        int suffix = 2;
        string current = candidate;
        while (usedFiles.Contains(current)
            || usedDirectories.Contains(current)
            || usedFiles.Any(item => IsDescendantPath(item, current))) {
            string next = name + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            current = string.IsNullOrEmpty(directory) ? next : directory + "/" + next;
            suffix++;
        }
        usedFiles.Add(current);
        AddDirectoryPrefixes(directory, usedDirectories);
        return current;
    }

    private static void AddDirectoryPrefixes(string directory, HashSet<string> usedDirectories) {
        if (string.IsNullOrEmpty(directory)) {
            return;
        }
        string[] segments = SplitRelativePath(directory);
        string current = "";
        foreach (string segment in segments) {
            current = string.IsNullOrEmpty(current) ? segment : current + "/" + segment;
            usedDirectories.Add(current);
        }
    }

    private static bool IsDescendantPath(string path, string ancestor) {
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return path.Length > ancestor.Length
            && path.StartsWith(ancestor, comparison)
            && string.Equals(path.Substring(ancestor.Length, 1), "/", StringComparison.Ordinal);
    }

    private static string AddSuffix(string name, int suffix) {
        string baseName = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        return baseName + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
    }

    private static IReadOnlyList<ImportDocumentPlan> BuildPerFolderDocuments(
        ImportRequest request,
        ScanResult scan) {

        var groups = new Dictionary<string, List<SourceFile>>(StringComparer.Ordinal);
        foreach (SourceFile file in scan.Files) {
            string[] segments = SplitRelativePath(file.RelativePath);
            string directory = segments.Length > 1
                ? string.Join("/", segments[..^1])
                : "";
            if (!groups.TryGetValue(directory, out List<SourceFile>? files)) {
                files = new List<SourceFile>();
                groups.Add(directory, files);
            }
            files.Add(file);
        }

        var used = new HashSet<string>(ArchivePathSanitizer.OutputPathComparer);
        string rootFolderName = ResolveRootFolderName(scan);
        var documents = new List<ImportDocumentPlan>(groups.Count);
        foreach (string directory in groups.Keys.OrderBy(path => path, NaturalStringComparer.Instance)) {
            string folderName;
            if (directory.Length == 0) {
                folderName = rootFolderName;
            } else {
                string[] segments = SplitRelativePath(directory);
                folderName = segments[^1];
            }
            string candidate = ArchivePathSanitizer.SanitizeSegment(folderName) + ".djvu";
            string relativePath = ArchivePathSanitizer.MakeUniqueRelativePath(candidate, used);
            documents.Add(BuildDocument(request, scan, groups[directory], relativePath));
        }
        return documents;
    }

    private static ImportDocumentPlan BuildDocument(
        ImportRequest request,
        ScanResult scan,
        IReadOnlyList<SourceFile> files,
        string relativeOutputPath) {

        ImportRequest documentRequest = CloneDocumentRequest(request);
        var tree = new ArchiveTree();
        var plannedFiles = new List<SourceFile>(files.Count);
        foreach (SourceFile file in files) {
            string originalPath = ArchivePage.NormalizePath(
                GetOriginalPath(request, scan.RootName, file));
            string pageName = EnsureUniqueName(tree.Root, file.Name);
            ArchivePage page = tree.Root.AddPage(pageName, originalPath);
            page.SourceSize = file.Length;
            page.SourceModifiedUtc = file.LastWriteTimeUtc;
            plannedFiles.Add(file with { RelativePath = originalPath });
        }

        tree.RefreshPageIndices();
        tree.Validate(allowEmptyFolders: false);
        return new ImportDocumentPlan(
            relativeOutputPath,
            new ImportPlan(
                documentRequest,
                tree,
                plannedFiles,
                scan.Skipped,
                null));
    }

    private static ImportRequest CloneDocumentRequest(ImportRequest request) {
        var copy = new ImportRequest {
            Mode = ImportMode.OneDocument,
            Recursive = request.Recursive,
            IncludeRootFolder = false,
            PreserveHierarchy = false,
            SortOrder = request.SortOrder,
            NoReencode = request.NoReencode,
        };
        foreach (string source in request.Sources) {
            copy.Sources.Add(source);
        }
        foreach (ImportSource source in request.LogicalSources) {
            copy.LogicalSources.Add(source);
        }
        copy.Extensions.Clear();
        foreach (string extension in request.Extensions) {
            copy.Extensions.Add(extension);
        }
        return copy;
    }

    private static string GetOriginalPath(
        ImportRequest request,
        string? rootName,
        SourceFile file) {

        return request.IncludeRootFolder && !string.IsNullOrWhiteSpace(rootName)
            ? rootName + "/" + file.RelativePath
            : file.RelativePath;
    }

    private static string OutputNameForFile(string fileName) {
        string baseName = Path.GetFileNameWithoutExtension(fileName);
        if (string.IsNullOrWhiteSpace(baseName)) {
            baseName = "page";
        }
        return ArchivePathSanitizer.SanitizeSegment(baseName) + ".djvu";
    }

    private static string ResolveRootFolderName(ScanResult scan) {
        if (!string.IsNullOrWhiteSpace(scan.RootName)) {
            return scan.RootName!;
        }
        string trimmed = scan.CommonRoot.TrimEnd('/', '\\');
        string normalized = trimmed.Replace('\\', '/');
        int slash = normalized.LastIndexOf('/');
        string name = slash >= 0 ? normalized[(slash + 1)..] : normalized;
        if (name.EndsWith(":", StringComparison.Ordinal)) {
            name = "";
        }
        return string.IsNullOrWhiteSpace(name) ? "archive" : name;
    }

    private static string[] SplitRelativePath(string path) {
        return path.Split('/', StringSplitOptions.RemoveEmptyEntries);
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

    private static void SortTree(ArchiveFolder folder, ImportSortOrder sortOrder) {
        if (sortOrder == ImportSortOrder.Natural) {
            folder.SortChildren();
        } else {
            var children = folder.Children.ToList();
            children.Sort((left, right) => {
                int kind = left.Kind.CompareTo(right.Kind);
                if (kind != 0) {
                    return kind;
                }
                if (left is ArchivePage leftPage && right is ArchivePage rightPage) {
                    int primary = sortOrder switch {
                        ImportSortOrder.Date => CompareNullable(
                            leftPage.SourceModifiedUtc,
                            rightPage.SourceModifiedUtc),
                        ImportSortOrder.Size => CompareNullable(
                            leftPage.SourceSize,
                            rightPage.SourceSize),
                        _ => 0,
                    };
                    if (primary != 0) {
                        return primary;
                    }
                }
                return NaturalStringComparer.Instance.Compare(left.Name, right.Name);
            });
            foreach (ArchiveNode child in children) {
                folder.Remove(child);
            }
            foreach (ArchiveNode child in children) {
                folder.Add(child);
            }
        }
        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchiveFolder nested) {
                SortTree(nested, sortOrder);
            }
        }
    }

    private static int CompareNullable<T>(T? left, T? right)
        where T : struct, IComparable<T> {
        if (left.HasValue && right.HasValue) {
            return left.Value.CompareTo(right.Value);
        }
        if (left.HasValue) {
            return -1;
        }
        return right.HasValue ? 1 : 0;
    }
}
