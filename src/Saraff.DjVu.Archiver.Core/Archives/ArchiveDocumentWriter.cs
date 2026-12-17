using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the result of writing archive metadata and outline.
/// </summary>
public sealed record ArchiveWriteResult(
    byte[] Document,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Writes the archive manifest, page paths and outline into a DjVu document.
/// </summary>
public static class ArchiveDocumentWriter {

    /// <summary>
    /// Applies archive metadata and outline to a document.
    /// </summary>
    public static ArchiveWriteResult Apply(
        byte[] document,
        ArchiveTree tree,
        DjVuEncoder encoder,
        DjVuEncodeOptions encodeOptions,
        IReadOnlyDictionary<string, string>? documentMetadata = null,
        bool requireOutline = true,
        CancellationToken cancellationToken = default,
        IReadOnlyList<DjVuBookmark>? preservedBookmarks = null) {

        if (document == null) {
            throw new ArgumentNullException(nameof(document));
        }
        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        if (encoder == null) {
            throw new ArgumentNullException(nameof(encoder));
        }

        var warnings = new List<string>();
        tree.RefreshPageIndices();
        tree.Validate(tree.EnumeratePages().Count(), allowEmptyFolders: true);

        var pageMetadata = new List<Dictionary<string, string>>();
        using (var stream = new MemoryStream(document, writable: false))
        using (DjVuDocument source = DjVuDocument.Open(stream)) {
            if (source.PageCount != tree.EnumeratePages().Count()) {
                throw new InvalidOperationException(
                    "The tree page count does not match the document page count.");
            }
            for (int i = 0; i < source.PageCount; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                pageMetadata.Add(new Dictionary<string, string>(
                    source.GetPageMetadata(i),
                    StringComparer.Ordinal));
            }
        }

        string manifest = ArchiveManifestSerializer.Serialize(tree);
        var desired = new List<Dictionary<string, string>>(pageMetadata.Count);
        var changed = new List<int>();
        int index = 0;
        foreach (ArchivePage page in tree.EnumeratePages()) {
            cancellationToken.ThrowIfCancellationRequested();
            Dictionary<string, string> values = CreateDesiredMetadata(
                page,
                index,
                pageMetadata[index],
                documentMetadata,
                manifest);
            desired.Add(values);
            if (!MetadataEquals(pageMetadata[index], values)) {
                changed.Add(index);
            }
            index++;
        }
        if (changed.Count == 1) {
            int pageIndex = changed[0];
            document = encoder.SetMetadata(
                document,
                pageIndex,
                desired[pageIndex],
                encodeOptions);
        } else if (changed.Count > 1 && DjVuPageContainer.TryReadPages(document, out byte[][] pages)) {
            foreach (int pageIndex in changed) {
                cancellationToken.ThrowIfCancellationRequested();
                pages[pageIndex] = encoder.SetMetadata(
                    pages[pageIndex],
                    desired[pageIndex],
                    encodeOptions);
            }
            document = pages.Length == 1
                ? pages[0]
                : encoder.EncodeDocument(pages, encodeOptions);
        } else {
            foreach (int pageIndex in changed) {
                cancellationToken.ThrowIfCancellationRequested();
                document = encoder.SetMetadata(
                    document,
                    pageIndex,
                    desired[pageIndex],
                    encodeOptions);
            }
        }

        try {
            document = encoder.SetBookmarks(
                document,
                ArchiveOutlineBuilder.Build(tree, preservedBookmarks),
                encodeOptions);
        } catch (Exception exception) when (
            exception is DjVuException
            || exception is ArgumentException
            || exception is InvalidOperationException) {
            if (requireOutline) {
                throw;
            }
            warnings.Add("The document outline could not be written: " + exception.Message);
        }

        return new ArchiveWriteResult(document, warnings);
    }

    internal static Dictionary<string, string> CreateDesiredMetadata(
        ArchivePage page,
        int pageIndex,
        IReadOnlyDictionary<string, string> existing,
        IReadOnlyDictionary<string, string>? documentMetadata,
        string manifest) {

        var values = new Dictionary<string, string>(existing, StringComparer.Ordinal);
        values[ArchiveManifestSerializer.PagePathMetadataKey] = page.OriginalPath;
        if (pageIndex == 0) {
            if (documentMetadata != null) {
                foreach (KeyValuePair<string, string> item in documentMetadata) {
                    if (string.Equals(item.Key, ArchiveManifestSerializer.TreeMetadataKey, StringComparison.Ordinal)
                        || string.Equals(item.Key, ArchiveManifestSerializer.PagePathMetadataKey, StringComparison.Ordinal)) {
                        continue;
                    }
                    values[item.Key] = item.Value;
                }
            }
            values[ArchiveManifestSerializer.TreeMetadataKey] = manifest;
        }
        return values;
    }

    internal static bool MetadataEquals(
        IReadOnlyDictionary<string, string> existing,
        IReadOnlyDictionary<string, string> desired) {

        if (existing.Count != desired.Count) {
            return false;
        }
        foreach (KeyValuePair<string, string> item in desired) {
            if (!existing.TryGetValue(item.Key, out string? value)
                || !string.Equals(value, item.Value, StringComparison.Ordinal)) {
                return false;
            }
        }
        return true;
    }
}
