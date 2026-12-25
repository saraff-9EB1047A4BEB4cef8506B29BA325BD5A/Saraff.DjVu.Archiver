using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Exporting;

public interface IMultiPageTiffExporter {
    int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        DjVuToTiffOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyList<string>? nodePaths = null);
}

public sealed class MultiPageTiffExporterAdapter : IMultiPageTiffExporter {
    public int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        DjVuToTiffOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyList<string>? nodePaths = null) =>
        MultiPageTiffExporter.Export(archivePath, output, nodePath, pageIndices, options, cancellationToken, progress, nodePaths);
}
