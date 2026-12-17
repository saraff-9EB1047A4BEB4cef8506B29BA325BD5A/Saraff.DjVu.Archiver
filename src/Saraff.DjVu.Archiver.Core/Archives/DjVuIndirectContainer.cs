using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Archives;

internal sealed record DjVuIndirectEntry(
    string Name,
    string FilePath,
    int StoredSize,
    int ActualSize);

internal sealed class DjVuIndirectLayout {

    private const int MaxComponentSize = 0xFFFFFF;

    private DjVuIndirectLayout(
        string mainPath,
        byte[] dirmData,
        byte[]? navmData,
        IReadOnlyList<DjVuIndirectEntry> entries) {

        this.MainPath = mainPath;
        this.Directory = Path.GetDirectoryName(mainPath) ?? "";
        this.DirmData = dirmData;
        this.NavmData = navmData;
        this.Entries = entries;
    }

    public string MainPath { get; }

    public string Directory { get; }

    public byte[] DirmData { get; }

    public byte[]? NavmData { get; }

    public IReadOnlyList<DjVuIndirectEntry> Entries { get; }

    public int PageCount => this.Entries.Count;

    public static bool TryRead(
        string path,
        int expectedPageCount,
        out DjVuIndirectLayout? layout) {

        layout = null;
        try {
            string mainPath = Path.GetFullPath(path);
            using (var stream = new FileStream(
                mainPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete)) {
                using var reader = DjVuReader.Create(stream, new DjVuReaderOptions());
                DjVuHeader header = reader.ReadHeader();
                if (!string.Equals(header.FormType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
                    return false;
                }
                byte[]? dirmData = null;
                byte[]? navmData = null;
                while (true) {
                    DjVuChunk? chunk = reader.ReadChunk();
                    if (chunk == null) {
                        break;
                    }
                    if (chunk.IsForm) {
                        return false;
                    }
                    byte[] data = reader.ReadChunkData();
                    if (string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                        if (dirmData != null) {
                            return false;
                        }
                        dirmData = data;
                    } else if (string.Equals(chunk.Id, DjVuChunkIds.Navm, StringComparison.Ordinal)) {
                        if (navmData != null) {
                            return false;
                        }
                        navmData = data;
                    } else {
                        return false;
                    }
                }
                if (dirmData == null) {
                    return false;
                }
                if (!DjVuShim.TryReadDirmHeader(dirmData, out bool bundled, out int count)
                    || bundled
                    || count != expectedPageCount
                    || expectedPageCount <= 0) {
                    return false;
                }
                if (!DjVuShim.TryDecodeDirm(dirmData, out IReadOnlyList<DjVuDirmEntry> decoded, out _)
                    || decoded.Count != expectedPageCount) {
                    return false;
                }
                string directory = Path.GetDirectoryName(mainPath) ?? "";
                var entries = new List<DjVuIndirectEntry>(expectedPageCount);
                foreach (DjVuDirmEntry item in decoded) {
                    if (item.Type != 1 || item.Size < 0) {
                        return false;
                    }
                    if (!TryResolveRelativePath(
                        directory,
                        item.Name,
                        mainPath,
                        out string filePath)) {
                        return false;
                    }
                    if (!TryReadPageFileInfo(filePath, out int actualSize)) {
                        return false;
                    }
                    entries.Add(new DjVuIndirectEntry(
                        item.Name,
                        filePath,
                        item.Size,
                        actualSize));
                }
                layout = new DjVuIndirectLayout(mainPath, dirmData, navmData, entries);
                return true;
            }
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    public byte[] ReadStandalonePage(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= this.Entries.Count) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
        string path = this.Entries[pageIndex].FilePath;
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > int.MaxValue) {
            throw new IOException("The page file is too large: " + path);
        }
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes, 0, bytes.Length);
        return bytes;
    }

    public bool TryResolveRelativePath(string name, out string filePath) {
        return TryResolveRelativePath(this.Directory, name, this.MainPath, out filePath);
    }

