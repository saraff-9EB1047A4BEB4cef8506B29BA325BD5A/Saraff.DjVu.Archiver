using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Opens DjVu documents without caching indirect index files under the caller's path.
/// </summary>
public static class DocumentAccess {

    private static readonly Regex PageListRegex = new(
        @"^\s*(?<index>\d+)\s+\S+\s+\d+\s+(?<id>.+?)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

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
        string toggled = ToggleCase(fullPath);
        if (string.Equals(toggled, fullPath, StringComparison.Ordinal)) {
            return fullPath;
        }
        return PointsToSameFile(fullPath, toggled) ? toggled : fullPath;
    }

    /// <summary>
    /// Reads the ordered page identifiers of an indirect document.
    /// </summary>
    public static IReadOnlyList<string> GetIndirectPageIds(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string fullPath = Path.GetFullPath(path);
        string? tool = DjVuEnvironment.Probe().Tools
            .FirstOrDefault(item => item.Name == "djvused" && item.IsAvailable)?
            .Path;
        if (string.IsNullOrWhiteSpace(tool)) {
            return Array.Empty<string>();
        }
        try {
            var startInfo = new ProcessStartInfo(tool!) {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add(fullPath);
            startInfo.ArgumentList.Add("-e");
            startInfo.ArgumentList.Add("ls");
            using Process? process = Process.Start(startInfo);
            if (process == null) {
                return Array.Empty<string>();
            }
            string output = process.StandardOutput.ReadToEnd();
            process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0) {
                return Array.Empty<string>();
            }
            var pages = new SortedDictionary<int, string>();
            foreach (string line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)) {
                Match match = PageListRegex.Match(line);
                if (!match.Success
                    || !int.TryParse(match.Groups["index"].Value, out int index)
                    || index <= 0) {
                    continue;
                }
                pages[index] = match.Groups["id"].Value.Trim();
            }
            return pages.Values.ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is System.ComponentModel.Win32Exception) {
            return Array.Empty<string>();
        }
    }

    private static bool PointsToSameFile(string originalPath, string candidatePath) {
        if (!File.Exists(candidatePath)) {
            return false;
        }
        try {
            string? original = GetFinalPath(originalPath);
            string? candidate = GetFinalPath(candidatePath);
            return original != null
                && candidate != null
                && string.Equals(original, candidate, StringComparison.Ordinal);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is System.ComponentModel.Win32Exception) {
            return false;
        }
    }

    private static string? GetFinalPath(string path) {
        using SafeFileHandle handle = File.OpenHandle(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) {
            return null;
        }
        if (length >= buffer.Capacity) {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0) {
                return null;
            }
        }
        return buffer.ToString();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);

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
