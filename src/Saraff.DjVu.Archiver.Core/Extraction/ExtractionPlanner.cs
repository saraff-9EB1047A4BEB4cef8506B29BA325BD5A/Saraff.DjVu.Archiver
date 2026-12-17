using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Extraction;

/// <summary>
/// Builds a safe extraction plan from an archive tree.
/// </summary>
public static class ExtractionPlanner {

    /// <summary>
    /// Creates an extraction plan.
    /// </summary>
    public static ExtractionPlan Create(ExtractionRequest request) {
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        if (string.IsNullOrWhiteSpace(request.DestinationRoot)) {
            throw new ArgumentException("A destination root is required.", nameof(request));
        }
        request.Tree.RefreshPageIndices();

        IReadOnlyList<ArchivePage> pages = SelectPages(request);
        if (pages.Count == 0) {
            throw new ExtractionPlanException("The selection does not contain any pages.");
        }

        var items = new List<ExtractionItem>(pages.Count);
        var warnings = new List<string>();
        var used = new HashSet<string>(ArchivePathSanitizer.OutputPathComparer);

        bool skipAll = false;
        foreach (ArchivePage page in pages) {
            string sourcePath = request.RestoreOriginalPaths
                ? page.OriginalPath
                : page.Path;
            if (string.IsNullOrWhiteSpace(sourcePath)) {
                sourcePath = page.Name;
            }

            string relative = BuildRelativePath(request, page, sourcePath);
            string sanitized = ArchivePathSanitizer.SanitizeRelativePath(relative);
            bool wasSanitized = !string.Equals(relative, sanitized, StringComparison.Ordinal);
            string unique = ArchivePathSanitizer.MakeUniqueRelativePath(sanitized, used);
            string fullPath = ArchivePathSanitizer.ResolveUnderRoot(request.DestinationRoot, unique);
            bool skip = false;

            while (!string.IsNullOrWhiteSpace(request.SourceArchivePath)
                && ArchivePathSanitizer.AreSamePath(fullPath, request.SourceArchivePath)) {
                if (skipAll) {
                    used.Remove(unique);
                    warnings.Add(
                        $"The output file '{fullPath}' was skipped because it conflicts with the source archive.");
                    skip = true;
                    break;
                }
                if (request.ResolveConflict == null) {
                    throw new InvalidOperationException(
                        $"The extraction output path '{fullPath}' matches the source archive. "
                        + "Choose a different destination or output name.");
                }
                used.Remove(unique);
                ExtractionConflictResolution resolution = request.ResolveConflict(
                    new ExtractionConflict(unique, fullPath, IsSourceArchive: true));
                switch (resolution.Action) {
                    case ExtractionConflictAction.Cancel:
                        throw new OperationCanceledException("The extraction was canceled.");
                    case ExtractionConflictAction.Skip:
                    case ExtractionConflictAction.SkipAll:
                        if (resolution.Action == ExtractionConflictAction.SkipAll) {
                            skipAll = true;
                        }
                        warnings.Add(
                            $"The output file '{fullPath}' was skipped because it conflicts with the source archive.");
                        skip = true;
                        break;
                    case ExtractionConflictAction.Overwrite:
                    case ExtractionConflictAction.OverwriteAll:
                        throw new InvalidOperationException(
                            $"The extraction output path '{fullPath}' matches the source archive. "
                            + "Choose a different destination or output name.");
                    case ExtractionConflictAction.Rename:
                        if (string.IsNullOrWhiteSpace(resolution.RelativeOutputPath)) {
                            throw new InvalidOperationException(
                                "A new output name is required to resolve the conflict.");
                        }
                        string replacementRelative = ArchivePathSanitizer.SanitizeRelativePath(
                            resolution.RelativeOutputPath!.Replace('\\', '/'));
                        unique = ArchivePathSanitizer.MakeUniqueRelativePath(replacementRelative, used);
                        fullPath = ArchivePathSanitizer.ResolveUnderRoot(request.DestinationRoot, unique);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(resolution));
                }
                if (skip) {
                    break;
                }
            }
            if (skip) {
                continue;
            }
            if (!string.Equals(unique, sanitized, StringComparison.Ordinal)) {
                warnings.Add(
                    $"The output path '{sanitized}' was renamed to '{unique}' to avoid a collision.");
            }

            items.Add(new ExtractionItem(page, unique, fullPath, wasSanitized));
        }

        var directories = new List<string>();
        if (request.RestoreOriginalPaths && !request.Flat) {
            ArchiveFolder? scope = request.Tree.Root;
            if (request.PageIndices != null) {
                scope = null;
            } else if (!string.IsNullOrWhiteSpace(request.NodePath)) {
                scope = request.Tree.FindNode(request.NodePath!) as ArchiveFolder;
            }
            if (scope != null) {
                var usedDirectories = new HashSet<string>(ArchivePathSanitizer.OutputPathComparer);
                AddEmptyFolders(request, scope, directories, usedDirectories);
            }
        }

