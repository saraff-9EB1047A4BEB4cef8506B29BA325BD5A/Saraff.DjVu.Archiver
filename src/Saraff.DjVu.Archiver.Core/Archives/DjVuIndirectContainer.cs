using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Archives;

internal sealed record DjVuIndirectEntry(
    string Name,
    string FilePath,
    int StoredSize,
    int ActualSize,
    int Type = 1) {

    public bool IsPage => this.Type == 1;

    public bool IsSharedAnnotation => this.Type == 3;
}

internal sealed class DjVuIndirectLayout {

    private const int MaxComponentSize = 0xFFFFFF;

    private DjVuIndirectLayout(
        string mainPath,
        byte[] mainBytes,
        byte[] dirmData,
        byte[]? navmData,
        IReadOnlyList<DjVuIndirectEntry> entries,
        IReadOnlyList<DjVuIndirectEntry> allEntries) {

        this.MainPath = mainPath;
        this.MainBytes = mainBytes;
        this.Directory = Path.GetDirectoryName(mainPath) ?? "";
        this.DirmData = dirmData;
        this.NavmData = navmData;
        this.Entries = entries;
        this.AllEntries = allEntries;
    }

    public string MainPath { get; }

    public string Directory { get; }

    public byte[] MainBytes { get; }

    public byte[] DirmData { get; }

    public byte[]? NavmData { get; }

    public IReadOnlyList<DjVuIndirectEntry> Entries { get; }

    public IReadOnlyList<DjVuIndirectEntry> AllEntries { get; }

    public IReadOnlyList<DjVuIndirectEntry> Components =>
        this.AllEntries.Where(entry => !entry.IsPage).ToArray();

    public int PageCount => this.Entries.Count;

