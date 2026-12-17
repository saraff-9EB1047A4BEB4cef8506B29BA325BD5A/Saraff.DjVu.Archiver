using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Import;

/// <summary>
/// Scans source files and folders for a planned import.
/// </summary>
public static class SourceScanner {

    /// <summary>
    /// Scans the request sources.
    /// </summary>
    public static ScanResult Scan(ImportRequest request) {
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (request.Sources.Count == 0 && request.LogicalSources.Count == 0) {
            throw new ArgumentException("At least one source is required.", nameof(request));
        }

        var files = new List<(string FullPath, string Root)>();
        var logicalFiles = new List<(string FullPath, string RelativePath)>();
        var skipped = new List<string>();

        foreach (string source in request.Sources) {
            string fullPath;
            try {
                fullPath = Path.GetFullPath(source);
            } catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException) {
                skipped.Add(source + ": invalid path");
                continue;
            }

            if (File.Exists(fullPath)) {
                if (IsReparsePoint(fullPath)) {
                    skipped.Add(fullPath + ": reparse point");
                    continue;
                }
                if (!request.Extensions.Contains(Path.GetExtension(fullPath))) {
                    skipped.Add(fullPath + ": unsupported extension");
                    continue;
                }
                files.Add((fullPath, Path.GetDirectoryName(fullPath) ?? Directory.GetCurrentDirectory()));
                continue;
            }

            if (Directory.Exists(fullPath)) {
                if (IsReparsePoint(fullPath)) {
                    skipped.Add(fullPath + ": reparse point");
                    continue;
                }
                ScanDirectory(fullPath, fullPath, request, files, skipped);
                continue;
            }

            skipped.Add(fullPath + ": not found");
        }

        foreach (ImportSource source in request.LogicalSources) {
            if (source == null) {
                continue;
            }
            string fullPath;
            try {
                fullPath = Path.GetFullPath(source.Path);
            } catch (Exception exception) when (exception is ArgumentException || exception is NotSupportedException) {
                skipped.Add(source.Path + ": invalid path");
                continue;
            }

            string? relative = NormalizeLogicalPath(source.RelativePath);
            if (relative == null) {
                skipped.Add(source.Path + ": invalid logical path");
                continue;
            }
            if (!File.Exists(fullPath)) {
                skipped.Add(fullPath + ": not found");
                continue;
            }
            if (IsReparsePoint(fullPath)) {
                skipped.Add(fullPath + ": reparse point");
                continue;
            }
            if (!request.Extensions.Contains(Path.GetExtension(fullPath))) {
                skipped.Add(fullPath + ": unsupported extension");
                continue;
            }
            logicalFiles.Add((fullPath, relative));
        }

        if (files.Count == 0 && logicalFiles.Count == 0) {
            throw new ImportPlanException("No supported image files were found.", skipped);
        }

        var result = new List<SourceFile>(files.Count + logicalFiles.Count);
        string commonRoot;
        string? rootName = null;
        if (files.Count != 0) {
            commonRoot = FindCommonRoot(files.ConvertAll(item => item.Root));
            if (request.IncludeRootFolder) {
                rootName = GetRootName(commonRoot);
            }
            foreach ((string fullPath, string _) in files) {
                string relative = Path.GetRelativePath(commonRoot, fullPath).Replace('\\', '/');
                result.Add(CreateSourceFile(fullPath, relative));
            }
            foreach ((string fullPath, string relative) in logicalFiles) {
                result.Add(CreateSourceFile(fullPath, relative));
            }
        } else {
            string[] prefix = FindCommonDirectoryPrefix(logicalFiles);
            commonRoot = string.Join("/", prefix);
            if (request.IncludeRootFolder) {
                rootName = prefix.Length == 0 ? "archive" : prefix[^1];
            }
            foreach ((string fullPath, string relative) in logicalFiles) {
                result.Add(CreateSourceFile(fullPath, StripLeadingSegments(relative, prefix.Length)));
            }
        }

