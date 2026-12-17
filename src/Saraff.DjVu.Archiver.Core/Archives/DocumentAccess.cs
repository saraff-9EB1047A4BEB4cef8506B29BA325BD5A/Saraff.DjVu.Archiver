using System;
using System.IO;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Opens DjVu documents without caching indirect index files under the caller's path.
/// </summary>
public static class DocumentAccess {

    /// <summary>
    /// Gets a path for reading a document that avoids stale handles left by DjVuLibre for indirect files.
    /// </summary>
    public static string GetReadPath(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string fullPath = Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows() || !IsIndirectDocument(fullPath)) {
            return fullPath;
        }
        return ToggleCase(fullPath);
    }

    /// <summary>
    /// Opens a document for reading, bypassing stale indirect-file handles on Windows.
    /// </summary>
    public static DjVuDocument Open(string path) {
        return DjVuDocument.Open(GetReadPath(path));
    }

    /// <summary>
    /// Determines whether a file is an indirect multi-page DjVu document.
    /// </summary>
    public static bool IsIndirectDocument(string path) {
        using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = DjVuReader.Create(stream, new DjVuReaderOptions());
        DjVuHeader header = reader.ReadHeader();
        if (!string.Equals(header.FormType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
            return false;
        }
        while (true) {
            DjVuChunk? chunk = reader.ReadChunk();
            if (chunk == null) {
                break;
            }
            if (chunk.IsForm) {
                if (string.Equals(chunk.FormType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)) {
                    return false;
                }
                reader.SkipForm();
                continue;
            }
            reader.ReadChunkData();
        }
        return true;
    }

    private static string ToggleCase(string path) {
        int nameStart = path.LastIndexOfAny(
            new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) + 1;
        for (int i = path.Length - 1; i >= nameStart; i--) {
            if (char.IsLetter(path[i])) {
                return ToggleAt(path, i);
            }
        }
        for (int i = path.Length - 1; i >= 0; i--) {
            if (char.IsLetter(path[i])) {
                return ToggleAt(path, i);
            }
        }
        return path;
    }

    private static string ToggleAt(string path, int index) {
        char toggled = char.IsUpper(path[index])
            ? char.ToLowerInvariant(path[index])
            : char.ToUpperInvariant(path[index]);
        return path.Substring(0, index) + toggled + path.Substring(index + 1);
    }
}