    public string ChooseFreshPrefix(int pageCount, out bool success) {
        success = false;
        string baseName = Path.GetFileNameWithoutExtension(this.MainPath);
        if (string.IsNullOrWhiteSpace(baseName)
            || baseName.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0) {
            baseName = "pages";
        }
        var candidates = new List<string> {
            baseName + "-page-",
            baseName + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + "-page-",
        };
        foreach (string candidate in candidates) {
            bool collision = false;
            for (int i = 0; i < pageCount; i++) {
                string name = candidate + (i + 1).ToString("D4", CultureInfo.InvariantCulture) + ".djvu";
                if (!this.TryResolveRelativePath(name, out string target)
                    || string.Equals(
                        target,
                        this.MainPath,
                        OperatingSystem.IsWindows()
                            ? StringComparison.OrdinalIgnoreCase
                            : StringComparison.Ordinal)) {
                    collision = true;
                    break;
                }
                if (File.Exists(target)) {
                    collision = true;
                    break;
                }
            }
            if (!collision) {
                success = true;
                return candidate;
            }
        }
        return "";
    }

    public static bool TryReadReferencedPaths(string path, out HashSet<string> references) {
        references = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        try {
            string mainPath = Path.GetFullPath(path);
            using var stream = new FileStream(
                mainPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = DjVuReader.Create(stream, new DjVuReaderOptions());
            DjVuHeader header = reader.ReadHeader();
            if (!string.Equals(header.FormType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
                return false;
            }
            byte[]? dirmData = null;
            while (true) {
                DjVuChunk? chunk = reader.ReadChunk();
                if (chunk == null) {
                    break;
                }
                if (chunk.IsForm) {
                    reader.SkipForm();
                    return false;
                }
                byte[] data = reader.ReadChunkData();
                if (string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                    if (dirmData != null) {
                        return false;
                    }
                    dirmData = data;
                }
            }
            if (dirmData == null
                || !DjVuShim.TryReadDirmHeader(dirmData, out bool bundled, out int count)
                || bundled
                || count <= 0
                || !DjVuShim.TryDecodeDirm(dirmData, out IReadOnlyList<DjVuDirmEntry> entries, out _)
                || entries.Count != count) {
                return false;
            }
            string directory = Path.GetDirectoryName(mainPath) ?? "";
            foreach (DjVuDirmEntry item in entries) {
                if (item.Type != 1 || !TryResolveRelativePath(directory, item.Name, mainPath, out string filePath)) {
                    continue;
                }
                references.Add(filePath);
            }
            return true;
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    public static byte[] BuildMain(byte[] dirmData, byte[]? navmData) {
        if (dirmData == null) {
            throw new ArgumentNullException(nameof(dirmData));
        }
        long total = 16 + ChunkLength(dirmData.Length);
        if (navmData != null) {
            total += ChunkLength(navmData.Length);
        }
        using var stream = new MemoryStream(checked((int)total));
        stream.Write(new byte[] { 0x41, 0x54, 0x26, 0x54 });
        WriteTag(stream, "FORM");
        WriteUInt32BigEndian(stream, (uint)(total - 12));
        WriteTag(stream, "DJVM");
        WriteChunk(stream, DjVuChunkIds.Dirm, dirmData);
        if (navmData != null) {
            WriteChunk(stream, DjVuChunkIds.Navm, navmData);
        }
        return stream.ToArray();
    }

    private static void WriteChunk(Stream stream, string id, byte[] data) {
        WriteTag(stream, id);
        WriteUInt32BigEndian(stream, (uint)data.Length);
        stream.Write(data, 0, data.Length);
        if ((data.Length & 1) != 0) {
            stream.WriteByte(0);
        }
    }

    private static void WriteTag(Stream stream, string tag) {
        for (int i = 0; i < 4; i++) {
            stream.WriteByte((byte)tag[i]);
        }
    }

    private static void WriteUInt32BigEndian(Stream stream, uint value) {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static long ChunkLength(long dataLength) {
        return 8 + dataLength + (dataLength & 1);
    }

    private static bool TryResolveRelativePath(
        string directory,
        string name,
        string mainPath,
        out string filePath) {

        filePath = "";
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name)) {
            return false;
        }
        string normalized = name.Replace('\\', '/');
        foreach (string segment in normalized.Split('/')) {
            if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..") {
                return false;
            }
        }
        string fullDirectory = Path.GetFullPath(directory);
        string combined = Path.GetFullPath(
            Path.Combine(fullDirectory, normalized.Replace('/', Path.DirectorySeparatorChar)));
        string relative = Path.GetRelativePath(fullDirectory, combined);
        if (relative.StartsWith("..", StringComparison.Ordinal)
            || Path.IsPathRooted(relative)
            || relative == "..") {
            return false;
        }
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(combined, mainPath, comparison)) {
            return false;
        }
        filePath = combined;
        return true;
    }

    private static bool TryReadPageFileInfo(string path, out int size) {
        size = 0;
        if (!File.Exists(path)) {
            return false;
        }
        try {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            long length = stream.Length;
            if (length < 16 || (length & 1) != 0 || length > MaxComponentSize + 4L) {
                return false;
            }
            var header = new byte[16];
            if (stream.Read(header, 0, header.Length) != header.Length) {
                return false;
            }
            if (!DjVuPageFileHeader.TryValidate(header, (int)length, out int nestedSize)) {
                return false;
            }
            size = nestedSize;
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    internal static class DjVuPageFileHeader {

        public static bool TryValidate(byte[] header, int totalLength, out int nestedSize) {
            nestedSize = totalLength - 4;
            if (header.Length < 16 || totalLength < 16 || (totalLength & 1) != 0) {
                return false;
            }
            if (header[0] != 0x41
                || header[1] != 0x54
                || header[2] != 0x26
                || header[3] != 0x54
                || header[4] != (byte)'F'
                || header[5] != (byte)'O'
                || header[6] != (byte)'R'
                || header[7] != (byte)'M'
                || header[12] != (byte)'D'
                || header[13] != (byte)'J'
                || header[14] != (byte)'V'
                || header[15] != (byte)'U') {
                return false;
            }
            if (nestedSize > MaxComponentSize) {
                return false;
            }
            uint declared = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8, 4));
            return declared >= 4
                && 8L + declared <= nestedSize
                && nestedSize - (8L + declared) <= 1;
        }
    }
}

internal static class DjVuIndirectUpdater {