        Comparison<SourceFile> comparison = request.SortOrder switch {
            ImportSortOrder.Date => (left, right) => {
                int byDate = left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc);
                return byDate != 0
                    ? byDate
                    : NaturalStringComparer.Instance.Compare(left.RelativePath, right.RelativePath);
            },
            ImportSortOrder.Size => (left, right) => {
                int bySize = left.Length.CompareTo(right.Length);
                return bySize != 0
                    ? bySize
                    : NaturalStringComparer.Instance.Compare(left.RelativePath, right.RelativePath);
            },
            _ => (left, right) => NaturalStringComparer.Instance.Compare(left.RelativePath, right.RelativePath),
        };
        result.Sort(comparison);
        return new ScanResult(result, skipped, commonRoot, rootName);
    }

    private static SourceFile CreateSourceFile(string fullPath, string relativePath) {
        var info = new FileInfo(fullPath);
        return new SourceFile(
            fullPath,
            relativePath,
            Path.GetFileName(fullPath),
            info.Length,
            new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero));
    }

    private static string GetRootName(string path) {
        string name = Path.GetFileName(
            path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrWhiteSpace(name) ? "archive" : name;
    }

    private static string? NormalizeLogicalPath(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return null;
        }
        string[] segments = path
            .Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(segment => segment == "." || segment == "..")) {
            return null;
        }
        return string.Join("/", segments);
    }

    private static string[] FindCommonDirectoryPrefix(
        IReadOnlyList<(string FullPath, string RelativePath)> files) {

        string[] first = SplitLogicalPath(files[0].RelativePath);
        string[] common = first[..^1];
        for (int index = 1; index < files.Count; index++) {
            string[] segments = SplitLogicalPath(files[index].RelativePath);
            int length = Math.Min(common.Length, segments.Length - 1);
            int match = 0;
            while (match < length && string.Equals(common[match], segments[match], StringComparison.Ordinal)) {
                match++;
            }
            Array.Resize(ref common, match);
        }
        return common;
    }

    private static string StripLeadingSegments(string relativePath, int count) {
        if (count <= 0) {
            return relativePath;
        }
        string[] segments = SplitLogicalPath(relativePath);
        return string.Join("/", segments.Skip(count));
    }

    private static string[] SplitLogicalPath(string path) {
        return path.Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static void ScanDirectory(
        string directory,
        string sourceRoot,
        ImportRequest request,
        List<(string FullPath, string Root)> files,
        List<string> skipped) {

        string[] entries;
        try {
            entries = Directory.EnumerateFiles(directory).ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is DirectoryNotFoundException) {
            skipped.Add(directory + ": " + exception.Message);
            return;
        }

        foreach (string file in entries) {
            if (IsReparsePoint(file)) {
                skipped.Add(file + ": reparse point");
                continue;
            }
            if (!request.Extensions.Contains(Path.GetExtension(file))) {
                continue;
            }
            files.Add((file, sourceRoot));
        }

        if (!request.Recursive) {
            return;
        }

        string[] folders;
        try {
            folders = Directory.EnumerateDirectories(directory).ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is DirectoryNotFoundException) {
            skipped.Add(directory + ": " + exception.Message);
            return;
        }

        foreach (string folder in folders) {
            if (IsReparsePoint(folder)) {
                skipped.Add(folder + ": reparse point");
                continue;
            }
            ScanDirectory(folder, sourceRoot, request, files, skipped);
        }
    }

    private static bool IsReparsePoint(string path) {
        try {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is FileNotFoundException
            || exception is DirectoryNotFoundException) {
            return false;
        }
    }

    private static string FindCommonRoot(IReadOnlyList<string> paths) {
        return FindCommonRoot(
            paths,
            Path.DirectorySeparatorChar,
            Path.AltDirectorySeparatorChar,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    internal static string FindCommonRoot(
        IReadOnlyList<string> paths,
        char directorySeparator,
        char altDirectorySeparator,
        StringComparison comparison) {

        if (paths == null) {
            throw new ArgumentNullException(nameof(paths));
        }
        if (paths.Count == 0) {
            throw new ArgumentException("At least one path is required.", nameof(paths));
        }

        (string Root, string[] Segments) first = SplitPath(paths[0], directorySeparator, altDirectorySeparator);
        string root = first.Root;
        string[] common = first.Segments;
        for (int i = 1; i < paths.Count; i++) {
            (string Root, string[] Segments) candidate = SplitPath(paths[i], directorySeparator, altDirectorySeparator);
            if (!string.Equals(root, candidate.Root, comparison)) {
                return root;
            }
            int length = Math.Min(common.Length, candidate.Segments.Length);
            int match = 0;
            while (match < length && string.Equals(common[match], candidate.Segments[match], comparison)) {
                match++;
            }
            Array.Resize(ref common, match);
        }

        return CombineRootAndSegments(root, common, directorySeparator);
    }

    private static (string Root, string[] Segments) SplitPath(
        string path,
        char directorySeparator,
        char altDirectorySeparator) {

        string normalized = altDirectorySeparator == directorySeparator || altDirectorySeparator == '\0'
            ? path
            : path.Replace(altDirectorySeparator, directorySeparator);

        if (directorySeparator == '\\') {
            if (normalized.Length >= 2 && char.IsLetter(normalized[0]) && normalized[1] == ':') {
                int rootLength = normalized.Length >= 3 && normalized[2] == directorySeparator ? 3 : 2;
                return (
                    normalized.Substring(0, rootLength),
                    normalized.Substring(rootLength).Split(directorySeparator, StringSplitOptions.RemoveEmptyEntries));
            }
            if (normalized.StartsWith("\\\\", StringComparison.Ordinal)) {
                string[] parts = normalized.Substring(2)
                    .Split(directorySeparator, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2) {
                    string uncRoot = "\\\\" + parts[0] + directorySeparator + parts[1] + directorySeparator;
                    return (
                        uncRoot,
                        parts.Skip(2).ToArray());
                }
            }
        }

        if (normalized.StartsWith(directorySeparator.ToString(), StringComparison.Ordinal)) {
            return (
                directorySeparator.ToString(),
                normalized.Split(directorySeparator, StringSplitOptions.RemoveEmptyEntries));
        }

        return (
            "",
            normalized.Split(directorySeparator, StringSplitOptions.RemoveEmptyEntries));
    }

    private static string CombineRootAndSegments(string root, string[] segments, char directorySeparator) {
        string joined = string.Join(directorySeparator, segments);
        if (root.Length == 0) {
            return joined;
        }
        if (joined.Length == 0) {
            return root;
        }
        return root[^1] == directorySeparator ? root + joined : root + directorySeparator + joined;
    }
}

/// <summary>
/// Describes the result of scanning sources.
/// </summary>
public sealed class ScanResult {

    /// <summary>
    /// Initializes a new scan result.
    /// </summary>
    public ScanResult(
        IReadOnlyList<SourceFile> files,
        IReadOnlyList<string> skipped,
        string commonRoot,
        string? rootName) {

        this.Files = files;
        this.Skipped = skipped;
        this.CommonRoot = commonRoot;
        this.RootName = rootName;
    }

    /// <summary>
    /// Gets the selected files.
    /// </summary>
    public IReadOnlyList<SourceFile> Files { get; }

    /// <summary>
    /// Gets the skipped paths and reasons.
    /// </summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>
    /// Gets the common root directory.
    /// </summary>
    public string CommonRoot { get; }

    /// <summary>
    /// Gets the optional root folder name.
    /// </summary>
    public string? RootName { get; }
}

/// <summary>
/// Represents an import planning failure.
/// </summary>
public sealed class ImportPlanException : Exception {

    /// <summary>
    /// Initializes a new import planning exception.
    /// </summary>
    public ImportPlanException(string message, IReadOnlyList<string>? details = null)
        : base(message) {
        this.Details = details ?? Array.Empty<string>();
    }

    /// <summary>
    /// Gets additional details.
    /// </summary>
    public IReadOnlyList<string> Details { get; }
}
