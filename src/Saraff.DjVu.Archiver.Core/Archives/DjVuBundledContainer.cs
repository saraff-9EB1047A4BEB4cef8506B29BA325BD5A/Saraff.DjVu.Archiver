using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

internal readonly record struct DjVuPageRange(long Offset, int Length);

internal sealed class DjVuBundledLayout {

    private static readonly byte[] Magic = { 0x41, 0x54, 0x26, 0x54 };
    private readonly DjVuPageRange[] pages;

    private DjVuBundledLayout(DjVuPageRange[] pages, byte[] dirmData, byte[]? navmData) {
        this.pages = pages;
        this.DirmData = dirmData;
        this.NavmData = navmData;
    }

    public int PageCount => this.pages.Length;

    public byte[] DirmData { get; }

    public byte[]? NavmData { get; }

    public static bool TryRead(
        string path,
        int expectedPageCount,
        out DjVuBundledLayout? layout) {

        layout = null;
        try {
            byte[] bytes = File.ReadAllBytes(path);
            return TryRead(bytes, expectedPageCount, out layout);
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    public static bool TryRead(
        byte[] documentBytes,
        int expectedPageCount,
        out DjVuBundledLayout? layout) {

        layout = null;
        if (documentBytes == null || documentBytes.Length == 0) {
            return false;
        }
        try {
            using var stream = new MemoryStream(documentBytes, writable: false);
            using DjVuDocument document = DjVuDocument.Open(stream);
            if (document.IsIndirect || document.DocumentType != DjVuDocumentType.Bundled) {
                return false;
            }
            if (document.PageCount != expectedPageCount || expectedPageCount <= 0) {
                return false;
            }
            var forms = new List<DjVuChunkNode>();
            byte[]? dirmData = null;
            byte[]? navmData = null;
            foreach (DjVuChunkNode chunk in document.Chunks) {
                if (!chunk.IsForm && string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)) {
                    if (dirmData != null) {
                        return false;
                    }
                    dirmData = document.ReadChunkData(chunk);
                    continue;
                }
                if (!chunk.IsForm && string.Equals(chunk.Id, DjVuChunkIds.Navm, StringComparison.Ordinal)) {
                    if (navmData != null) {
                        return false;
                    }
                    navmData = document.ReadChunkData(chunk);
                    continue;
                }
                if (chunk.IsForm
                    && string.Equals(chunk.FormType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)) {
                    forms.Add(chunk);
                    continue;
                }
                return false;
            }
            if (dirmData == null || forms.Count != expectedPageCount) {
                return false;
            }
            if (!DjVuShim.TryReadDirmHeader(dirmData, out bool bundled, out int dirmCount)
                || !bundled
                || dirmCount != expectedPageCount
                || !DjVuShim.TryDecodeDirm(dirmData, out IReadOnlyList<DjVuDirmEntry> entries, out _)
                || entries.Count != expectedPageCount) {
                return false;
            }
            var ranges = new DjVuPageRange[expectedPageCount];
            var used = new HashSet<int>();
            long length = stream.Length;
            for (int pageIndex = 0; pageIndex < expectedPageCount; pageIndex++) {
                IReadOnlyList<DjVuChunkNode> pageChunks = document.GetPageChunks(pageIndex);
                if (pageChunks == null || pageChunks.Count == 0) {
                    return false;
                }
                long firstOffset = pageChunks.Min(chunk => chunk.HeaderOffset);
                int formIndex = -1;
                for (int i = 0; i < forms.Count; i++) {
                    if (firstOffset >= forms[i].HeaderOffset && firstOffset < forms[i].NextOffset) {
                        formIndex = i;
                        break;
                    }
                }
                if (formIndex < 0 || !used.Add(formIndex)) {
                    return false;
                }
                DjVuChunkNode form = forms[formIndex];
                if (!TryValidateForm(stream, form.HeaderOffset, form.NextOffset, length)) {
                    return false;
                }
                ranges[pageIndex] = new DjVuPageRange(
                    form.HeaderOffset,
                    checked((int)(form.NextOffset - form.HeaderOffset)));
            }
            if (used.Count != forms.Count) {
                return false;
            }
            layout = new DjVuBundledLayout(ranges, dirmData, navmData);
            return true;
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    public bool HasSamePageRanges(DjVuBundledLayout other) {
        if (other == null || other.pages.Length != this.pages.Length) {
            return false;
        }
        for (int i = 0; i < this.pages.Length; i++) {
            if (this.pages[i].Offset != other.pages[i].Offset
                || this.pages[i].Length != other.pages[i].Length) {
                return false;
            }
        }
        return true;
    }

    public byte[] ReadStandalonePage(Stream source, int pageIndex) {
        if (source == null) {
            throw new ArgumentNullException(nameof(source));
        }
        if (pageIndex < 0 || pageIndex >= this.pages.Length) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
        DjVuPageRange range = this.pages[pageIndex];
        var result = new byte[Magic.Length + range.Length];
        Buffer.BlockCopy(Magic, 0, result, 0, Magic.Length);
        source.Seek(range.Offset, SeekOrigin.Begin);
        source.ReadExactly(result, Magic.Length, range.Length);
        return result;
    }

    public DjVuPageRange GetPageRange(int pageIndex) {
        return this.pages[pageIndex];
    }

    private static bool TryValidateForm(Stream stream, long start, long end, long fileLength) {
        if (start < 0 || end <= start || end > fileLength || start + 12 > end) {
            return false;
        }
        if (end - start > 0xFFFFFF || ((end - start) & 1) != 0) {
            return false;
        }
        stream.Seek(start, SeekOrigin.Begin);
        var header = new byte[12];
        if (stream.Read(header, 0, header.Length) != header.Length) {
            return false;
        }
        if (header[0] != (byte)'F'
            || header[1] != (byte)'O'
            || header[2] != (byte)'R'
            || header[3] != (byte)'M'
            || header[8] != (byte)'D'
            || header[9] != (byte)'J'
            || header[10] != (byte)'V'
            || header[11] != (byte)'U') {
            return false;
        }
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4, 4));
        long nestedLength = end - start;
        if (declared < 4 || 8L + declared > nestedLength || nestedLength - (8L + declared) > 1) {
            return false;
        }
        return true;
    }
}

internal sealed class DjVuOutputPage {

