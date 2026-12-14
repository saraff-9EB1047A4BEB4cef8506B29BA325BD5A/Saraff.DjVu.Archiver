using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Saraff.DjVu.Archiver.Paths;

/// <summary>
/// Sanitizes archive paths before they are restored to the file system.
/// </summary>
public static class ArchivePathSanitizer {

    private const int MaxSegmentLength = 120;

    private static readonly char[] CrossPlatformInvalid = { '<', '>', ':', '"', '/', '\\', '|', '?', '*' };

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase) {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// Sanitizes one path segment.
    /// </summary>
    public static string SanitizeSegment(string segment) {
        if (segment == null) {
            throw new ArgumentNullException(nameof(segment));
        }
        if (segment.Length == 0) {
            return "_";
        }

        var builder = new StringBuilder(segment.Length);
        foreach (char character in segment) {
            if (character == '\0'
                || character < ' '
                || Array.IndexOf(CrossPlatformInvalid, character) >= 0
                || Array.IndexOf(Path.GetInvalidFileNameChars(), character) >= 0) {
                builder.Append('_');
            } else {
                builder.Append(character);
            }
        }

        string result = builder.ToString().Trim().TrimEnd('.');
        if (result.Length == 0) {
            result = "_";
        }
        if (result.Length > MaxSegmentLength) {
            string extension = Path.GetExtension(result);
            if (extension.Length >= MaxSegmentLength) {
                result = result.Substring(0, MaxSegmentLength);
            } else {
                int keep = Math.Max(1, MaxSegmentLength - extension.Length);
                result = result.Substring(0, Math.Min(result.Length, keep)) + extension;
                if (result.Length > MaxSegmentLength) {
                    result = result.Substring(0, MaxSegmentLength);
                }
            }
        }

        string baseName = Path.GetFileNameWithoutExtension(result).TrimEnd(' ', '.');
        if (ReservedNames.Contains(baseName)) {
            result = "_" + result;
        }
        return result;
    }

    /// <summary>
    /// Sanitizes a relative path and rejects traversal segments.
    /// </summary>
    public static string SanitizeRelativePath(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }

        string normalized = path.Replace('\\', '/');
        if (normalized.StartsWith("/", StringComparison.Ordinal)
            || normalized.StartsWith("//", StringComparison.Ordinal)
            || (normalized.Length >= 2 && normalized[1] == ':')) {
            throw new ArgumentException("The archive path must be relative.", nameof(path));
        }

        var segments = new List<string>();
        foreach (string segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries)) {
            if (segment == ".") {
                continue;
            }
            if (segment == "..") {
                throw new ArgumentException("The archive path must not contain '..'.", nameof(path));
            }
            segments.Add(SanitizeSegment(segment));
        }

        if (segments.Count == 0) {
            return "page";
        }
        return string.Join("/", segments);
    }

    /// <summary>
    /// Resolves a relative archive path under a destination root and prevents escape.
    /// </summary>
    public static string ResolveUnderRoot(string destinationRoot, string relativePath) {
        if (destinationRoot == null) {
            throw new ArgumentNullException(nameof(destinationRoot));
        }
        if (relativePath == null) {
            throw new ArgumentNullException(nameof(relativePath));
        }

        string root = Path.GetFullPath(destinationRoot);
        string combined = Path.GetFullPath(
            Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));

        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string prefix = trimmedRoot + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(prefix, comparison)) {
            throw new InvalidOperationException(
                $"The output path '{relativePath}' escapes the destination root.");
        }

        EnsureNoReparsePoints(root, combined, relativePath);
        return combined;
    }

    private static void EnsureNoReparsePoints(string root, string fullPath, string relativePath) {
        string belowRoot = fullPath.Substring(root.Length)
            .TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string current = root;
        foreach (string segment in belowRoot.Split(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
            StringSplitOptions.RemoveEmptyEntries)) {

            current = Path.Combine(current, segment);
            if (IsReparsePoint(current)) {
                throw new IOException(
                    $"The output path '{relativePath}' traverses the symbolic link '{current}'.");
            }
        }
    }

    private static bool IsReparsePoint(string path) {
        try {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) {
                return true;
            }
            return HasLinkTarget(path);
        } catch (FileNotFoundException) {
            return HasLinkTarget(path);
        } catch (DirectoryNotFoundException) {
            return HasLinkTarget(path);
        } catch (IOException exception) {
            throw new IOException(
                $"The output path '{path}' cannot be verified against symbolic links.", exception);
        } catch (UnauthorizedAccessException exception) {
            throw new IOException(
                $"The output path '{path}' cannot be verified against symbolic links.", exception);
        }
    }

    private static bool HasLinkTarget(string path) {
        try {
            return new FileInfo(path).LinkTarget != null
                || new DirectoryInfo(path).LinkTarget != null;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    /// <summary>
    /// Creates a unique relative path by adding a numeric suffix before the extension.
    /// </summary>
    public static string MakeUniqueRelativePath(string relativePath, ISet<string> usedPaths) {
        if (relativePath == null) {
            throw new ArgumentNullException(nameof(relativePath));
        }
        if (usedPaths == null) {
            throw new ArgumentNullException(nameof(usedPaths));
        }

        string candidate = relativePath;
        int suffix = 2;
        while (!usedPaths.Add(candidate)) {
            string directory = Path.GetDirectoryName(candidate)?.Replace('\\', '/') ?? "";
            string name = Path.GetFileNameWithoutExtension(candidate);
            string extension = Path.GetExtension(candidate);
            string next = name + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            candidate = string.IsNullOrEmpty(directory) ? next : directory + "/" + next;
            suffix++;
        }
        return candidate;
    }

    /// <summary>
    /// Determines whether two paths resolve to the same location on the current operating system.
    /// </summary>
    public static bool AreSamePath(string? path, string? otherPath) {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(otherPath)) {
            return false;
        }
        string left = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path!));
        string right = Path.TrimEndingDirectorySeparator(Path.GetFullPath(otherPath!));
        return OutputPathComparer.Equals(left, right);
    }

    /// <summary>
    /// Creates a comparer for output paths on the current operating system.
    /// </summary>
    public static StringComparer OutputPathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
}
