using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

internal readonly record struct DjVuIffChunk(string Id, byte[] Data, bool IsForm = false);

internal static class DjVuIff {

    private static readonly byte[] Magic = { 0x41, 0x54, 0x26, 0x54 };

    public static bool TryParse(
        byte[] bytes,
        out string formType,
        out List<DjVuIffChunk> chunks,
        out bool hasMagic) {

        formType = "";
        chunks = new List<DjVuIffChunk>();
        hasMagic = false;
        if (bytes == null || bytes.Length < 12) {
            return false;
        }
        int offset = 0;
        if (bytes[0] == Magic[0]
            && bytes[1] == Magic[1]
            && bytes[2] == Magic[2]
            && bytes[3] == Magic[3]) {
            offset = 4;
            hasMagic = true;
        }
        if (offset + 12 > bytes.Length
            || !IsTag(bytes, offset, "FORM")) {
            return false;
        }
        uint declared = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(offset + 4, 4));
        long formEnd = 8L + offset + declared;
        if (formEnd > bytes.Length || formEnd < offset + 12) {
            return false;
        }
        formType = Encoding.ASCII.GetString(bytes, offset + 8, 4);
        int position = offset + 12;
        int end = (int)formEnd;
        while (position < end) {
            if (position + 8 > end) {
                return false;
            }
            string id = Encoding.ASCII.GetString(bytes, position, 4);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(position + 4, 4));
            if (length > int.MaxValue) {
                return false;
            }
            int dataLength = (int)length;
            long next = (long)position + 8 + dataLength + (dataLength & 1);
            if (next > end) {
                return false;
            }
            var data = new byte[dataLength];
            Buffer.BlockCopy(bytes, position + 8, data, 0, dataLength);
            chunks.Add(new DjVuIffChunk(
                id,
                data,
                string.Equals(id, "FORM", StringComparison.Ordinal)));
            position = (int)next;
        }
        return position == end;
    }

    public static byte[] BuildForm(
        string formType,
        IReadOnlyList<DjVuIffChunk> chunks,
        bool withMagic = true) {

        using var stream = new MemoryStream();
        if (withMagic) {
            stream.Write(Magic, 0, Magic.Length);
        }
        WriteTag(stream, "FORM");
        long lengthPosition = stream.Position;
        WriteUInt32BigEndian(stream, 0);
        WriteTag(stream, formType);
        foreach (DjVuIffChunk chunk in chunks) {
            WriteTag(stream, chunk.Id);
            WriteUInt32BigEndian(stream, (uint)chunk.Data.Length);
            stream.Write(chunk.Data, 0, chunk.Data.Length);
            if ((chunk.Data.Length & 1) != 0) {
                stream.WriteByte(0);
            }
        }
        byte[] result = stream.ToArray();
        uint formLength = checked((uint)(result.Length - (withMagic ? 4 : 0) - 8));
        BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan((withMagic ? 4 : 0) + 4, 4), formLength);
        return result;
    }

    public static bool TryGetChunk(
        IReadOnlyList<DjVuIffChunk> chunks,
        string id,
        out byte[] data) {

        foreach (DjVuIffChunk chunk in chunks) {
            if (!chunk.IsForm && string.Equals(chunk.Id, id, StringComparison.Ordinal)) {
                data = chunk.Data;
                return true;
            }
        }
        data = Array.Empty<byte>();
        return false;
    }

    internal static byte[] ReadImageChunks(byte[] pageBytes) {
        if (!TryParse(pageBytes, out _, out List<DjVuIffChunk> chunks, out _)) {
            throw new InvalidOperationException("The page is not a valid DjVu form.");
        }
        using var stream = new MemoryStream();
        foreach (DjVuIffChunk chunk in chunks) {
            if (chunk.IsForm) {
                continue;
            }
            bool isImage = chunk.Id == DjVuChunkIds.Sjbz
                || chunk.Id == DjVuChunkIds.Bg44
                || chunk.Id == DjVuChunkIds.Fg44
                || chunk.Id == DjVuChunkIds.Bgjp
                || chunk.Id == DjVuChunkIds.Fgjp
                || chunk.Id == DjVuChunkIds.Fgbz
                || chunk.Id == DjVuChunkIds.Smmr
                || chunk.Id == DjVuChunkIds.Djbz;
            if (!isImage) {
                continue;
            }
            byte[] tag = Encoding.ASCII.GetBytes(chunk.Id);
            stream.Write(tag, 0, tag.Length);
            stream.Write(chunk.Data, 0, chunk.Data.Length);
        }
        return stream.ToArray();
    }

    public static bool TrySetRotation(
        byte[] pageBytes,
        DjVuRotation rotation,
        out byte[] updated) {

        updated = Array.Empty<byte>();
        if (!TryParse(pageBytes, out string formType, out List<DjVuIffChunk> chunks, out bool hasMagic)
            || !string.Equals(formType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)
            || !TryGetChunk(chunks, DjVuChunkIds.Info, out byte[] infoData)) {
            return false;
        }
        DjVuPageInfo info;
        try {
            info = DjVuPageInfo.Parse(infoData);
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is InvalidOperationException
            || exception is FormatException
            || exception is DjVuException) {
            return false;
        }
        byte[] newInfo = DjVuPageInfo.Create(
            info.Width,
            info.Height,
            info.Dpi,
            info.Gamma,
            info.Version,
            rotation).ToByteArray();
        bool replaced = false;
        var result = new List<DjVuIffChunk>(chunks.Count);
        foreach (DjVuIffChunk chunk in chunks) {
            if (!replaced
                && !chunk.IsForm
                && string.Equals(chunk.Id, DjVuChunkIds.Info, StringComparison.Ordinal)) {
                result.Add(new DjVuIffChunk(chunk.Id, newInfo, chunk.IsForm));
                replaced = true;
            } else {
                result.Add(chunk);
            }
        }
        if (!replaced) {
            return false;
        }
        updated = BuildForm(formType, result, hasMagic);
        return true;
    }

    internal static DjVuRotation GetRotation(byte[] pageBytes) {
        if (!TryGetRotation(pageBytes, out DjVuRotation rotation)) {
            throw new InvalidOperationException("The page does not contain a valid INFO chunk.");
        }
        return rotation;
    }

    public static bool TryGetRotation(byte[] pageBytes, out DjVuRotation rotation) {
        rotation = DjVuRotation.None;
        if (!TryParse(pageBytes, out string formType, out List<DjVuIffChunk> chunks, out _)
            || !string.Equals(formType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)
            || !TryGetChunk(chunks, DjVuChunkIds.Info, out byte[] infoData)) {
            return false;
        }
        try {
            rotation = DjVuPageInfo.Parse(infoData).Rotation;
            return true;
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is InvalidOperationException
            || exception is FormatException
            || exception is DjVuException) {
            return false;
        }
    }

    internal static bool ContainsInclude(byte[] pageBytes) {
        if (!TryParse(pageBytes, out _, out List<DjVuIffChunk> chunks, out _)) {
            return false;
        }
        return chunks.Any(
            chunk => !chunk.IsForm
                && string.Equals(chunk.Id, DjVuChunkIds.Incl, StringComparison.Ordinal));
    }

    public static bool TryMaterializePage(
        byte[] pageBytes,
        Func<string, byte[]?> resolveComponent,
        out byte[] materialized) {

        materialized = Array.Empty<byte>();
        if (!TryParse(pageBytes, out string formType, out List<DjVuIffChunk> chunks, out bool hasMagic)
            || !string.Equals(formType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)) {
            return false;
        }
        var visited = new HashSet<string>(StringComparer.Ordinal);
        if (!TryExpandChunks(chunks, resolveComponent, visited, out List<DjVuIffChunk> expanded)) {
            return false;
        }
        materialized = BuildForm(formType, expanded, hasMagic);
        return true;
    }

    private static bool TryExpandChunks(
        IReadOnlyList<DjVuIffChunk> chunks,
        Func<string, byte[]?> resolveComponent,
        HashSet<string> visited,
        out List<DjVuIffChunk> expanded) {

        expanded = new List<DjVuIffChunk>(chunks.Count);
        foreach (DjVuIffChunk chunk in chunks) {
            if (!chunk.IsForm
                && string.Equals(chunk.Id, DjVuChunkIds.Incl, StringComparison.Ordinal)) {
                string reference = Encoding.UTF8.GetString(chunk.Data).TrimEnd('\0', ' ');
                if (string.IsNullOrWhiteSpace(reference)
                    || !visited.Add(reference)) {
                    return false;
                }
                byte[]? component = resolveComponent(reference);
                if (component == null
                    || !TryParse(component, out _, out List<DjVuIffChunk> componentChunks, out _)) {
                    return false;
                }
                if (!TryExpandChunks(componentChunks, resolveComponent, visited, out List<DjVuIffChunk> inlined)) {
                    return false;
                }
                expanded.AddRange(inlined);
                visited.Remove(reference);
                continue;
            }
            expanded.Add(chunk);
        }
        return true;
    }

    private static bool IsTag(byte[] bytes, int offset, string tag) {
        return bytes[offset] == (byte)tag[0]
            && bytes[offset + 1] == (byte)tag[1]
            && bytes[offset + 2] == (byte)tag[2]
            && bytes[offset + 3] == (byte)tag[3];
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
}
