using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Tiff;
using Saraff.Tiff;
using Saraff.Tiff.Core;

namespace Saraff.DjVu.Archiver.Exporting;

public static class MultiPageTiffExporter {

    public static int Export(
        string archivePath,
        Stream output,
        string? nodePath = null,
        IReadOnlyList<int>? pageIndices = null,
        DjVuToTiffOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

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
        IReadOnlyList<int> pageIndexes = ResolvePages(archive.Tree, nodePath, pageIndices);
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
        using TiffWriter writer = TiffWriter.Create(output, new TiffWriterOptions {
            LeaveOpen = true,
            ByteOrder = options.BigEndian ? TiffByteOrder.BigEndian : TiffByteOrder.LittleEndian,
            Codecs = options.Codecs,
            BaseOffset = options.BaseOffset,
        });

        TiffHandle owner = writer.WriteHeader();
        int count = 0;
        foreach (int pageIndex in pageIndexes) {
            cancellationToken.ThrowIfCancellationRequested();
            DjVuBitmap bitmap = Render(
                document,
                pageIndex,
                options,
                cancellationToken,
                out TiffOrientation orientation);
            Dictionary<string, string> metadata = ReadMetadata(document.GetDocumentMetadata);
            MergeMetadata(metadata, ReadMetadata(() => document.GetPageMetadata(pageIndex)));
            DjVuTiffTags? tagValues = DjVuTiffTags.FromMetadata(metadata);
            owner = WritePage(
                writer,
                owner,
                bitmap,
                options,
                count,
                pageIndexes.Count,
                orientation,
                tagValues);
            count++;
            progress?.Report(new ArchiveProgress("tiff", count, pageIndexes.Count, "Страница " + (pageIndex + 1)));
        }
        writer.Flush();
        return count;
    }

