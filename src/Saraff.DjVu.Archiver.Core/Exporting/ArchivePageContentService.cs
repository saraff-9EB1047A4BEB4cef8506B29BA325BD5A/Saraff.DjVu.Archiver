using System;
using System.Buffers;
using System.IO;
using System.Text;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Exporting;

/// <summary>
/// Raster formats supported for page content of a mounted virtual file system.
/// </summary>
public enum ArchivePageImageFormat {
    Png,
    Jpeg,
    Bmp,
    WebP,
    Tiff,
}

/// <summary>
/// Lazily reads standalone DjVu pages and renders page content from an archive.
/// </summary>
public sealed class ArchivePageContentService : IDisposable {

    private static readonly byte[] StandaloneMagic = { 0x41, 0x54, 0x26, 0x54 };

    private readonly ArchiveInfo info;
    private readonly object syncRoot = new();
    private DjVuBundledLayout? bundledLayout;
    private bool bundledLayoutLoaded;
    private DjVuIndirectLayout? indirectLayout;
    private bool indirectLayoutLoaded;
    private bool disposed;

    /// <summary>
    /// Initializes a content service for a previously inspected archive.
    /// </summary>
    public ArchivePageContentService(ArchiveInfo info) {
        this.info = info ?? throw new ArgumentNullException(nameof(info));
    }

    /// <summary>
    /// Tries to compute the exact size of a standalone page without decoding it.
    /// Returns <see langword="null"/> when materialization is required.
    /// </summary>
    public long? TryGetStandalonePageSize(int pageIndex) {
        this.ValidatePageIndex(pageIndex);
        if (this.TryGetBundledLayout(out DjVuBundledLayout? bundled)) {
            return StandaloneMagic.Length + bundled!.GetPageRange(pageIndex).Length;
        }
        if (this.TryGetIndirectLayout(out DjVuIndirectLayout? indirect)) {
            if (!this.IndirectPageNeedsMaterialization(indirect!, pageIndex)) {
                try {
                    return new FileInfo(indirect!.Entries[pageIndex].FilePath).Length;
                } catch (Exception exception) when (
                    exception is IOException
                    || exception is UnauthorizedAccessException) {
                    return null;
                }
            }
        }
        if (this.info.PageCount == 1 && !this.info.IsIndirect) {
            try {
                return new FileInfo(this.info.Path).Length;
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException) {
                return null;
            }
        }
        return null;
    }