    public static bool TryRead(
        string path,
        int expectedPageCount,
        out DjVuIndirectLayout? layout) {

        layout = null;
        try {
            string mainPath = Path.GetFullPath(path);
            byte[] mainBytes = File.ReadAllBytes(mainPath);
            if (!DjVuIff.TryParse(mainBytes, out string formType, out List<DjVuIffChunk> chunks, out _)
                || !string.Equals(formType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
                return false;
            }
            byte[]? dirmData = null;
            byte[]? navmData = null;
            foreach (DjVuIffChunk chunk in chunks) {
                if (chunk.IsForm) {
                    continue;
                }
                if (string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                    if (dirmData != null) {
                        return false;
                    }
                    dirmData = chunk.Data;
                } else if (string.Equals(chunk.Id, DjVuChunkIds.Navm, StringComparison.Ordinal)) {
                    if (navmData != null) {
                        return false;
                    }
                    navmData = chunk.Data;
                }
            }
            if (dirmData == null) {
                return false;
            }
            if (!DjVuShim.TryReadDirmHeader(dirmData, out bool bundled, out int count)
                || bundled
                || count <= 0
                || !DjVuShim.TryDecodeDirm(dirmData, out IReadOnlyList<DjVuDirmEntry> decoded, out _)
                || decoded.Count != count) {
                return false;
            }
            string directory = Path.GetDirectoryName(mainPath) ?? "";
            string mainHash = ComputeHash(mainBytes);
            var allEntries = new List<DjVuIndirectEntry>(decoded.Count);
            var pageEntries = new List<DjVuIndirectEntry>();
            foreach (DjVuDirmEntry item in decoded) {
                if (item.Type < 0 || item.Type > 3 || item.Size < 0) {
                    return false;
                }
                if (!TryResolveRelativePath(
                    directory,
                    item.Name,
                    mainPath,
                    out string filePath)) {
                    return false;
                }
                TryRecoverTransactionBackup(filePath, mainHash);
                bool hasForm = TryReadFormFileInfo(filePath, out int actualSize, out string formTypeName);
                if (!hasForm && item.Type == 1) {
                    return false;
                }
                if (!hasForm) {
                    try {
                        long length = new FileInfo(filePath).Length;
                        if (length > int.MaxValue) {
                            return false;
                        }
                        actualSize = (int)length;
                    } catch (IOException) {
                        return false;
                    } catch (UnauthorizedAccessException) {
                        return false;
                    }
                }
                var entry = new DjVuIndirectEntry(
                    item.Name,
                    filePath,
                    item.Size,
                    actualSize,
                    item.Type);
                allEntries.Add(entry);
                if (entry.IsPage) {
                    if (!hasForm
                        || !string.Equals(formTypeName, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)) {
                        return false;
                    }
                    pageEntries.Add(entry);
                }
            }
            if (pageEntries.Count != expectedPageCount || expectedPageCount <= 0) {
                return false;
            }
            layout = new DjVuIndirectLayout(
                mainPath,
                mainBytes,
                dirmData,
                navmData,
                pageEntries,
                allEntries);
            return true;
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    internal static byte[] ReadPageImageChunks(byte[] pageBytes) {
        return DjVuIff.ReadImageChunks(pageBytes);
    }

    public byte[] ReadStandalonePage(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= this.Entries.Count) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
        return ReadFile(this.Entries[pageIndex].FilePath);
    }

    public bool TryResolveComponentPath(string reference, out string filePath) {
        filePath = "";
        if (string.IsNullOrWhiteSpace(reference)) {
            return false;
        }
        string trimmed = reference.Trim();
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        DjVuIndirectEntry? match = this.AllEntries.FirstOrDefault(
            entry => comparer.Equals(entry.Name, trimmed));
        if (match == null) {
            string fileName = Path.GetFileName(trimmed);
            match = this.AllEntries.FirstOrDefault(
                entry => comparer.Equals(Path.GetFileName(entry.Name), fileName));
        }
        if (match != null && File.Exists(match.FilePath)) {
            filePath = match.FilePath;
            return true;
        }
        if (this.TryResolveRelativePath(trimmed, out filePath) && File.Exists(filePath)) {
            return true;
        }
        return false;
    }

    public byte[]? ResolveComponent(string reference) {
        if (!this.TryResolveComponentPath(reference, out string path)) {
            return null;
        }
        try {
            return File.ReadAllBytes(path);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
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
            byte[] mainBytes = File.ReadAllBytes(mainPath);
            if (!DjVuIff.TryParse(mainBytes, out string formType, out List<DjVuIffChunk> chunks, out _)
                || !string.Equals(formType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
                return false;
            }
            byte[]? dirmData = null;
            foreach (DjVuIffChunk chunk in chunks) {
                if (!chunk.IsForm
                    && string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                    if (dirmData != null) {
                        return false;
                    }
                    dirmData = chunk.Data;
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
                if (!TryResolveRelativePath(directory, item.Name, mainPath, out string filePath)) {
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
        return BuildMain(null, dirmData, navmData);
    }

    public static byte[] BuildMain(byte[]? originalMainBytes, byte[] dirmData, byte[]? navmData) {
        if (dirmData == null) {
            throw new ArgumentNullException(nameof(dirmData));
        }
        var chunks = new List<DjVuIffChunk>();
        bool wroteDirm = false;
        bool wroteNavm = false;
        if (originalMainBytes != null
            && DjVuIff.TryParse(originalMainBytes, out string originalType, out List<DjVuIffChunk> original, out _)
            && string.Equals(originalType, DjVuChunkIds.FormDjVm, StringComparison.Ordinal)) {
            foreach (DjVuIffChunk chunk in original) {
                if (!chunk.IsForm
                    && string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                    if (!wroteDirm) {
                        chunks.Add(new DjVuIffChunk(chunk.Id, dirmData, false));
                        wroteDirm = true;
                    }
                    continue;
                }
                if (!chunk.IsForm
                    && string.Equals(chunk.Id, DjVuChunkIds.Navm, StringComparison.Ordinal)) {
                    if (!wroteNavm && navmData != null) {
                        chunks.Add(new DjVuIffChunk(chunk.Id, navmData, false));
                        wroteNavm = true;
                    }
                    continue;
                }
                chunks.Add(chunk);
            }
        }
        if (!wroteDirm) {
            chunks.Insert(0, new DjVuIffChunk(DjVuChunkIds.Dirm, dirmData, false));
        }
        if (!wroteNavm && navmData != null) {
            chunks.Add(new DjVuIffChunk(DjVuChunkIds.Navm, navmData, false));
        }
        return DjVuIff.BuildForm(DjVuChunkIds.FormDjVm, chunks, withMagic: true);
    }

    private static byte[] ReadFile(string path) {
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > int.MaxValue) {
            throw new IOException("The component file is too large: " + path);
        }
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes, 0, bytes.Length);
        return bytes;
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

    internal static bool TryValidateStandalonePage(byte[]? bytes, out int nestedSize) {
        nestedSize = 0;
        return bytes != null
            && TryReadFormFileInfoFromBytes(bytes, out nestedSize, out string formType)
            && string.Equals(formType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal);
    }

    internal const string TransactionBackupSuffix = ".dvfolio.bak";

    internal const string TransactionPendingSuffix = ".dvfolio.pending";

    internal static string ComputeHash(byte[] data) {
        return Convert.ToHexString(SHA256.HashData(data));
    }

    internal static void TryRecoverTransactionBackup(string filePath, string committedMainHash) {
        string backup = filePath + TransactionBackupSuffix;
        string pending = filePath + TransactionPendingSuffix;
        if (!File.Exists(pending)) {
            return;
        }
        try {
            string expectedHash = File.ReadAllText(pending).Trim();
            bool committed = string.Equals(expectedHash, committedMainHash, StringComparison.OrdinalIgnoreCase);
            bool restored = committed;
            if (!committed && File.Exists(backup)) {
                if (File.Exists(filePath)) {
                    File.Copy(backup, filePath, overwrite: true);
                } else {
                    File.Move(backup, filePath);
                }
                restored = true;
            }
            if (restored || File.Exists(filePath)) {
                StagedFile.TryDelete(backup);
                StagedFile.TryDelete(pending);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    internal static bool TryReadFormFileInfo(
        string path,
        out int nestedSize,
        out string formType) {

        nestedSize = 0;
        formType = "";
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
            if (length < 12 || length > int.MaxValue) {
                return false;
            }
            var buffer = new byte[Math.Min(length, 32)];
            if (stream.Read(buffer, 0, buffer.Length) != buffer.Length) {
                return false;
            }
            return TryParseFormInfo(buffer, (int)length, out nestedSize, out formType);
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    internal static bool TryReadFormFileInfoFromBytes(
        byte[] bytes,
        out int nestedSize,
        out string formType) {

        nestedSize = 0;
        formType = "";
        if (bytes == null || bytes.Length < 12) {
            return false;
        }
        return TryParseFormInfo(bytes, bytes.Length, out nestedSize, out formType);
    }

    private static bool TryParseFormInfo(
        byte[] buffer,
        int totalLength,
        out int nestedSize,
        out string formType) {

        nestedSize = 0;
        formType = "";
        if (totalLength < 12) {
            return false;
        }
        int formOffset = 0;
        bool hasMagic = buffer.Length >= 4
            && buffer[0] == 0x41
            && buffer[1] == 0x54
            && buffer[2] == 0x26
            && buffer[3] == 0x54;
        if (hasMagic) {
            formOffset = 4;
        }
        if (buffer.Length < formOffset + 12
            || buffer[formOffset] != (byte)'F'
            || buffer[formOffset + 1] != (byte)'O'
            || buffer[formOffset + 2] != (byte)'R'
            || buffer[formOffset + 3] != (byte)'M') {
            return false;
        }
        long nested = totalLength - formOffset;
        if (nested <= 0 || nested > MaxComponentSize || (nested & 1) != 0) {
            return false;
        }
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(buffer.AsSpan(formOffset + 4, 4));
        if (declared < 4 || 8L + declared > nested || nested - (8L + declared) > 1) {
            return false;
        }
        formType = Encoding.ASCII.GetString(buffer, formOffset + 8, 4);
        nestedSize = (int)nested;
        return true;
    }

    internal static class DjVuPageFileHeader {

        public static bool TryValidate(byte[] header, int totalLength, out int nestedSize) {
            nestedSize = 0;
            if (header == null || totalLength != header.Length) {
                return false;
            }
            return TryValidateStandalonePage(header, out nestedSize);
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
                if (!DjVuIndirectLayout.TryValidateStandalonePage(updated, out _)) {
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
        return TryWriteFresh(
            layout,
            pages,
            buildOutline,
            cancellationToken,
            pageWritten: null);
    }

    public static bool TryWritePreservingStructure(
        DjVuIndirectLayout layout,
        IReadOnlyList<byte[]> orderedPages,
        IEnumerable<int> changedPageIndices,
        Func<IReadOnlyList<string>, byte[]?> buildOutline,
        CancellationToken cancellationToken,
        Action<int>? pageWritten) {

        if (layout == null) {
            throw new ArgumentNullException(nameof(layout));
        }
        if (orderedPages == null || orderedPages.Count == 0) {
            return false;
        }
        if (orderedPages.Count != layout.PageCount) {
            return false;
        }
        if (buildOutline == null) {
            throw new ArgumentNullException(nameof(buildOutline));
        }
        int pageCount = orderedPages.Count;
        var sizes = new int[pageCount];
        for (int i = 0; i < pageCount; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!DjVuIndirectLayout.TryValidateStandalonePage(orderedPages[i], out int nestedSize)) {
                return false;
            }
            sizes[i] = nestedSize;
        }
        var changed = (changedPageIndices ?? Enumerable.Empty<int>())
            .Distinct()
            .OrderBy(value => value)
            .ToArray();
        foreach (int index in changed) {
            if (index < 0 || index >= pageCount) {
                return false;
            }
        }
        var names = layout.Entries.Select(entry => entry.Name).ToArray();
        byte[]? navmData = buildOutline(names);
        byte[] dirmData = (byte[])layout.DirmData.Clone();
        for (int i = 0; i < pageCount; i++) {
            if (layout.Entries[i].StoredSize == sizes[i]) {
                continue;
            }
            if (!DjVuShim.TryUpdateDirmSize(
                dirmData,
                bundled: false,
                layout.Entries[i].Name,
                sizes[i],
                out byte[] updated,
                out _)) {
                return false;
            }
            dirmData = updated;
        }
        byte[] main = DjVuIndirectLayout.BuildMain(layout.MainBytes, dirmData, navmData);
        cancellationToken.ThrowIfCancellationRequested();
        var writes = new List<(int Index, string Path, byte[] Data)>(changed.Length);
        if (changed.Length != 0) {
            StringComparer comparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            HashSet<string> referenced = CollectReferencedByOtherDocuments(
                layout,
                Array.Empty<string>(),
                comparer);
            foreach (int index in changed) {
                string path = layout.Entries[index].FilePath;
                if (referenced.Contains(path)) {
                    return false;
                }
                writes.Add((index, path, orderedPages[index]));
            }
        }
        WriteReplacementsInPlace(layout.MainPath, main, writes, cancellationToken, pageWritten);
        return true;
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
            if (!DjVuIndirectLayout.TryValidateStandalonePage(orderedPages[i], out int nestedSize)) {
                return false;
            }
            sizes[i] = nestedSize;
        }
        var extraComponents = layout.Components;
        if (extraComponents.Count > 0) {
            if (extraComponents.Count == 1 && extraComponents[0].IsSharedAnnotation) {
                byte[] extraComponentData;
                try {
                    extraComponentData = File.ReadAllBytes(extraComponents[0].FilePath);
                } catch (IOException) {
                    return false;
                } catch (UnauthorizedAccessException) {
                    return false;
                }
                if (!DjVuIndirectLayout.TryReadFormFileInfoFromBytes(
                    extraComponentData,
                    out int sharedSize,
                    out _)) {
                    return false;
                }
                string sharedName = extraComponents[0].Name;
                if (!DjVuShim.TryEncodeIndirectDirmShared(
                    sizes,
                    sharedSize,
                    sharedName,
                    out byte[] sharedDirm,
                    out _)) {
                    return false;
                }
                if (!DjVuShim.TryReadDirmHeader(sharedDirm, out bool sharedBundled, out int sharedCount)
                    || sharedBundled
                    || !DjVuShim.TryDecodeDirm(sharedDirm, out IReadOnlyList<DjVuDirmEntry> entries, out _)
                    || entries.Count != sharedCount) {
                    return false;
                }
                string[] pageNames = entries.Where(entry => entry.Type == 1).Select(entry => entry.Name).ToArray();
                if (pageNames.Length != pageCount) {
                    return false;
                }
                var pagePaths = new string[pageCount];
                bool canUpdateInPlace = true;
                for (int i = 0; i < pageCount; i++) {
                    if (!layout.TryResolveRelativePath(pageNames[i], out pagePaths[i])) {
                        return false;
                    }
                }
                StringComparer comparer = OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                var referenced = CollectReferencedByOtherDocuments(layout, pagePaths, comparer);
                if (pagePaths.Any(referenced.Contains)) {
                    canUpdateInPlace = false;
                }
                if (canUpdateInPlace) {
                    return WriteSharedInPlace(
                        layout,
                        orderedPages,
                        sharedDirm,
                        pageNames,
                        sharedName,
                        buildOutline,
                        cancellationToken,
                        pageWritten);
                }
            }
            var materializedPages = new byte[pageCount][];
            for (int i = 0; i < pageCount; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] page = orderedPages[i];
                if (DjVuIff.ContainsInclude(page)) {
                    if (!DjVuIff.TryMaterializePage(page, layout.ResolveComponent, out byte[] expanded)) {
                        return false;
                    }
                    page = expanded;
                }
                if (!DjVuIndirectLayout.TryValidateStandalonePage(page, out int materializedSize)) {
                    return false;
                }
                sizes[i] = materializedSize;
                materializedPages[i] = page;
            }
            orderedPages = materializedPages;
        }

        string prefix = layout.ChooseFreshPrefix(pageCount, out bool prefixOk);
        if (!prefixOk || string.IsNullOrEmpty(prefix)) {
            return false;
        }
        var names = new string[pageCount];
        for (int i = 0; i < pageCount; i++) {
            names[i] = prefix
                + (i + 1).ToString("D4", CultureInfo.InvariantCulture)
                + ".djvu";
        }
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
        return WriteFreshWithNames(
            layout,
            orderedPages,
            dirmData,
            buildOutline,
            names,
            null,
            Array.Empty<byte>(),
            retainComponents: false,
            cancellationToken,
            pageWritten);
    }

    private static bool WriteSharedInPlace(
        DjVuIndirectLayout layout,
        IReadOnlyList<byte[]> orderedPages,
        byte[] sharedDirm,
        IReadOnlyList<string> pageNames,
        string sharedName,
        Func<IReadOnlyList<string>, byte[]?> buildOutline,
        CancellationToken cancellationToken,
        Action<int>? pageWritten) {

        if (!layout.TryResolveRelativePath(sharedName, out string sharedPath)
            || !File.Exists(sharedPath)) {
            return false;
        }
        byte[]? navmData = buildOutline(pageNames);
        byte[] main = DjVuIndirectLayout.BuildMain(layout.MainBytes, sharedDirm, navmData);
        var writes = new List<(int Index, string Path, byte[] Data)>(orderedPages.Count);
        for (int i = 0; i < orderedPages.Count; i++) {
            if (!layout.TryResolveRelativePath(pageNames[i], out string path)) {
                throw new InvalidOperationException(
                    "The page component path could not be resolved: " + pageNames[i]);
            }
            writes.Add((i, path, orderedPages[i]));
        }
        WriteReplacementsInPlace(layout.MainPath, main, writes, cancellationToken, pageWritten);
        return true;
    }

    private static void WriteReplacementsInPlace(
        string mainPath,
        byte[] main,
        IReadOnlyList<(int Index, string Path, byte[] Data)> writes,
        CancellationToken cancellationToken,
        Action<int>? pageWritten) {

        string mainHash = DjVuIndirectLayout.ComputeHash(main);
        var replacements = new List<(string Path, string? Backup, string? Pending, bool Created)>();
        try {
            foreach ((int index, string path, byte[] data) in writes) {
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(data)) {
                    pageWritten?.Invoke(index);
                    continue;
                }
                string staged = StagedFile.WriteBeside(path, data);
                if (File.Exists(path)) {
                    string backup = path + DjVuIndirectLayout.TransactionBackupSuffix;
                    string pending = path + DjVuIndirectLayout.TransactionPendingSuffix;
                    File.Copy(path, backup, overwrite: true);
                    File.WriteAllText(pending, mainHash);
                    var replacement = (path, (string?)backup, (string?)pending, false);
                    try {
                        try {
                            File.Replace(staged, path, null, ignoreMetadataErrors: true);
                        } catch (PlatformNotSupportedException) {
                            File.Copy(staged, path, overwrite: true);
                            StagedFile.TryDelete(staged);
                        } catch (IOException) {
                            File.Copy(staged, path, overwrite: true);
                            StagedFile.TryDelete(staged);
                        }
                    } catch {
                        StagedFile.TryDelete(staged);
                        replacements.Add(replacement);
                        throw;
                    }
                    replacements.Add(replacement);
                } else {
                    try {
                        File.Move(staged, path);
                    } catch {
                        StagedFile.TryDelete(staged);
                        throw;
                    }
                    replacements.Add((path, null, null, true));
                }
                pageWritten?.Invoke(index);
            }
            AtomicFile.WriteAllBytesAllowLocked(mainPath, main);
        } catch {
            for (int i = replacements.Count - 1; i >= 0; i--) {
                (string path, string? backup, string? pending, bool created) = replacements[i];
                bool restored = false;
                try {
                    if (created) {
                        StagedFile.TryDelete(path);
                        restored = !File.Exists(path);
                    } else if (backup != null && File.Exists(backup)) {
                        File.Copy(backup, path, overwrite: true);
                        restored = true;
                    } else {
                        restored = true;
                    }
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
                if (restored) {
                    StagedFile.TryDelete(backup);
                    StagedFile.TryDelete(pending);
                }
            }
            throw;
        }
        foreach ((string _, string? backup, string? pending, bool _) in replacements) {
            StagedFile.TryDelete(backup);
            StagedFile.TryDelete(pending);
        }
    }

    private static bool WriteFreshWithNames(
        DjVuIndirectLayout layout,
        IReadOnlyList<byte[]> orderedPages,
        byte[] dirmData,
        Func<IReadOnlyList<string>, byte[]?> buildOutline,
        IReadOnlyList<string> names,
        string? sharedName,
        byte[] sharedComponentData,
        bool retainComponents,
        CancellationToken cancellationToken,
        Action<int>? pageWritten) {

        int pageCount = orderedPages.Count;
        var paths = new string[pageCount];
        for (int i = 0; i < pageCount; i++) {
            if (!layout.TryResolveRelativePath(names[i], out string targetPath)) {
                return false;
            }
            paths[i] = targetPath;
        }
        string? sharedPath = null;
        if (sharedName != null) {
            if (!layout.TryResolveRelativePath(sharedName, out string resolvedShared)) {
                return false;
            }
            sharedPath = resolvedShared;
        }
        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var owned = new HashSet<string>(
            layout.AllEntries.Select(entry => entry.FilePath),
            comparer);
        var seen = new HashSet<string>(comparer);
        for (int i = 0; i < pageCount; i++) {
            if (!seen.Add(paths[i])) {
                return false;
            }
            if (File.Exists(paths[i]) && !owned.Contains(paths[i])) {
                return false;
            }
        }
        if (sharedPath != null) {
            if (!seen.Add(sharedPath)) {
                return false;
            }
            if (File.Exists(sharedPath) && !owned.Contains(sharedPath)) {
                return false;
            }
            if (File.Exists(sharedPath)
                && sharedComponentData.Length != 0
                && !File.ReadAllBytes(sharedPath).AsSpan().SequenceEqual(sharedComponentData)) {
                return false;
            }
        }
        byte[]? navmData = buildOutline(names);
        byte[] main = DjVuIndirectLayout.BuildMain(layout.MainBytes, dirmData, navmData);
        var changes = new List<FileChange>(pageCount + 1);
        try {
            for (int i = 0; i < pageCount; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                changes.Add(WriteCreatedFile(paths[i], orderedPages[i]));
                pageWritten?.Invoke(i);
            }
            if (sharedPath != null
                && sharedComponentData.Length != 0
                && !File.Exists(sharedPath)) {
                changes.Add(WriteCreatedFile(sharedPath, sharedComponentData));
            }
            AtomicFile.WriteAllBytesAllowLocked(layout.MainPath, main);
        } catch {
            RollbackChanges(changes);
            throw;
        }
        DeleteOldComponents(layout, paths, retainComponents);
        return true;
    }

    private readonly record struct FileChange(string Path, bool Created);

    private static FileChange WriteCreatedFile(string path, byte[] data) {
        if (File.Exists(path)) {
            throw new IOException("Refusing to overwrite an existing component: " + path);
        }
        string staged = StagedFile.WriteBeside(path, data);
        try {
            File.Move(staged, path);
            return new FileChange(path, Created: true);
        } catch {
            StagedFile.TryDelete(staged);
            throw;
        }
    }

    private static void RollbackChanges(List<FileChange> changes) {
        for (int i = changes.Count - 1; i >= 0; i--) {
            FileChange change = changes[i];
            if (!change.Created) {
                continue;
            }
            StagedFile.TryDelete(change.Path);
        }
    }

    private static void DeleteOldComponents(
        DjVuIndirectLayout layout,
        IReadOnlyList<string> newPaths,
        bool retainComponents) {

        StringComparer comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        var retained = new HashSet<string>(newPaths, comparer);
        if (retainComponents) {
            foreach (DjVuIndirectEntry component in layout.Components) {
                retained.Add(component.FilePath);
            }
        }
        var oldPaths = new HashSet<string>(
            layout.Entries.Select(entry => entry.FilePath),
            comparer);
        oldPaths.Remove(layout.MainPath);
        oldPaths.ExceptWith(retained);
        if (oldPaths.Count == 0) {
            return;
        }
        var referenced = CollectReferencedByOtherDocuments(layout, newPaths, comparer);
        foreach (string oldPath in oldPaths) {
            if (!referenced.Contains(oldPath)) {
                StagedFile.TryDelete(oldPath);
            }
        }
    }

    private static HashSet<string> CollectReferencedByOtherDocuments(
        DjVuIndirectLayout layout,
        IReadOnlyList<string> newPaths,
        StringComparer comparer) {

        var referenced = new HashSet<string>(comparer);
        string directory = layout.Directory;
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) {
            return referenced;
        }
        var skip = new HashSet<string>(comparer) { layout.MainPath };
        skip.UnionWith(newPaths);
        skip.UnionWith(layout.AllEntries.Select(entry => entry.FilePath));
        var candidates = new HashSet<string>(comparer);
        CollectCandidates(directory, recursive: true, skip, candidates);
        string? parent = Path.GetDirectoryName(directory);
        while (!string.IsNullOrEmpty(parent) && Directory.Exists(parent)) {
            CollectCandidates(parent, recursive: false, skip, candidates);
            string? next = Path.GetDirectoryName(parent);
            if (string.Equals(next, parent, StringComparison.Ordinal)) {
                break;
            }
            parent = next;
        }
        foreach (string candidate in candidates) {
            if (!LooksLikeIndirectDocument(candidate)) {
                continue;
            }
            if (DjVuIndirectLayout.TryReadReferencedPaths(candidate, out HashSet<string> refs)) {
                referenced.UnionWith(refs);
            }
        }
        return referenced;
    }

    private static void CollectCandidates(
        string directory,
        bool recursive,
        HashSet<string> skip,
        HashSet<string> candidates) {

        try {
            var options = new EnumerationOptions {
                RecurseSubdirectories = recursive,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (string candidate in Directory.EnumerateFiles(directory, "*", options)) {
                if (!skip.Contains(candidate) && IsRegularCandidateFile(candidate)) {
                    candidates.Add(candidate);
                }
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static bool IsRegularCandidateFile(string path) {
        try {
            var info = new FileInfo(path);
            return info.Exists && info.Length >= 16;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private static bool LooksLikeIndirectDocument(string path) {
        if (!IsRegularCandidateFile(path)) {
            return false;
        }
        try {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            Span<byte> header = stackalloc byte[16];
            int read = stream.Read(header);
            if (read < 16) {
                return false;
            }
            bool magic = header[0] == 0x41
                && header[1] == 0x54
                && header[2] == 0x26
                && header[3] == 0x54;
            int offset = magic ? 4 : 0;
            return header[offset] == (byte)'F'
                && header[offset + 1] == (byte)'O'
                && header[offset + 2] == (byte)'R'
                && header[offset + 3] == (byte)'M'
                && header[offset + 8] == (byte)'D'
                && header[offset + 9] == (byte)'J'
                && header[offset + 10] == (byte)'V'
                && header[offset + 11] == (byte)'M';
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }
}
