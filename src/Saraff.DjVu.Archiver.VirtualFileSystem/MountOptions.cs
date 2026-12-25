using System;
using Saraff.DjVu.Archiver.Exporting;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// Selects how pages are presented in a mounted archive.
/// </summary>
public enum MountView {
    DjVu,
    Original,
    Rendered,
}

/// <summary>
/// Raster format for rendered page content.
/// </summary>
public enum MountImageFormat {
    Png,
    Jpeg,
    Tiff,
    Bmp,
    WebP,
}

/// <summary>
/// Policy used when a write-mode operation would replace an existing page.
/// </summary>
public enum MountConflictPolicy {
    Error,
    Replace,
}

/// <summary>
/// Options for mounting an archive as a read-only virtual file system.
/// </summary>
public sealed record MountOptions {

    public const string DefaultLabel = "SARAFF DjVuFolio";

    /// <summary>
    /// Gets the path to the archive to mount.
    /// </summary>
    public required string ArchivePath { get; init; }

    /// <summary>
    /// Gets an optional drive letter or directory mount point.
    /// When omitted, the platform driver selects a default.
    /// </summary>
    public string? MountPoint { get; init; }

    /// <summary>
    /// Gets the volume label.
    /// </summary>
    public string Label { get; init; } = DefaultLabel;

    /// <summary>
    /// Gets the page presentation mode. Defaults to lossless DjVu pages.
    /// </summary>
    public MountView View { get; init; } = MountView.DjVu;

    /// <summary>
    /// Gets the raster format for <see cref="MountView.Rendered"/>.
    /// </summary>
    public MountImageFormat? Format { get; init; }

    /// <summary>
    /// Gets the DPI selected by the user for <see cref="MountView.Original"/>
    /// and <see cref="MountView.Rendered"/>.
    /// </summary>
    public int? Dpi { get; init; }

    /// <summary>
    /// Gets an optional cache directory.
    /// </summary>
    public string? CacheDirectory { get; init; }

    /// <summary>
    /// Gets the cache size limit in bytes. Zero disables eviction but not caching.
    /// </summary>
    public long CacheLimitBytes { get; init; } = 1024L * 1024L * 1024L;

    /// <summary>
    /// Gets the maximum number of concurrent page materializations.
    /// </summary>
    public int RenderConcurrency { get; init; } = Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>
    /// Enables opt-in write mode (spool + batched archive save).
    /// Write mode currently requires <see cref="MountView.Original"/>.
    /// </summary>
    public bool Writable { get; init; }

    /// <summary>
    /// Allows deleting pages and empty folders in write mode.
    /// </summary>
    public bool AllowDelete { get; init; }

    /// <summary>
    /// Gets the policy for replacing an existing page in write mode.
    /// </summary>
    public MountConflictPolicy ConflictPolicy { get; init; } = MountConflictPolicy.Error;

    /// <summary>
    /// Gets an optional work directory for spool files and the journal.
    /// </summary>
    public string? WorkDirectory { get; init; }

    /// <summary>
    /// Gets the debounce delay before unsaved write changes are persisted.
    /// Zero disables automatic saving (explicit Flush/unmount still saves).
    /// </summary>
    public TimeSpan AutoSaveDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Mounts are read-only unless <see cref="Writable"/> is explicitly enabled.
    /// </summary>
    public bool IsReadOnly => !this.Writable;

    /// <summary>
    /// Validates the options.
    /// </summary>
    public void Validate() {
        if (string.IsNullOrWhiteSpace(this.ArchivePath)) {
            throw new ArgumentException("An archive path is required.", nameof(this.ArchivePath));
        }
        if (!Enum.IsDefined(this.View)) {
            throw new ArgumentOutOfRangeException(nameof(this.View));
        }
        if (this.View == MountView.Rendered && this.Format == null) {
            throw new ArgumentException("--format is required for the rendered view.", nameof(this.Format));
        }
        if (this.Format != null && !Enum.IsDefined(this.Format.Value)) {
            throw new ArgumentOutOfRangeException(nameof(this.Format));
        }
        if (this.View is MountView.Original or MountView.Rendered) {
            if (!this.Dpi.HasValue) {
                throw new ArgumentException("--dpi is required for the original and rendered views.", nameof(this.Dpi));
            }
            if (this.Dpi.Value < 25 || this.Dpi.Value > 6000) {
                throw new ArgumentOutOfRangeException(nameof(this.Dpi), "DPI must be between 25 and 6000.");
            }
        }
        if (this.CacheLimitBytes < 0) {
            throw new ArgumentOutOfRangeException(nameof(this.CacheLimitBytes));
        }
        if (this.RenderConcurrency < 1) {
            throw new ArgumentOutOfRangeException(nameof(this.RenderConcurrency));
        }
        if (this.Writable && this.View != MountView.Original) {
            throw new ArgumentException("Write mode requires the original view (--view original).", nameof(this.View));
        }
        if (this.AllowDelete && !this.Writable) {
            throw new ArgumentException("--allow-delete requires --writable.", nameof(this.AllowDelete));
        }
        if (!Enum.IsDefined(this.ConflictPolicy)) {
            throw new ArgumentOutOfRangeException(nameof(this.ConflictPolicy));
        }
        if (this.AutoSaveDelay < TimeSpan.Zero) {
            throw new ArgumentOutOfRangeException(nameof(this.AutoSaveDelay));
        }
    }
}

internal static class MountImageFormatExtensions {

    public static string Extension(this MountImageFormat format) => format switch {
        MountImageFormat.Png => ".png",
        MountImageFormat.Jpeg => ".jpg",
        MountImageFormat.Tiff => ".tif",
        MountImageFormat.Bmp => ".bmp",
        MountImageFormat.WebP => ".webp",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static ArchivePageImageFormat ToCoreFormat(this MountImageFormat format) => format switch {
        MountImageFormat.Png => ArchivePageImageFormat.Png,
        MountImageFormat.Jpeg => ArchivePageImageFormat.Jpeg,
        MountImageFormat.Tiff => ArchivePageImageFormat.Tiff,
        MountImageFormat.Bmp => ArchivePageImageFormat.Bmp,
        MountImageFormat.WebP => ArchivePageImageFormat.WebP,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    public static bool TryFromExtension(string? extension, out MountImageFormat format) {
        switch ((extension ?? "").ToLowerInvariant()) {
            case ".png":
                format = MountImageFormat.Png;
                return true;
            case ".jpg":
            case ".jpeg":
                format = MountImageFormat.Jpeg;
                return true;
            case ".tif":
            case ".tiff":
                format = MountImageFormat.Tiff;
                return true;
            case ".bmp":
                format = MountImageFormat.Bmp;
                return true;
            case ".webp":
                format = MountImageFormat.WebP;
                return true;
            default:
                format = default;
                return false;
        }
    }
}