    private DjVuOutputPage(byte[]? data, int dataOffset, long sourceOffset, int length) {
        this.Data = data;
        this.DataOffset = dataOffset;
        this.SourceOffset = sourceOffset;
        this.Length = length;
    }

    public byte[]? Data { get; }

    public int DataOffset { get; }

    public long SourceOffset { get; }

    public int Length { get; }

    public static bool TryFromStandalone(byte[] standalone, out DjVuOutputPage? page) {
        page = null;
        if (standalone == null || standalone.Length < 16 || (standalone.Length & 1) != 0) {
            return false;
        }
        if (standalone[0] != 0x41
            || standalone[1] != 0x54
            || standalone[2] != 0x26
            || standalone[3] != 0x54
            || standalone[4] != (byte)'F'
            || standalone[5] != (byte)'O'
            || standalone[6] != (byte)'R'
            || standalone[7] != (byte)'M'
            || standalone[12] != (byte)'D'
            || standalone[13] != (byte)'J'
            || standalone[14] != (byte)'V'
            || standalone[15] != (byte)'U') {
            return false;
        }
        int length = standalone.Length - 4;
        if (length > 0xFFFFFF) {
            return false;
        }
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(standalone.AsSpan(8, 4));
        if (declared < 4 || 8L + declared > length || length - (8L + declared) > 1) {
            return false;
        }
        page = new DjVuOutputPage(standalone, 4, 0, length);
        return true;
    }

    public static DjVuOutputPage FromSource(DjVuPageRange range) {
        return new DjVuOutputPage(null, 0, range.Offset, range.Length);
    }
}

internal sealed class DjVuBundledPlan {

    private DjVuBundledPlan(
        IReadOnlyList<DjVuOutputPage> pages,
        byte[] dirmData,
        byte[]? navmData,
        long totalLength) {

        this.Pages = pages;
        this.DirmData = dirmData;
        this.NavmData = navmData;
        this.TotalLength = totalLength;
    }

    public IReadOnlyList<DjVuOutputPage> Pages { get; }

    public byte[] DirmData { get; }

    public byte[]? NavmData { get; }

    public long TotalLength { get; }

    public static bool TryCreate(
        IReadOnlyList<DjVuOutputPage> pages,
        byte[]? navmData,
        out DjVuBundledPlan? plan) {

        plan = null;
        if (!TryGetSizes(pages, out int[] sizes)) {
            return false;
        }
        if (!DjVuShim.TryEncodeDirm(sizes, out byte[] dirmData, out _)) {
            return false;
        }
        return TryFinalize(pages, sizes, dirmData, navmData, out plan);
    }

    public static bool TryCreatePreservingDirectory(
        IReadOnlyList<DjVuOutputPage> pages,
        byte[] originalDirmData,
        byte[]? navmData,
        out DjVuBundledPlan? plan) {

        plan = null;
        if (originalDirmData == null
            || !TryGetSizes(pages, out int[] sizes)
            || !DjVuShim.TryReadDirmHeader(originalDirmData, out bool bundled, out int count)
            || !bundled
            || count != pages.Count
            || !DjVuShim.TryDecodeDirm(
                originalDirmData,
                out IReadOnlyList<DjVuDirmEntry> entries,
                out _)
            || entries.Count != pages.Count) {
            return false;
        }
        var names = new HashSet<string>(StringComparer.Ordinal);
        for (int i = 0; i < entries.Count; i++) {
            if (string.IsNullOrEmpty(entries[i].Name) || !names.Add(entries[i].Name)) {
                return false;
            }
        }
        byte[] dirmData = (byte[])originalDirmData.Clone();
        for (int i = 0; i < pages.Count; i++) {
            if (entries[i].Size == sizes[i]) {
                continue;
            }
            if (!DjVuShim.TryUpdateDirmSize(
                dirmData,
                bundled: true,
                entries[i].Name,
                sizes[i],
                out byte[] updated,
                out _)) {
                return false;
            }
            dirmData = updated;
        }
        return TryFinalize(pages, sizes, dirmData, navmData, out plan);
    }

