using System;
using System.Collections.Generic;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Extraction;

public interface IArchiveExtractor {
    ArchiveExtractionResult Extract(
        Archives.ArchiveInfo info,
        ExtractionPlan plan,
        ArchiveExtractionFormat format,
        DjVuEncoderOptions? encoderOptions = null,
        DjVuToTiffOptions? tiffOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public sealed class ArchiveExtractorAdapter : IArchiveExtractor {
    public ArchiveExtractionResult Extract(
        Archives.ArchiveInfo info,
        ExtractionPlan plan,
        ArchiveExtractionFormat format,
        DjVuEncoderOptions? encoderOptions = null,
        DjVuToTiffOptions? tiffOptions = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveExtractor.Extract(info, plan, format, encoderOptions, tiffOptions, cancellationToken, progress);
}
