using System;
using System.IO;
using System.Threading;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

internal static class DjVuPageSource {

    public static bool IsDjVu(string path) {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".djvu", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".djv", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Reads standalone page bytes from a DjVu document.
    /// When <paramref name="noReencode"/> is set, page container slices are copied
    /// verbatim when the source layout allows it.
    /// </summary>
    public static byte[][] ReadPages(
        string path,
        DjVuEncoder encoder,
        DjVuEncodeOptions options,
        bool noReencode = false,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();
        if (noReencode) {
            if (DjVuPageContainer.TryReadPages(path, out byte[][] pages)) {
                return pages;
            }
            if (TryReadIndirectPages(path, cancellationToken, out byte[][] indirectPages)) {
                return indirectPages;
            }
            throw new NotSupportedException(
                "The DjVu source cannot be copied without re-encoding: " + path);
        }
        int pageCount;
        using (DjVuDocument document = DocumentAccess.Open(path)) {
            pageCount = document.PageCount;
        }
        if (pageCount <= 0) {
            return Array.Empty<byte[]>();
        }
        var result = new byte[pageCount][];
        DocumentAccess.WithReadPath(path, readPath => {
            for (int index = 0; index < pageCount; index++) {
                cancellationToken.ThrowIfCancellationRequested();
                result[index] = encoder.ExtractPage(readPath, index, options);
            }
        });
        return result;
    }

    private static bool TryReadIndirectPages(
        string path,
        CancellationToken cancellationToken,
        out byte[][] pages) {

        pages = Array.Empty<byte[]>();
        try {
            int pageCount;
            using (DjVuDocument document = DocumentAccess.Open(path)) {
                pageCount = document.PageCount;
            }
            if (pageCount <= 0
                || !DjVuIndirectLayout.TryRead(path, pageCount, out DjVuIndirectLayout? layout)
                || layout == null) {
                return false;
            }
            var result = new byte[pageCount][];
            for (int i = 0; i < pageCount; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] raw = layout.ReadStandalonePage(i);
                if (!DjVuIff.ContainsInclude(raw)) {
                    result[i] = raw;
                    continue;
                }
                if (!DjVuIff.TryMaterializePage(raw, layout.ResolveComponent, out byte[] materialized)) {
                    return false;
                }
                result[i] = materialized;
            }
            pages = result;
            return true;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is DjVuException) {
            return false;
        }
    }
}