        return new ExtractionPlan(
            Path.GetFullPath(request.DestinationRoot),
            items,
            warnings,
            directories);
    }

    private static void AddEmptyFolders(
        ExtractionRequest request,
        ArchiveFolder folder,
        List<string> directories,
        HashSet<string> used) {

        foreach (ArchiveNode node in folder.Children) {
            if (node is not ArchiveFolder child) {
                continue;
            }
            if (!ContainsPages(child)) {
                string relative = request.StripRoot ? StripRootSegment(child.Path) : child.Path;
                string sanitized = ArchivePathSanitizer.SanitizeRelativePath(relative);
                string fullPath = ArchivePathSanitizer.ResolveUnderRoot(request.DestinationRoot, sanitized);
                if (used.Add(fullPath)) {
                    directories.Add(fullPath);
                }
            }
            AddEmptyFolders(request, child, directories, used);
        }
    }

    private static bool ContainsPages(ArchiveFolder folder) {
        foreach (ArchiveNode node in folder.Children) {
            if (node is ArchivePage) {
                return true;
            }
            if (node is ArchiveFolder child && ContainsPages(child)) {
                return true;
            }
        }
        return false;
    }

    private static string StripRootSegment(string path) {
        string[] segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 1 ? string.Join("/", segments.Skip(1)) : path;
    }

    private static IReadOnlyList<ArchivePage> SelectPages(ExtractionRequest request) {
        if (request.PageIndices != null) {
            var pages = new List<ArchivePage>(request.PageIndices.Count);
            var byIndex = request.Tree.EnumeratePages().ToDictionary(page => page.PageIndex);
            foreach (int index in request.PageIndices) {
                if (!byIndex.TryGetValue(index, out ArchivePage? page)) {
                    throw new ExtractionPlanException($"The page index {index} is outside the archive.");
                }
                pages.Add(page);
            }
            return pages;
        }

        if (!string.IsNullOrWhiteSpace(request.NodePath)) {
            ArchiveNode? node = request.Tree.FindNode(request.NodePath!);
            if (node == null) {
                throw new ExtractionPlanException(
                    $"The archive node '{request.NodePath}' was not found.");
            }
            return node switch {
                ArchivePage page => new[] { page },
                ArchiveFolder folder => request.Tree.EnumeratePages(folder).ToList(),
                _ => throw new ExtractionPlanException(
                    $"The archive node '{request.NodePath}' has an unsupported kind."),
            };
        }

        return request.Tree.EnumeratePages().ToList();
    }

    private static string BuildRelativePath(
        ExtractionRequest request,
        ArchivePage page,
        string sourcePath) {

        string relative = sourcePath.Replace('\\', '/');
        string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (request.StripRoot && segments.Length > 1) {
            relative = string.Join("/", segments.Skip(1));
            segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);
        }

        if (request.Flat) {
            return segments.Length == 0 ? page.Name : segments[^1];
        }

        if (!string.IsNullOrWhiteSpace(request.FileNamePattern)) {
            relative = ApplyPattern(request.FileNamePattern!, page, relative);
        }

        if (!string.IsNullOrWhiteSpace(request.OutputExtension)) {
            string extension = request.OutputExtension!;
            if (!extension.StartsWith(".", StringComparison.Ordinal)) {
                extension = "." + extension;
            }
            string originalExtension = Path.GetExtension(relative);
            if (request.KeepExtension
                && originalExtension.Length != 0
                && IsSameFormat(originalExtension, extension)) {
                string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
                string name = Path.GetFileNameWithoutExtension(relative);
                relative = string.IsNullOrEmpty(directory)
                    ? name + originalExtension
                    : directory + "/" + name + originalExtension;
            } else {
                string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
                string name = Path.GetFileNameWithoutExtension(relative);
                relative = string.IsNullOrEmpty(directory)
                    ? name + extension
                    : directory + "/" + name + extension;
            }
        }

        return relative;
    }

    private static bool IsSameFormat(string left, string right) {
        return string.Equals(NormalizeFormatExtension(left), NormalizeFormatExtension(right), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeFormatExtension(string extension) {
        string normalized = extension.TrimStart('.').ToLowerInvariant();
        return normalized switch {
            "jpeg" => "jpg",
            "tiff" => "tif",
            "djv" => "djvu",
            _ => normalized,
        };
    }

    private static string ApplyPattern(string pattern, ArchivePage page, string relative) {
        string extension = Path.GetExtension(relative);
        string name = Path.GetFileNameWithoutExtension(relative);
        string directory = Path.GetDirectoryName(relative)?.Replace('\\', '/') ?? "";
        string parent = page.Parent?.Name ?? "";

        return pattern
            .Replace("{name}", name, StringComparison.Ordinal)
            .Replace("{base}", name, StringComparison.Ordinal)
            .Replace("{ext}", extension.TrimStart('.'), StringComparison.Ordinal)
            .Replace("{page}", (page.PageIndex + 1).ToString("D4", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{index}", page.PageIndex.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
            .Replace("{path}", relative, StringComparison.Ordinal)
            .Replace("{dir}", directory, StringComparison.Ordinal)
            .Replace("{parent}", parent, StringComparison.Ordinal);
    }
}

/// <summary>
/// Represents an extraction planning failure.
/// </summary>
public sealed class ExtractionPlanException : Exception {

    /// <summary>
    /// Initializes a new extraction planning exception.
    /// </summary>
    public ExtractionPlanException(string message)
        : base(message) {
    }
}