    public static bool TryReplacePages(
        DjVuIndirectLayout layout,
        IReadOnlyDictionary<int, byte[]> updatedPages,
        Func<IReadOnlyList<string>, byte[]?> buildOutline,
        CancellationToken cancellationToken) {

        if (layout == null) {
            throw new ArgumentNullException(nameof(layout));
        }
        if (updatedPages == null) {
            throw new ArgumentNullException(nameof(updatedPages));
        }
        var pages = new byte[layout.PageCount][];
        for (int i = 0; i < pages.Length; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            if (updatedPages.TryGetValue(i, out byte[]? updated)) {
                if (updated == null
                    || !DjVuIndirectLayout.DjVuPageFileHeader.TryValidate(
                        updated,
                        updated.Length,
                        out _)) {
                    return false;
                }
                pages[i] = updated;
            } else {
                try {
                    pages[i] = layout.ReadStandalonePage(i);
                } catch (IOException) {
                    return false;
                } catch (UnauthorizedAccessException) {
                    return false;
                }
            }
        }
        return TryWriteFresh(layout, pages, buildOutline, cancellationToken, pageWritten: null);
    }

    public static bool TryWriteFresh(
        DjVuIndirectLayout layout,
        IReadOnlyList<byte[]> orderedPages,
        Func<IReadOnlyList<string>, byte[]?> buildOutline,
        CancellationToken cancellationToken,
        Action<int>? pageWritten) {

        if (layout == null) {
            throw new ArgumentNullException(nameof(layout));
        }
        if (orderedPages == null || orderedPages.Count == 0) {
            return false;
        }
        if (buildOutline == null) {
            throw new ArgumentNullException(nameof(buildOutline));
        }
        int pageCount = orderedPages.Count;
        var sizes = new int[pageCount];
        for (int i = 0; i < pageCount; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            byte[]? page = orderedPages[i];
            if (page == null
                || !DjVuIndirectLayout.DjVuPageFileHeader.TryValidate(
                    page,
                    page.Length,
                    out int nestedSize)) {
                return false;
            }
            sizes[i] = nestedSize;
        }
        string prefix = layout.ChooseFreshPrefix(pageCount, out bool prefixOk);
        if (!prefixOk || string.IsNullOrEmpty(prefix)) {
            return false;
        }
        var names = new string[pageCount];
        var paths = new string[pageCount];
        for (int i = 0; i < pageCount; i++) {
            names[i] = prefix
                + (i + 1).ToString("D4", CultureInfo.InvariantCulture)
                + ".djvu";
            if (!layout.TryResolveRelativePath(names[i], out string targetPath)) {
                return false;
            }
            paths[i] = targetPath;
        }
        byte[]? navmData = buildOutline(names);
        if (!DjVuShim.TryEncodeDirm(
            sizes,
            bundled: false,
            prefix,
            out byte[] dirmData,
            out _)
            || !DjVuShim.TryReadDirmHeader(dirmData, out bool bundled, out int count)
            || bundled
            || count != pageCount) {
            return false;
        }
        byte[] main = DjVuIndirectLayout.BuildMain(dirmData, navmData);
        var created = new List<string>(pageCount);
        try {
            for (int i = 0; i < pageCount; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                string staged = StagedFile.WriteBeside(paths[i], orderedPages[i]);
                try {
                    File.Move(staged, paths[i]);
                } catch {
                    StagedFile.TryDelete(staged);
                    throw;
                }
                created.Add(paths[i]);
                pageWritten?.Invoke(i);
            }
            AtomicFile.WriteAllBytesAllowLocked(layout.MainPath, main);
        } catch {
            foreach (string path in created) {
                StagedFile.TryDelete(path);
            }
            throw;
        }
        DeleteOldComponents(layout, paths);
        return true;
    }

