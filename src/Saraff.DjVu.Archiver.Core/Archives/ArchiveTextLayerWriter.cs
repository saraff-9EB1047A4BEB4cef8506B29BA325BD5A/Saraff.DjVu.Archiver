using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the result of writing text layers.
/// </summary>
public sealed record ArchiveTextLayerWriteResult(
    int PageCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Writes OCR/PDF text layers into an existing DjVu archive.
/// </summary>
public static class ArchiveTextLayerWriter {

    /// <summary>
    /// Writes text layers to the specified pages.
    /// </summary>
    public static ArchiveTextLayerWriteResult Apply(
        string archivePath,
        IReadOnlyDictionary<int, DjVuPageText> texts,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        bool forceCompatibilityMode = false) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (texts == null) {
            throw new ArgumentNullException(nameof(texts));
        }
        if (texts.Count == 0) {
            return new ArchiveTextLayerWriteResult(0, Array.Empty<string>());
        }

        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        foreach (int pageIndex in texts.Keys) {
            if (pageIndex < 0 || pageIndex >= info.PageCount) {
                throw new ArgumentOutOfRangeException(nameof(texts), "Некорректный индекс страницы: " + pageIndex);
            }
        }

        EnvironmentReport environment = DjVuEnvironment.Probe();
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var encodeOptions = new DjVuEncodeOptions { CancellationToken = cancellationToken };
        var ordered = texts.OrderBy(item => item.Key).ToArray();

        if (!forceCompatibilityMode) {
            ArchiveTextLayerWriteResult? direct = TryApplyDirectBundled(
                archivePath,
                info,
                ordered,
                encoder,
                encodeOptions,
                cancellationToken,
                progress);
            if (direct != null) {
                return direct;
            }
            ArchiveTextLayerWriteResult? directIndirect = TryApplyDirectIndirect(
                archivePath,
                info,
                ordered,
                encoder,
                encodeOptions,
                cancellationToken,
                progress);
            if (directIndirect != null) {
                return directIndirect;
            }
        }

        if (!info.IsIndirect && !forceCompatibilityMode && environment.IsShimAvailable) {
            byte[] bytes = File.ReadAllBytes(archivePath);
            int done = 0;
            foreach ((int pageIndex, DjVuPageText text) in ordered) {
                cancellationToken.ThrowIfCancellationRequested();
                bytes = encoder.SetPageText(bytes, pageIndex, text, encodeOptions);
                done++;
                progress?.Report(new ArchiveProgress("text", done, ordered.Length, "Страница " + (pageIndex + 1)));
            }
            AtomicFile.WriteAllBytesAllowLocked(archivePath, bytes);
            return new ArchiveTextLayerWriteResult(ordered.Length, Array.Empty<string>());
        }

        bool canCompose = environment.IsShimAvailable || environment.Tools.Any(
            tool => tool.Name == "djvm" && tool.IsAvailable);
        if (!environment.CanExtractPages || !canCompose) {
            throw new InvalidOperationException(
                "Запись текстового слоя в многостраничный DjVu требует native shim "
                + "или DjVuLibre CLI (djvused + djvm). Установите shim или утилиты DjVuLibre.");
        }

        var pageBytes = new List<byte[]>(info.PageCount);
        DocumentAccess.WithReadPath(info.Path, sourcePath => {
            for (int pageIndex = 0; pageIndex < info.PageCount; pageIndex++) {
                cancellationToken.ThrowIfCancellationRequested();
                byte[] page = encoder.ExtractPage(sourcePath, pageIndex, encodeOptions);
                if (texts.TryGetValue(pageIndex, out DjVuPageText? text)) {
                    page = encoder.SetPageText(page, text, encodeOptions);
                    progress?.Report(new ArchiveProgress(
                        "text",
                        pageIndex + 1,
                        info.PageCount,
                        "Страница " + (pageIndex + 1)));
                }
                pageBytes.Add(page);
            }
        });

        byte[] document = info.PageCount == 1
            ? pageBytes[0]
            : encoder.EncodeDocument(pageBytes, encodeOptions);
        IReadOnlyList<DjVuBookmark>? bookmarks = info.ExternalBookmarks == null
            ? null
            : ArchiveBookmarkMapper.RemapBookmarks(
                info.ExternalBookmarks,
                ArchiveBookmarkMapper.CreateIdentityPageMap(info.PageCount),
                ArchiveBookmarkMapper.CreateTargetPageMap(info));
        ArchiveWriteResult writeResult = ArchiveDocumentWriter.Apply(
            document,
            info.Tree,
            encoder,
            encodeOptions,
            info.Metadata,
            requireOutline: false,
            cancellationToken,
            bookmarks);
        AtomicFile.WriteAllBytesAllowLocked(archivePath, writeResult.Document);
        return new ArchiveTextLayerWriteResult(ordered.Length, writeResult.Warnings);
    }

    private static ArchiveTextLayerWriteResult? TryApplyDirectBundled(
        string archivePath,
        ArchiveInfo info,
        IReadOnlyList<KeyValuePair<int, DjVuPageText>> ordered,
        DjVuEncoder encoder,
        DjVuEncodeOptions encodeOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        if (info.IsIndirect || !DjVuShim.IsAvailable) {
            return null;
        }
        byte[] snapshot;
        try {
            snapshot = File.ReadAllBytes(archivePath);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
        if (!DjVuBundledLayout.TryRead(snapshot, info.PageCount, out DjVuBundledLayout? layout)
            || layout == null) {
            return null;
        }
        var outputs = new DjVuOutputPage?[info.PageCount];
        for (int i = 0; i < outputs.Length; i++) {
            outputs[i] = DjVuOutputPage.FromSource(layout.GetPageRange(i));
        }
        using (var sourceStream = new MemoryStream(snapshot, writable: false)) {
            int done = 0;
            foreach (KeyValuePair<int, DjVuPageText> item in ordered) {
                cancellationToken.ThrowIfCancellationRequested();
                int pageIndex = item.Key;
                byte[] page = layout.ReadStandalonePage(sourceStream, pageIndex);
                page = encoder.SetPageText(page, item.Value, encodeOptions);
                if (!DjVuOutputPage.TryFromStandalone(page, out DjVuOutputPage? output)
                    || output == null) {
                    return null;
                }
                outputs[pageIndex] = output;
                done++;
                progress?.Report(new ArchiveProgress(
                    "text",
                    done,
                    ordered.Count,
                    "Страница " + (pageIndex + 1)));
            }
        }
        var pages = new DjVuOutputPage[info.PageCount];
        for (int i = 0; i < pages.Length; i++) {
            if (outputs[i] == null) {
                return null;
            }
            pages[i] = outputs[i]!;
        }
        if (!DjVuBundledPlan.TryCreatePreservingDirectory(
            pages,
            layout.DirmData,
            layout.NavmData,
            out DjVuBundledPlan? plan)
            || plan == null) {
            return null;
        }
        AtomicFile.WriteAllowLocked(archivePath, destination => {
            using var sourceStream = new MemoryStream(snapshot, writable: false);
            DjVuBundledWriter.Write(
                destination,
                sourceStream,
                plan,
                pageWritten: null,
                cancellationToken);
        });
        return new ArchiveTextLayerWriteResult(ordered.Count, Array.Empty<string>());
    }

    private static ArchiveTextLayerWriteResult? TryApplyDirectIndirect(
        string archivePath,
        ArchiveInfo info,
        IReadOnlyList<KeyValuePair<int, DjVuPageText>> ordered,
        DjVuEncoder encoder,
        DjVuEncodeOptions encodeOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        if (!info.IsIndirect
            || !DjVuShim.IsAvailable
            || !DjVuIndirectLayout.TryRead(archivePath, info.PageCount, out DjVuIndirectLayout? layout)
            || layout == null) {
            return null;
        }
        var updated = new Dictionary<int, byte[]>();
        int done = 0;
        foreach (KeyValuePair<int, DjVuPageText> item in ordered) {
            cancellationToken.ThrowIfCancellationRequested();
            int pageIndex = item.Key;
            byte[] page = layout.ReadStandalonePage(pageIndex);
            page = encoder.SetPageText(page, item.Value, encodeOptions);
            if (!DjVuIndirectLayout.DjVuPageFileHeader.TryValidate(page, page.Length, out _)) {
                return null;
            }
            updated[pageIndex] = page;
            done++;
            progress?.Report(new ArchiveProgress(
                "text",
                done,
                ordered.Count,
                "Страница " + (pageIndex + 1)));
        }
        string[] oldNames = layout.Entries.Select(entry => entry.Name).ToArray();
        if (!DjVuIndirectUpdater.TryReplacePages(
            layout,
            updated,
            newNames => RemapOutlineTargets(
                layout.NavmData,
                info.OriginalBookmarks,
                oldNames,
                newNames),
            cancellationToken)) {
            return null;
        }
        return new ArchiveTextLayerWriteResult(ordered.Count, Array.Empty<string>());
    }

    private static byte[]? RemapOutlineTargets(
        byte[]? navmData,
        IReadOnlyList<DjVuBookmark>? bookmarks,
        IReadOnlyList<string> oldNames,
        IReadOnlyList<string> newNames) {

        if (navmData == null || bookmarks == null || bookmarks.Count == 0) {
            return navmData;
        }
        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        int count = Math.Min(oldNames.Count, newNames.Count);
        for (int i = 0; i < count; i++) {
            if (!string.IsNullOrEmpty(oldNames[i]) && !string.IsNullOrEmpty(newNames[i])) {
                mapping[oldNames[i]] = newNames[i];
            }
        }
        if (mapping.Count == 0) {
            return navmData;
        }
        bool changed = false;
        IReadOnlyList<DjVuBookmark> remapped = RemapBookmarks(
            bookmarks,
            mapping,
            ref changed);
        if (!changed) {
            return navmData;
        }
        if (!DjVuShim.TryEncodeOutline(remapped, out byte[] encoded, out string? error)) {
            throw new DjVuException(error ?? "The document outline could not be encoded.");
        }
        return encoded;
    }

    private static IReadOnlyList<DjVuBookmark> RemapBookmarks(
        IReadOnlyList<DjVuBookmark> bookmarks,
        IReadOnlyDictionary<string, string> mapping,
        ref bool changed) {

        var result = new List<DjVuBookmark>(bookmarks.Count);
        foreach (DjVuBookmark bookmark in bookmarks) {
            IReadOnlyList<DjVuBookmark> children = RemapBookmarks(bookmark.Children, mapping, ref changed);
            string target = bookmark.Target ?? "";
            string updated = target;
            if (target.Length > 1 && target[0] == '#') {
                int fragment = target.IndexOf('#', 1);
                string id = fragment < 0
                    ? target.Substring(1)
                    : target.Substring(1, fragment - 1);
                if (mapping.TryGetValue(id, out string? mapped)) {
                    updated = "#" + mapped + (fragment < 0 ? "" : target.Substring(fragment));
                }
            }
            if (!string.Equals(updated, target, StringComparison.Ordinal)) {
                changed = true;
            }
            result.Add(new DjVuBookmark(bookmark.Title, updated, children));
        }
        return result;
    }
}
