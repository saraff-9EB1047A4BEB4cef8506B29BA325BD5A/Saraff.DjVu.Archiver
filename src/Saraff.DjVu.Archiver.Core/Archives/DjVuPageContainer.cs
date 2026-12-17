using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

internal static class DjVuPageContainer {

    private static readonly byte[] Magic = { 0x41, 0x54, 0x26, 0x54 };

    public static bool TryReadPages(string path, out byte[][] pages) {
        pages = Array.Empty<byte[]>();
        byte[] bytes;
        try {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            bytes = buffer.ToArray();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            return false;
        }
        return TryReadPages(bytes, out pages);
    }

    public static bool TryReadPages(byte[] documentBytes, out byte[][] pages) {
        pages = Array.Empty<byte[]>();
        if (documentBytes == null || documentBytes.Length == 0) {
            return false;
        }
        try {
            using var stream = new MemoryStream(documentBytes, writable: false);
            using DjVuDocument document = DjVuDocument.Open(stream);
            if (document.IsIndirect) {
                return false;
            }
            if (document.DocumentType == DjVuDocumentType.SinglePage) {
                if (document.PageCount != 1) {
                    return false;
                }
                pages = new[] { documentBytes };
                return true;
            }
            if (document.DocumentType != DjVuDocumentType.Bundled) {
                return false;
            }
            if (HasUnsupportedComponents(document)) {
                return false;
            }
            List<DjVuChunkNode> forms = document.Chunks
                .Where(
                    chunk => chunk.IsForm
                        && string.Equals(chunk.FormType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal))
                .ToList();
            int pageCount = document.PageCount;
            if (pageCount <= 0 || forms.Count != pageCount) {
                return false;
            }
            var result = new byte[pageCount][];
            var used = new HashSet<int>();
            for (int pageIndex = 0; pageIndex < pageCount; pageIndex++) {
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
                long startLong = forms[formIndex].HeaderOffset;
                long endLong = forms[formIndex].NextOffset;
                if (startLong < 0 || endLong <= startLong || endLong > documentBytes.LongLength) {
                    return false;
                }
                int start = (int)startLong;
                int end = (int)endLong;
                if (end - start < 12
                    || documentBytes[start] != (byte)'F'
                    || documentBytes[start + 1] != (byte)'O'
                    || documentBytes[start + 2] != (byte)'R'
                    || documentBytes[start + 3] != (byte)'M') {
                    return false;
                }
                int sliceLength = end - start;
                var page = new byte[Magic.Length + sliceLength];
                Buffer.BlockCopy(Magic, 0, page, 0, Magic.Length);
                Buffer.BlockCopy(documentBytes, start, page, Magic.Length, sliceLength);
                result[pageIndex] = page;
            }
            pages = result;
            return true;
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            return false;
        }
    }

    private static bool HasUnsupportedComponents(DjVuDocument document) {
        foreach (DjVuChunkNode chunk in document.Chunks) {
            if (chunk.IsForm) {
                if (!string.Equals(chunk.FormType, DjVuChunkIds.FormDjVu, StringComparison.Ordinal)) {
                    return true;
                }
                continue;
            }
            if (!string.Equals(chunk.Id, DjVuChunkIds.Dirm, StringComparison.Ordinal)
                && !string.Equals(chunk.Id, DjVuChunkIds.Navm, StringComparison.Ordinal)) {
                return true;
            }
        }
        return false;
    }
}
