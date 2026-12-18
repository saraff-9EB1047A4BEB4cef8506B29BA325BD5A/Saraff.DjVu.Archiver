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
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Opens DjVu documents without caching indirect index files under the caller's path.
/// </summary>
public static class DocumentAccess {

    private const int IndirectPageListTimeoutMilliseconds = 15000;

    private static long readPathSequence;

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
        AtomicFile.TryRestoreBackup(fullPath);
        if (!OperatingSystem.IsWindows()) {
            return fullPath;
        }
        long sequence = System.Threading.Interlocked.Increment(ref readPathSequence);
        string variant = BuildCaseVariant(fullPath, (ulong)sequence);
        if (string.Equals(variant, fullPath, StringComparison.Ordinal)) {
            return fullPath;
        }
        return PointsToSameFile(fullPath, variant) ? variant : fullPath;
    }

    private static string BuildCaseVariant(string path, ulong sequence) {
        var chars = path.ToCharArray();
        int separator = path.LastIndexOfAny(new[] { '\\', '/' }) + 1;
        var letters = new List<int>(chars.Length);
        for (int i = separator; i < chars.Length; i++) {
            if (char.IsLetter(chars[i])) {
                letters.Add(i);
            }
        }
        for (int i = 0; i < separator; i++) {
            if (char.IsLetter(chars[i])) {
                letters.Add(i);
            }
        }
        if (letters.Count == 0) {
            return path;
        }
        int bits = Math.Min(letters.Count, 16);
        ulong mask = (1UL << bits) - 1;
        ulong caseCode = sequence & mask;
        ulong dotCount = sequence >> bits;
        for (int i = 0; i < bits; i++) {
            if (((caseCode >> i) & 1UL) == 0) {
                continue;
            }
            int index = letters[i];
            chars[index] = char.IsUpper(chars[index])
                ? char.ToLowerInvariant(chars[index])
                : char.ToUpperInvariant(chars[index]);
        }
        string result = new string(chars);
        if (dotCount > 0) {
            int pathSeparator = result.LastIndexOfAny(new[] { '\\', '/' });
            if (pathSeparator > 0 && dotCount <= 100000) {
                var builder = new StringBuilder(result.Length + checked((int)dotCount) * 2);
                builder.Append(result, 0, pathSeparator);
                for (ulong i = 0; i < dotCount; i++) {
                    builder.Append('\\').Append('.');
                }
                builder.Append(result, pathSeparator, result.Length - pathSeparator);
                result = builder.ToString();
            }
        }
        return result;
    }

    /// <summary>
    /// Gets all component files referenced by an indirect document, including shared components.
    /// </summary>
    public static IReadOnlyList<string> GetIndirectDependencyPaths(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string fullPath = Path.GetFullPath(path);
        try {
            int pageCount;
            using (DjVuDocument document = Open(fullPath)) {
                if (!document.IsIndirect) {
                    return Array.Empty<string>();
                }
                pageCount = document.PageCount;
            }
            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            if (DjVuIndirectLayout.TryRead(fullPath, pageCount, out DjVuIndirectLayout? layout)
                && layout != null) {
                return layout.AllEntries
                    .Select(entry => entry.FilePath)
                    .Distinct(comparer)
                    .ToArray();
            }
            if (DjVuIndirectLayout.TryReadReferencedPaths(fullPath, out HashSet<string> referenced)) {
                return referenced
                    .Where(File.Exists)
                    .ToArray();
            }
            string directory = Path.GetDirectoryName(fullPath) ?? "";
            return GetIndirectPageIds(fullPath)
                .Select(name => Path.GetFullPath(Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar))))
                .Where(File.Exists)
                .ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is DjVuException) {
            return Array.Empty<string>();
        }
    }

    /// <summary>
    /// Gets the source archive path and all files that belong to it and must not be overwritten.
    /// </summary>
    public static IReadOnlyList<string> GetProtectedPaths(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var paths = new HashSet<string>(comparer) { Path.GetFullPath(path) };
        foreach (string dependency in GetIndirectDependencyPaths(path)) {
            paths.Add(Path.GetFullPath(dependency));
        }
        return paths.ToArray();
    }

    /// <summary>
    /// Reads the ordered page identifiers of an indirect document.
    /// </summary>
    public static IReadOnlyList<string> GetIndirectPageIds(string path) {
        return GetIndirectPageIds(path, out _);
    }

    /// <summary>
    /// Reads the ordered page identifiers of an indirect document and reports a failure reason.
    /// </summary>
    public static IReadOnlyList<string> GetIndirectPageIds(string path, out string? warning) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        warning = null;
        string fullPath = Path.GetFullPath(path);
        string? tool = DjVuEnvironment.Probe().Tools
            .FirstOrDefault(item => item.Name == "djvused" && item.IsAvailable)?
            .Path;
        if (string.IsNullOrWhiteSpace(tool)) {
            warning = "djvused не найден: не удалось определить идентификаторы страниц косвенного документа.";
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
                warning = "Не удалось запустить djvused для чтения списка страниц косвенного документа.";
                return Array.Empty<string>();
            }
            Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
            Task<string> errorTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(IndirectPageListTimeoutMilliseconds)) {
                try {
                    process.Kill(entireProcessTree: true);
                } catch (InvalidOperationException) {
                } catch (System.ComponentModel.Win32Exception) {
                }
                process.WaitForExit(5000);
                warning = "Истекло время ожидания djvused ("
                    + (IndirectPageListTimeoutMilliseconds / 1000).ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " с); список страниц косвенного документа не получен.";
                return Array.Empty<string>();
            }
            string output = outputTask.GetAwaiter().GetResult();
            string errorOutput = errorTask.GetAwaiter().GetResult();
            if (process.ExitCode != 0) {
                string detail = errorOutput.Trim();
                warning = "djvused завершился с кодом "
                    + process.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    + " при чтении списка страниц косвенного документа."
                    + (detail.Length == 0 ? "" : " " + detail);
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
            if (pages.Count == 0) {
                warning = "djvused не вернул идентификаторы страниц косвенного документа.";
                return Array.Empty<string>();
            }
            return pages.Values.ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is System.ComponentModel.Win32Exception) {
            warning = "Не удалось получить идентификаторы страниц косвенного документа: "
                + exception.Message;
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
    /// Opens a document for reading, bypassing stale indirect-file caches.
    /// </summary>
    public static DjVuDocument Open(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (OperatingSystem.IsWindows()) {
            return DjVuDocument.Open(GetReadPath(path));
        }
        string readPath = GetReadPath(path);
        if (IsIndirectDocument(readPath)) {
            string? aliasPath = TryCreateReadAlias(readPath);
            if (aliasPath != null) {
                try {
                    return DjVuDocument.Open(aliasPath);
                } finally {
                    TryDeleteFile(aliasPath);
                }
            }
        }
        return DjVuDocument.Open(
            new MemoryStream(File.ReadAllBytes(readPath), writable: false),
            new DjVuReaderOptions());
    }

    /// <summary>
    /// Runs an operation with a read path that avoids stale indirect-file caches.
    /// </summary>
    public static void WithReadPath(string path, Action<string> action) {
        if (action == null) {
            throw new ArgumentNullException(nameof(action));
        }
        WithReadPath(path, resolved => {
            action(resolved);
            return 0;
        });
    }

    /// <summary>
    /// Runs an operation with a read path that avoids stale indirect-file caches.
    /// </summary>
    public static T WithReadPath<T>(string path, Func<string, T> action) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (action == null) {
            throw new ArgumentNullException(nameof(action));
        }
        string readPath = GetReadPath(path);
        if (!OperatingSystem.IsWindows() && IsIndirectDocument(readPath)) {
            string? aliasPath = TryCreateReadAlias(readPath);
            if (aliasPath != null) {
                try {
                    return action(aliasPath);
                } finally {
                    TryDeleteFile(aliasPath);
                }
            }
        }
        return action(readPath);
    }

    private static string? TryCreateReadAlias(string fullPath) {
        string? directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory)) {
            return null;
        }
        string aliasPath = Path.Combine(
            directory,
            ".dvfolio-read-" + Guid.NewGuid().ToString("N") + Path.GetExtension(fullPath));
        try {
            File.Copy(fullPath, aliasPath, overwrite: false);
            return aliasPath;
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private static void TryDeleteFile(string path) {
        try {
            File.Delete(path);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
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

}