    private static IReadOnlyList<int> ResolvePages(
        ArchiveTree tree,
        string? nodePath,
        IReadOnlyList<int>? pageIndices) {

        tree.RefreshPageIndices();
        if (pageIndices != null) {
            var pages = tree.EnumeratePages().ToDictionary(page => page.PageIndex);
            foreach (int index in pageIndices) {
                if (!pages.ContainsKey(index)) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndices));
                }
            }
            return pageIndices.Distinct().OrderBy(index => index).ToArray();
        }
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            ArchiveNode? node = tree.FindNode(nodePath!);
            if (node == null) {
                throw new InvalidOperationException("Узел архива не найден: " + nodePath);
            }
            return node switch {
                ArchivePage page => new[] { page.PageIndex },
                ArchiveFolder folder => tree.EnumeratePages(folder).Select(page => page.PageIndex).ToArray(),
                _ => Array.Empty<int>(),
            };
        }
        return tree.EnumeratePages().Select(page => page.PageIndex).ToArray();
    }

    private static DjVuBitmap Render(
        DjVuDocument document,
        int pageIndex,
        DjVuToTiffOptions options,
        CancellationToken cancellationToken,
        out TiffOrientation orientation) {

        DjVuPage page = document.OpenPage(pageIndex);
        bool preserve = options.OrientationHandling == DjVuOrientationHandling.Preserve;
        orientation = preserve
            ? FromDjVuRotation(page.Info.Rotation)
            : TiffOrientation.TOPLEFT;
        bool bilevel = options.PixelFormat == DjVuTiffPixelFormat.Bilevel
            || options.RenderMode == DjVuRenderMode.MaskOnly
            || options.RenderMode == DjVuRenderMode.Black
            || (options.PixelFormat == DjVuTiffPixelFormat.Auto && page.Type == DjVuPageType.Bitonal);
        bool gray = options.PixelFormat == DjVuTiffPixelFormat.Grey8;

        DjVuRenderMode mode;
        if (bilevel) {
            mode = options.RenderMode == DjVuRenderMode.Black || page.Type != DjVuPageType.Bitonal
                ? DjVuRenderMode.Black
                : DjVuRenderMode.MaskOnly;
        } else {
            mode = options.RenderMode;
        }

        int dpi = options.Dpi > 0 ? options.Dpi : page.Info.Dpi;
        if (dpi <= 0) {
            dpi = 300;
        } else if (dpi < 25) {
            dpi = 25;
        } else if (dpi > 6000) {
            dpi = 6000;
        }

        return document.RenderPage(pageIndex, new DjVuRenderOptions {
            Mode = mode,
            PixelFormat = bilevel
                ? DjVuPixelFormat.BilevelMsb
                : gray ? DjVuPixelFormat.Grey8 : DjVuPixelFormat.Rgb24,
            Rotation = DjVuRotation.None,
            ApplyInitialRotation = !preserve,
            Dpi = dpi,
            MaxPixels = options.MaxPixels,
            CancellationToken = cancellationToken,
        });
    }

    private static TiffOrientation FromDjVuRotation(DjVuRotation rotation) {
        return rotation switch {
            DjVuRotation.None => TiffOrientation.TOPLEFT,
            DjVuRotation.Rotate90 => TiffOrientation.LEFTBOT,
            DjVuRotation.Rotate180 => TiffOrientation.BOTRIGHT,
            DjVuRotation.Rotate270 => TiffOrientation.RIGHTTOP,
            _ => TiffOrientation.TOPLEFT,
        };
    }

    private static TiffHandle WritePage(
        TiffWriter writer,
        TiffHandle owner,
        DjVuBitmap bitmap,
        DjVuToTiffOptions options,
        int pageIndex,
        int pageCount,
        TiffOrientation orientation,
        DjVuTiffTags? tagValues) {

        DjVuPixelFormat format = bitmap.PixelFormat;
        bool bilevel = format == DjVuPixelFormat.BilevelMsb || format == DjVuPixelFormat.BilevelLsb;
        bool gray = format == DjVuPixelFormat.Grey8;
        bool rgb = format == DjVuPixelFormat.Rgb24 || format == DjVuPixelFormat.Bgr24;
        if (!bilevel && !gray && !rgb) {
            throw new NotSupportedException($"Unsupported bitmap pixel format {format}.");
        }

        TiffCompression compression = options.Compression;
        if (!IsSupportedCompression(compression, bilevel)) {
            throw new NotSupportedException(
                $"Compression '{(ushort)compression}' is not supported for this raster format.");
        }
        if (!writer.Codecs.Contains(compression)) {
            throw new NotSupportedException(
                $"No TIFF codec is registered for compression '{(ushort)compression}'. "
                + "Register Saraff.Tiff.Compression.Ccitt codecs through TiffDjVuCodecs.CreateRegistry().");
        }

        bool planar = options.PlanarConfiguration == TiffPlanarConfig.SEPARATE;
        if (planar && !rgb) {
            throw new NotSupportedException(
                "PlanarConfiguration = SEPARATE is supported only for RGB pages.");
        }

        int rowStride = GetRowStride(bitmap.Width, format);
        if (!planar && options.MaxPageBytes > 0) {
            long pageBytes = (long)rowStride * bitmap.Height;
            if (pageBytes > options.MaxPageBytes) {
                throw new DjVuLimitExceededException(
                    $"TIFF-страница требует {pageBytes} байт, что больше настроенного предела {options.MaxPageBytes}.");
            }
        }

        int rowsPerStrip = ResolveRowsPerStrip(options, rowStride, bitmap.Height);
        int stripsPerPlane = checked((int)(((long)bitmap.Height + rowsPerStrip - 1) / rowsPerStrip));
        int stripCount = checked(stripsPerPlane * (planar ? 3 : 1));
        var offsets = new List<TiffHandle>(stripCount);
        var byteCounts = new List<uint>(stripCount);

        if (planar) {
            byte[][] planes = {
                CreatePlane(bitmap, format, 0),
                CreatePlane(bitmap, format, 1),
                CreatePlane(bitmap, format, 2),
            };
            for (int plane = 0; plane < 3; plane++) {
                for (int strip = 0; strip < stripsPerPlane; strip++) {
                    int sourceRow = strip * rowsPerStrip;
                    int rows = Math.Min(rowsPerStrip, bitmap.Height - sourceRow);
                    byte[] data = CreatePlaneStrip(planes[plane], bitmap.Width, sourceRow, rows);
                    TiffCodecContext context = CreateContext(
                        writer,
                        bitmap,
                        format,
                        compression,
                        rowsPerStrip,
                        options.Predictor,
                        rows,
                        plane * stripsPerPlane + strip,
                        options.T4Options,
                        options.T6Options,
                        samplesPerPixel: 1,
                        planarConfiguration: TiffPlanarConfig.SEPARATE);
                    long start = writer.BaseStream.Position;
                    TiffHandle handle = compression == TiffCompression.NONE
                        ? writer.WriteData(data)
                        : writer.WriteData(data, compression, context);
                    long end = writer.BaseStream.Position;
                    offsets.Add(handle);
                    byteCounts.Add(checked((uint)(end - start)));
                }
            }
        } else {
            int sourceRow = 0;
            for (int strip = 0; strip < stripCount; strip++) {
                int rows = Math.Min(rowsPerStrip, bitmap.Height - sourceRow);
                byte[] data = CreateStrip(bitmap, format, sourceRow, rows, rowStride);
                TiffCodecContext context = CreateContext(
                    writer,
                    bitmap,
                    format,
                    compression,
                    rowsPerStrip,
                    options.Predictor,
                    rows,
                    strip,
                    options.T4Options,
                    options.T6Options);
                long start = writer.BaseStream.Position;
                TiffHandle handle = compression == TiffCompression.NONE
                    ? writer.WriteData(data)
                    : writer.WriteData(data, compression, context);
                long end = writer.BaseStream.Position;
                offsets.Add(handle);
                byteCounts.Add(checked((uint)(end - start)));
                sourceRow += rows;
            }
        }

        int dpi = ResolveDpi(bitmap, options);
        var tags = new Collection<ITag> {
            Tag<uint>.Create(TiffTags.ImageWidth, (uint)bitmap.Width),
            Tag<uint>.Create(TiffTags.ImageLength, (uint)bitmap.Height),
            Tag<TiffCompression>.Create(TiffTags.Compression, compression),
            Tag<TiffPhotoMetric>.Create(TiffTags.PhotometricInterpretation, GetPhotometric(format)),
            Tag<TiffOrientation>.Create(TiffTags.Orientation, orientation),
            Tag<ushort>.Create(TiffTags.SamplesPerPixel, rgb ? (ushort)3 : (ushort)1),
            Tag<TiffRational>.Create(TiffTags.XResolution, new TiffRational(dpi, 1)),
            Tag<TiffRational>.Create(TiffTags.YResolution, new TiffRational(dpi, 1)),
            Tag<TiffResolutionUnit>.Create(TiffTags.ResolutionUnit, TiffResolutionUnit.INCH),
            Tag<TiffFillOrder>.Create(TiffTags.FillOrder, TiffFillOrder.MSB2LSB),
            Tag<TiffPlanarConfig>.Create(
                TiffTags.PlanarConfiguration,
                planar ? TiffPlanarConfig.SEPARATE : TiffPlanarConfig.CONTIG),
            Tag<string>.Create(
                TiffTags.Software,
                string.IsNullOrWhiteSpace(tagValues?.Software)
                    ? "Saraff.DjVu.Tiff"
                    : tagValues!.Software!),
        };
        if (tagValues != null) {
            if (!string.IsNullOrWhiteSpace(tagValues.DocumentName)) {
                tags.Add(Tag<string>.Create(TiffTags.DocumentName, tagValues.DocumentName!));
            }
            if (!string.IsNullOrWhiteSpace(tagValues.ImageDescription)) {
                tags.Add(Tag<string>.Create(TiffTags.ImageDescription, tagValues.ImageDescription!));
            }
            if (!string.IsNullOrWhiteSpace(tagValues.Artist)) {
                tags.Add(Tag<string>.Create(TiffTags.Artist, tagValues.Artist!));
            }
            if (!string.IsNullOrWhiteSpace(tagValues.DateTime)) {
                tags.Add(Tag<string>.Create(TiffTags.DateTime, tagValues.DateTime!));
            }
        }
        tags.Add(Tag<TiffHandle>.Create(TiffTags.StripOffsets, offsets.ToArray()));
        tags.Add(Tag<uint>.Create(TiffTags.RowsPerStrip, (uint)rowsPerStrip));
        tags.Add(Tag<uint>.Create(TiffTags.StripByteCounts, byteCounts.ToArray()));
        if (rgb) {
            tags.Add(Tag<ushort>.Create(TiffTags.BitsPerSample, 8, 8, 8));
        } else {
            tags.Add(Tag<ushort>.Create(TiffTags.BitsPerSample, bilevel ? (ushort)1 : (ushort)8));
        }
        if (options.Predictor && !bilevel && (compression == TiffCompression.LZW
            || compression == TiffCompression.ADOBE_DEFLATE
            || compression == TiffCompression.DEFLATE)) {
            tags.Add(Tag<TiffPredictor>.Create(TiffTags.Predictor, TiffPredictor.HORIZONTAL));
        }
        if (compression == TiffCompression.CCITTFAX3) {
            tags.Add(Tag<TiffGroup4Options>.Create(TiffTags.T4Options, options.T4Options));
        } else if (compression == TiffCompression.CCITTFAX4) {
            tags.Add(Tag<TiffGroup6Options>.Create(TiffTags.T6Options, options.T6Options));
        }
        if (pageCount > 1) {
            tags.Add(Tag<TiffNewSubFileType>.Create(TiffTags.NewSubfileType, TiffNewSubFileType.PAGE));
            if (options.WritePageNumber) {
                if (pageCount > ushort.MaxValue) {
                    throw new DjVuLimitExceededException(
                        "Число страниц слишком велико для тега TIFF PageNumber.");
                }
                tags.Add(Tag<ushort>.Create(
                    TiffTags.PageNumber,
                    checked((ushort)(pageIndex + 1)),
                    checked((ushort)pageCount)));
            }
        }

        try {
            return writer.WriteImageFileDirectory(owner, tags);
        } finally {
            foreach (TiffHandle handle in offsets) {
                handle.Dispose();
            }
        }
    }

    private static bool IsSupportedCompression(TiffCompression compression, bool bilevel) {
        switch (compression) {
            case TiffCompression.NONE:
            case TiffCompression.PACKBITS:
            case TiffCompression.LZW:
            case TiffCompression.ADOBE_DEFLATE:
            case TiffCompression.DEFLATE:
                return true;
            case TiffCompression.CCITTRLE:
            case TiffCompression.CCITTRLEW:
            case TiffCompression.CCITTFAX3:
            case TiffCompression.CCITTFAX4:
                return bilevel;
            default:
                return false;
        }
    }

    private static int GetRowStride(int width, DjVuPixelFormat format) {
        switch (format) {
            case DjVuPixelFormat.BilevelMsb:
            case DjVuPixelFormat.BilevelLsb:
                return (width + 7) / 8;
            case DjVuPixelFormat.Grey8:
                return width;
            default:
                return checked(width * 3);
        }
    }

    private static TiffPhotoMetric GetPhotometric(DjVuPixelFormat format) {
        switch (format) {
            case DjVuPixelFormat.BilevelMsb:
            case DjVuPixelFormat.BilevelLsb:
                return TiffPhotoMetric.WhiteIsZero;
            case DjVuPixelFormat.Grey8:
                return TiffPhotoMetric.BlackIsZero;
            default:
                return TiffPhotoMetric.RGB;
        }
    }

    private static int ResolveRowsPerStrip(DjVuToTiffOptions options, int rowStride, int height) {
        if (options.RowsPerStrip > 0) {
            if (options.RowsPerStrip > int.MaxValue) {
                throw new ArgumentOutOfRangeException(nameof(options), "RowsPerStrip is too large.");
            }
            int explicitRows = (int)options.RowsPerStrip;
            if (options.MaxStripBytes > 0 && (long)explicitRows * rowStride > options.MaxStripBytes) {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "RowsPerStrip produces a strip larger than MaxStripBytes.");
            }
            return Math.Min(explicitRows, height);
        }
        if (options.MaxStripBytes <= 0) {
            return height;
        }
        long rows = options.MaxStripBytes / rowStride;
        if (rows < 1) {
            rows = 1;
        }
        if (rows > height) {
            rows = height;
        }
        return (int)rows;
    }

    private static TiffCodecContext CreateContext(
        TiffWriter writer,
        DjVuBitmap bitmap,
        DjVuPixelFormat format,
        TiffCompression compression,
        int rowsPerStrip,
        bool predictor,
        int rowsInStrip,
        int stripIndex,
        TiffGroup4Options t4Options,
        TiffGroup6Options t6Options,
        int? samplesPerPixel = null,
        TiffPlanarConfig? planarConfiguration = null) {

        bool bilevel = format == DjVuPixelFormat.BilevelMsb || format == DjVuPixelFormat.BilevelLsb;
        bool rgb = format == DjVuPixelFormat.Rgb24 || format == DjVuPixelFormat.Bgr24;
        var tags = new Dictionary<TiffTags, object> {
            [TiffTags.ImageWidth] = bitmap.Width,
            [TiffTags.ImageLength] = bitmap.Height,
            [TiffTags.BitsPerSample] = bilevel ? new[] { 1 } : rgb ? new[] { 8, 8, 8 } : new[] { 8 },
            [TiffTags.SamplesPerPixel] = samplesPerPixel ?? (rgb ? 3 : 1),
            [TiffTags.PlanarConfiguration] = planarConfiguration ?? TiffPlanarConfig.CONTIG,
            [TiffTags.RowsPerStrip] = rowsPerStrip,
            [TiffTags.FillOrder] = TiffFillOrder.MSB2LSB,
        };
        if (predictor && !bilevel && (compression == TiffCompression.LZW
            || compression == TiffCompression.ADOBE_DEFLATE
            || compression == TiffCompression.DEFLATE)) {
            tags[TiffTags.Predictor] = TiffPredictor.HORIZONTAL;
        }
        if (compression == TiffCompression.CCITTFAX3) {
            tags[TiffTags.T4Options] = t4Options;
        } else if (compression == TiffCompression.CCITTFAX4) {
            tags[TiffTags.T6Options] = t6Options;
        }
        return new TiffCodecContext(
            writer.ByteOrder,
            tags,
            0,
            new TiffCodecBlockInfo(rowsInStrip, stripIndex));
    }

    private static byte[] CreatePlane(DjVuBitmap bitmap, DjVuPixelFormat format, int plane) {
        var data = new byte[checked(bitmap.Width * bitmap.Height)];
        for (int y = 0; y < bitmap.Height; y++) {
            int sourceRow = y * bitmap.Stride;
            int destinationRow = y * bitmap.Width;
            for (int x = 0; x < bitmap.Width; x++) {
                int channel = format == DjVuPixelFormat.Bgr24 ? 2 - plane : plane;
                data[destinationRow + x] = bitmap.Data[sourceRow + x * 3 + channel];
            }
        }
        return data;
    }

    private static byte[] CreatePlaneStrip(byte[] plane, int width, int sourceRow, int rows) {
        var data = new byte[checked(width * rows)];
        Buffer.BlockCopy(plane, sourceRow * width, data, 0, data.Length);
        return data;
    }

    private static byte[] CreateStrip(
        DjVuBitmap bitmap,
        DjVuPixelFormat format,
        int sourceRow,
        int rows,
        int rowStride) {

        var data = new byte[checked(rowStride * rows)];
        for (int row = 0; row < rows; row++) {
            int sourceOffset = (sourceRow + row) * bitmap.Stride;
            int destinationOffset = row * rowStride;
            if (format == DjVuPixelFormat.BilevelMsb) {
                Buffer.BlockCopy(bitmap.Data, sourceOffset, data, destinationOffset, rowStride);
                int usedBits = bitmap.Width & 7;
                if (usedBits != 0 && rowStride > 0) {
                    data[destinationOffset + rowStride - 1] &= (byte)(0xFF << (8 - usedBits));
                }
            } else if (format == DjVuPixelFormat.BilevelLsb) {
                for (int x = 0; x < bitmap.Width; x++) {
                    if ((bitmap.Data[sourceOffset + (x >> 3)] & (1 << (x & 7))) != 0) {
                        data[destinationOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            } else if (format == DjVuPixelFormat.Bgr24) {
                for (int x = 0; x < bitmap.Width; x++) {
                    int source = sourceOffset + x * 3;
                    int destination = destinationOffset + x * 3;
                    data[destination] = bitmap.Data[source + 2];
                    data[destination + 1] = bitmap.Data[source + 1];
                    data[destination + 2] = bitmap.Data[source];
                }
            } else {
                Buffer.BlockCopy(bitmap.Data, sourceOffset, data, destinationOffset, rowStride);
            }
        }
        return data;
    }

    private static int ResolveDpi(DjVuBitmap bitmap, DjVuToTiffOptions options) {
        int dpi = bitmap.Dpi > 0 ? bitmap.Dpi : options.Dpi > 0 ? options.Dpi : 300;
        if (dpi < 25) {
            dpi = 25;
        } else if (dpi > 6000) {
            dpi = 6000;
        }
        return dpi;
    }

    private static Dictionary<string, string> ReadMetadata(Func<IReadOnlyDictionary<string, string>> reader) {
        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        try {
            IReadOnlyDictionary<string, string>? metadata = reader();
            if (metadata != null) {
                foreach (KeyValuePair<string, string> pair in metadata) {
                    copy[pair.Key] = pair.Value;
                }
            }
        } catch (Exception) {
        }
        return copy;
    }

    private static void MergeMetadata(
        Dictionary<string, string> target,
        IReadOnlyDictionary<string, string>? source) {

        if (source == null) {
            return;
        }
        foreach (KeyValuePair<string, string> pair in source) {
            target[pair.Key] = pair.Value;
        }
    }
}