    private static void DeleteOldComponents(DjVuIndirectLayout layout, IReadOnlyList<string> newPaths) {
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var retained = new HashSet<string>(newPaths, comparer);
        var oldPaths = new HashSet<string>(
            layout.Entries.Select(entry => entry.FilePath),
            comparer);
        oldPaths.Remove(layout.MainPath);
        oldPaths.ExceptWith(retained);
        if (oldPaths.Count == 0) {
            return;
        }
        var referenced = new HashSet<string>(comparer);
        string directory = layout.Directory;
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) {
            foreach (string oldPath in oldPaths) {
                StagedFile.TryDelete(oldPath);
            }
            return;
        }
        var skip = new HashSet<string>(comparer) { layout.MainPath };
        skip.UnionWith(oldPaths);
        skip.UnionWith(newPaths);
        var candidates = new List<string>();
        try {
            foreach (string candidate in Directory.EnumerateFiles(
                directory,
                "*",
                new EnumerationOptions {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = 0,
                })) {
                string extension = Path.GetExtension(candidate);
                if (!string.Equals(extension, ".djvu", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(extension, ".djv", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                if (!skip.Contains(candidate)) {
                    candidates.Add(candidate);
                }
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
        foreach (string candidate in candidates) {
            if (DjVuIndirectLayout.TryReadReferencedPaths(candidate, out HashSet<string> refs)) {
                referenced.UnionWith(refs);
            }
        }
        foreach (string oldPath in oldPaths) {
            if (!referenced.Contains(oldPath)) {
                StagedFile.TryDelete(oldPath);
            }
        }
    }
}
