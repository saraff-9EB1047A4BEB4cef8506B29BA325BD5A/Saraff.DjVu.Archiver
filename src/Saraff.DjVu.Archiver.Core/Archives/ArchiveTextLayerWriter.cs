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
}
