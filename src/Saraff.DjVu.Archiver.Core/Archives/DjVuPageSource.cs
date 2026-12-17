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
        if (noReencode && DjVuPageContainer.TryReadPages(path, out byte[][] pages)) {
            return pages;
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
}