    /// <summary>
    /// Writes a standalone single-page DjVu document to the output stream.
    /// The page is copied without re-encoding where the container allows it.
    /// </summary>
    public void WriteStandalonePage(
        int pageIndex,
        Stream output,
        CancellationToken cancellationToken = default) {

        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        this.ValidatePageIndex(pageIndex);
        this.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        if (this.TryGetBundledLayout(out DjVuBundledLayout? bundled)) {
            DjVuPageRange range = bundled!.GetPageRange(pageIndex);
            output.Write(StandaloneMagic, 0, StandaloneMagic.Length);
            using FileStream source = OpenSharedRead(this.info.Path);
            source.Seek(range.Offset, SeekOrigin.Begin);
            CopyRange(source, output, range.Length, cancellationToken);
            return;
        }
        if (this.TryGetIndirectLayout(out DjVuIndirectLayout? indirect)) {
            byte[] page = indirect!.ReadStandalonePage(pageIndex);
            if (DjVuIff.ContainsInclude(page)) {
                if (!DjVuIff.TryMaterializePage(page, indirect.ResolveComponent, out byte[] materialized)) {
                    throw new InvalidDataException(
                        "A page dependency could not be resolved for page " + (pageIndex + 1).ToString() + ".");
                }
                page = materialized;
            }
            output.Write(page, 0, page.Length);
            return;
        }
        if (this.info.PageCount == 1 && !this.info.IsIndirect) {
            using FileStream source = OpenSharedRead(this.info.Path);
            source.CopyTo(output);
            return;
        }

        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] extracted = encoder.ExtractPage(
            this.info.Path,
            pageIndex,
            new DjVuEncodeOptions { CancellationToken = cancellationToken });
        output.Write(extracted, 0, extracted.Length);
    }

    /// <summary>
    /// Renders a page into the requested raster format and writes it to the output stream.
    /// </summary>
    public void WriteRenderedPage(
        int pageIndex,
        Stream output,
        ArchivePageImageFormat format,
        int dpi,
        int jpegQuality = 90,
        CancellationToken cancellationToken = default) {

        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        this.ValidatePageIndex(pageIndex);
        if (dpi < 25 || dpi > 6000) {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI must be between 25 and 6000.");
        }
        if (jpegQuality < 1 || jpegQuality > 100) {
            throw new ArgumentOutOfRangeException(nameof(jpegQuality), "JPEG quality must be between 1 and 100.");
        }
        this.ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();

        using DjVuDocument document = DocumentAccess.Open(this.info.Path);
        if (format == ArchivePageImageFormat.Tiff) {
            var converter = new DjVuToTiffConverter(new DjVuToTiffOptions { Dpi = dpi });
            converter.ConvertPage(
                document,
                pageIndex,
                output,
                new DjVuToTiffOptions {
                    Dpi = dpi,
                    Layout = TiffOutputLayout.Strips,
                },
                cancellationToken);
            return;
        }

        DjVuBitmap bitmap = document.RenderPage(pageIndex, new DjVuRenderOptions {
            PixelFormat = DjVuPixelFormat.Rgb24,
            Dpi = dpi,
            Timeout = TimeSpan.FromMinutes(2),
            CancellationToken = cancellationToken,
        });
        RasterImageFormat rasterFormat = format switch {
            ArchivePageImageFormat.Png => RasterImageFormat.Png,
            ArchivePageImageFormat.Jpeg => RasterImageFormat.Jpeg,
            ArchivePageImageFormat.Bmp => RasterImageFormat.Bmp,
            ArchivePageImageFormat.WebP => RasterImageFormat.WebP,
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };
        SkiaPageImageEncoder.Encode(bitmap, output, rasterFormat, jpegQuality);
    }

    /// <inheritdoc/>
    public void Dispose() {
        lock (this.syncRoot) {
            this.disposed = true;
            this.bundledLayout = null;
            this.indirectLayout = null;
        }
    }

    private bool TryGetBundledLayout(out DjVuBundledLayout? layout) {
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            if (!this.bundledLayoutLoaded) {
                this.bundledLayoutLoaded = true;
                if (!this.info.IsIndirect
                    && DjVuBundledLayout.TryRead(this.info.Path, this.info.PageCount, out DjVuBundledLayout? loaded)) {
                    this.bundledLayout = loaded;
                }
            }
            layout = this.bundledLayout;
            return layout != null;
        }
    }

    private bool TryGetIndirectLayout(out DjVuIndirectLayout? layout) {
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            if (!this.indirectLayoutLoaded) {
                this.indirectLayoutLoaded = true;
                if (this.info.IsIndirect
                    && DjVuIndirectLayout.TryRead(
                        this.info.Path,
                        this.info.PageCount,
                        out DjVuIndirectLayout? loaded)) {
                    this.indirectLayout = loaded;
                }
            }
            layout = this.indirectLayout;
            return layout != null;
        }
    }

    /// <summary>
    /// Builds a lightweight content identity for standalone page sources that live
    /// outside the main archive file (indirect components).
    /// </summary>
    public string? TryGetStandalonePageFingerprint(int pageIndex) {
        this.ValidatePageIndex(pageIndex);
        if (this.TryGetBundledLayout(out _)) {
            return null;
        }
        if (this.TryGetIndirectLayout(out DjVuIndirectLayout? indirect)) {
            try {
                DjVuIndirectEntry entry = indirect!.Entries[pageIndex];
                var builder = new StringBuilder();
                AppendFileFingerprint(builder, entry.FilePath);
                using (FileStream stream = OpenSharedRead(entry.FilePath)) {
                    if (DjVuIff.TryGetIncludeReferences(stream, out System.Collections.Generic.List<string> references)) {
                        foreach (string reference in references) {
                            if (indirect.TryResolveComponentPath(reference, out string componentPath)) {
                                AppendFileFingerprint(builder, componentPath);
                            } else {
                                builder.Append("missing:").Append(reference).Append('|');
                            }
                        }
                    }
                }
                return builder.ToString();
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException
                || exception is NotSupportedException
                || exception is InvalidDataException) {
                return null;
            }
        }
        if (this.info.PageCount == 1 && !this.info.IsIndirect) {
            try {
                var builder = new StringBuilder();
                AppendFileFingerprint(builder, this.info.Path);
                return builder.ToString();
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException) {
                return null;
            }
        }
        return null;
    }

    private static void AppendFileFingerprint(StringBuilder builder, string path) {
        var info = new FileInfo(path);
        if (info.Exists) {
            builder.Append(info.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(':')
                .Append(info.LastWriteTimeUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        } else {
            builder.Append("missing");
        }
        builder.Append('|');
    }

    private bool IndirectPageNeedsMaterialization(DjVuIndirectLayout layout, int pageIndex) {
        try {
            using FileStream stream = OpenSharedRead(layout.Entries[pageIndex].FilePath);
            return DjVuIff.ContainsInclude(stream);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is DjVuException) {
            return true;
        }
    }

    private void ValidatePageIndex(int pageIndex) {
        if (pageIndex < 0 || pageIndex >= this.info.PageCount) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
    }

    private void ThrowIfDisposed() {
        if (this.disposed) {
            throw new ObjectDisposedException(nameof(ArchivePageContentService));
        }
    }

    private static FileStream OpenSharedRead(string path) {
        return new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.SequentialScan);
    }

    private static void CopyRange(FileStream source, Stream output, int length, CancellationToken cancellationToken) {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try {
            int remaining = length;
            while (remaining > 0) {
                cancellationToken.ThrowIfCancellationRequested();
                int read = source.Read(buffer, 0, Math.Min(buffer.Length, remaining));
                if (read <= 0) {
                    throw new EndOfStreamException("The archive ended before the page range was read.");
                }
                output.Write(buffer, 0, read);
                remaining -= read;
            }
        } finally {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
