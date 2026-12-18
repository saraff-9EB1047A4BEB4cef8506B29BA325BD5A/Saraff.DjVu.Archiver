using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Exporting;

public static class MultiPageTiffExporter {

    public static int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        DjVuToTiffOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyList<string>? nodePaths = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        if (!output.CanWrite || !output.CanSeek) {
            throw new ArgumentException("The TIFF output stream must be writable and seekable.", nameof(output));
        }

        options ??= new DjVuToTiffOptions();
        if (options.Layout != TiffOutputLayout.Strips) {
            throw new NotSupportedException("Tiled TIFF output is not supported by this exporter.");
        }

        ArchiveInfo archive = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(archive.Tree, nodePath, pageIndices, nodePaths);
        if (pageIndexes.Count == 0) {
            throw new InvalidOperationException("Не выбрано ни одной страницы для экспорта в TIFF.");
        }
        if (options.MaxPages > 0 && pageIndexes.Count > options.MaxPages) {
            throw new DjVuLimitExceededException(
                $"Выбрано {pageIndexes.Count} страниц, что больше настроенного предельного значения {options.MaxPages}.");
        }
        if (options.WritePageNumber && pageIndexes.Count > ushort.MaxValue) {
            throw new DjVuLimitExceededException(
                $"Выбрано {pageIndexes.Count} страниц, что больше максимума {ushort.MaxValue} для тега TIFF PageNumber.");
        }

        using DjVuDocument document = DocumentAccess.Open(archivePath);
        IProgress<DjVuToTiffProgress>? progressAdapter = progress == null
            ? null
            : new SynchronousProgress<DjVuToTiffProgress>(value => {
                if (value.Stage == DjVuToTiffStage.Completed) {
                    progress.Report(new ArchiveProgress(
                        "tiff",
                        value.OutputPageIndex + 1,
                        value.OutputPageCount,
                        "Страница " + (value.SourcePageIndex + 1)));
                }
            });
        var converter = new DjVuToTiffConverter(options);
        converter.ConvertPages(
            document,
            pageIndexes,
            output,
            options,
            cancellationToken,
            progressAdapter);
        return pageIndexes.Count;
    }

    private static IReadOnlyList<int> ResolvePages(
        ArchiveTree tree,
        string? nodePath,
        IReadOnlyList<int>? pageIndices,
        IReadOnlyList<string>? nodePaths) {

        tree.RefreshPageIndices();
        if (pageIndices != null) {
            var pages = tree.EnumeratePages().ToDictionary(page => page.PageIndex);
            foreach (int index in pageIndices) {
                if (!pages.ContainsKey(index)) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndices));
                }
            }
            return pageIndices.Distinct().ToArray();
        }
        if (nodePaths is { Count: > 0 }) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    nodePaths,
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    new[] { nodePath! },
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        return tree.EnumeratePages().Select(page => page.PageIndex).ToArray();
    }

    private sealed class SynchronousProgress<T> : IProgress<T> {

        private readonly Action<T> _report;

        public SynchronousProgress(Action<T> report) {
            this._report = report;
        }

        public void Report(T value) {
            this._report(value);
        }
    }
}