    private static bool TryGetSizes(
        IReadOnlyList<DjVuOutputPage> pages,
        out int[] sizes) {

        sizes = Array.Empty<int>();
        if (pages == null || pages.Count == 0) {
            return false;
        }
        var result = new int[pages.Count];
        for (int i = 0; i < pages.Count; i++) {
            int length = pages[i].Length;
            if (length < 12 || (length & 1) != 0 || length > 0xFFFFFF) {
                return false;
            }
            result[i] = length;
        }
        sizes = result;
        return true;
    }

    private static bool TryFinalize(
        IReadOnlyList<DjVuOutputPage> pages,
        int[] sizes,
        byte[] dirmData,
        byte[]? navmData,
        out DjVuBundledPlan? plan) {

        plan = null;
        if (dirmData.Length < 3 + 4 * pages.Count
            || (dirmData[0] & 0x80) == 0
            || BinaryPrimitives.ReadUInt16BigEndian(dirmData.AsSpan(1, 2)) != pages.Count) {
            return false;
        }
        long offset = 16 + ChunkTotalLength(dirmData.Length);
        if (navmData != null) {
            offset += ChunkTotalLength(navmData.Length);
        }
        for (int i = 0; i < pages.Count; i++) {
            if (offset > uint.MaxValue) {
                return false;
            }
            BinaryPrimitives.WriteUInt32BigEndian(dirmData.AsSpan(3 + 4 * i, 4), (uint)offset);
            offset += sizes[i];
        }
        if (offset < 12 || offset - 12 > uint.MaxValue) {
            return false;
        }
        plan = new DjVuBundledPlan(pages, dirmData, navmData, offset);
        return true;
    }

    private static long ChunkTotalLength(long dataLength) {
        return 8 + dataLength + (dataLength & 1);
    }
}

internal static class DjVuBundledWriter {

    private static readonly byte[] Magic = { 0x41, 0x54, 0x26, 0x54 };

    public static void Write(
        Stream destination,
        Stream? source,
        DjVuBundledPlan plan,
        Action<int>? pageWritten,
        CancellationToken cancellationToken) {

        WriteBytes(destination, Magic);
        WriteTag(destination, "FORM");
        WriteUInt32BigEndian(destination, (uint)(plan.TotalLength - 12));
        WriteTag(destination, "DJVM");
        WriteChunk(destination, DjVuChunkIds.Dirm, plan.DirmData);
        if (plan.NavmData != null) {
            WriteChunk(destination, DjVuChunkIds.Navm, plan.NavmData);
        }
        byte[] buffer = new byte[81920];
        for (int i = 0; i < plan.Pages.Count; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuOutputPage page = plan.Pages[i];
            if (page.Data != null) {
                destination.Write(page.Data, page.DataOffset, page.Length);
            } else {
                if (source == null) {
                    throw new InvalidOperationException("The source document stream is required.");
                }
                CopyRange(source, destination, page.SourceOffset, page.Length, buffer, cancellationToken);
            }
            pageWritten?.Invoke(i);
        }
    }

    private static void WriteChunk(Stream destination, string id, byte[] data) {
        WriteTag(destination, id);
        WriteUInt32BigEndian(destination, (uint)data.Length);
        destination.Write(data, 0, data.Length);
        if ((data.Length & 1) != 0) {
            destination.WriteByte(0);
        }
    }

    private static void WriteTag(Stream destination, string tag) {
        for (int i = 0; i < 4; i++) {
            destination.WriteByte((byte)tag[i]);
        }
    }

    private static void WriteUInt32BigEndian(Stream destination, uint value) {
        Span<byte> bytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
        destination.Write(bytes);
    }

    private static void WriteBytes(Stream destination, byte[] bytes) {
        destination.Write(bytes, 0, bytes.Length);
    }

    private static void CopyRange(
        Stream source,
        Stream destination,
        long offset,
        int length,
        byte[] buffer,
        CancellationToken cancellationToken) {

        source.Seek(offset, SeekOrigin.Begin);
        int remaining = length;
        while (remaining > 0) {
            cancellationToken.ThrowIfCancellationRequested();
            int read = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
            if (read <= 0) {
                throw new EndOfStreamException("The source document ended unexpectedly.");
            }
            destination.Write(buffer, 0, read);
            remaining -= read;
        }
    }
}
