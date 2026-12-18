using System;
using System.Collections.Generic;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Extraction;

/// <summary>
/// Describes an extraction request.
/// </summary>
public sealed class ExtractionRequest {

    /// <summary>
    /// Gets or sets the archive tree.
    /// </summary>
    public ArchiveTree Tree { get; set; } = new();

    /// <summary>
    /// Gets or sets the destination root directory.
    /// </summary>
    public string DestinationRoot { get; set; } = "";

    /// <summary>
    /// Gets or sets the source archive path that extraction must never overwrite.
    /// </summary>
    public string? SourceArchivePath { get; set; }

    /// <summary>
    /// Gets or sets a folder or page path to extract, or <see langword="null"/> for all pages.
    /// </summary>
    public string? NodePath { get; set; }

    /// <summary>
    /// Gets or sets folder or page paths to extract. When set, <see cref="NodePath"/> is ignored.
    /// </summary>
    public IReadOnlyList<string>? NodePaths { get; set; }

    /// <summary>
    /// Gets or sets explicit page indices. When set, <see cref="NodePath"/> and <see cref="NodePaths"/> are ignored.
    /// </summary>
    public IReadOnlyList<int>? PageIndices { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether original source paths are restored.
    /// </summary>
    public bool RestoreOriginalPaths { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the first path segment is removed.
    /// </summary>
    public bool StripRoot { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether all files are placed directly in the destination root.
    /// </summary>
    public bool Flat { get; set; }

    /// <summary>
    /// Gets or sets an optional output file-name pattern.
    /// </summary>
    public string? FileNamePattern { get; set; }

    /// <summary>
    /// Gets or sets an optional output extension (for example, <c>.png</c>).
    /// </summary>
    public string? OutputExtension { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the original extension is kept
    /// when it matches the target format.
    /// </summary>
    public bool KeepExtension { get; set; }

    /// <summary>
    /// Gets or sets a callback that resolves an output path conflict with the source archive.
    /// </summary>
    public Func<ExtractionConflict, ExtractionConflictResolution>? ResolveConflict { get; set; }
}

/// <summary>
/// Describes an extraction output conflict.
/// </summary>
/// <param name="RelativeOutputPath">The conflicting relative output path.</param>
/// <param name="FullOutputPath">The conflicting absolute output path.</param>
/// <param name="IsSourceArchive">Whether the output path matches the source archive.</param>
public sealed record ExtractionConflict(
    string RelativeOutputPath,
    string FullOutputPath,
    bool IsSourceArchive);

/// <summary>
/// Describes the user's response to an extraction conflict.
/// </summary>
public enum ExtractionConflictAction {
    Rename,
    Skip,
    SkipAll,
    Overwrite,
    OverwriteAll,
    Cancel,
}

/// <summary>
/// Describes how an extraction conflict should be resolved.
/// </summary>
/// <param name="Action">The chosen action.</param>
/// <param name="RelativeOutputPath">
/// The replacement relative path for <see cref="ExtractionConflictAction.Rename"/>.
/// </param>
public sealed record ExtractionConflictResolution(
    ExtractionConflictAction Action,
    string? RelativeOutputPath = null);

/// <summary>
/// Describes one planned output file.
/// </summary>
public sealed record ExtractionItem(
    ArchivePage Page,
    string RelativeOutputPath,
    string FullOutputPath,
    bool WasSanitized);

/// <summary>
/// Describes a planned extraction.
/// </summary>
public sealed class ExtractionPlan {

    /// <summary>
    /// Initializes a new extraction plan.
    /// </summary>
    public ExtractionPlan(
        string destinationRoot,
        IReadOnlyList<ExtractionItem> items,
        IReadOnlyList<string> warnings,
        IReadOnlyList<string>? directories = null) {

        this.DestinationRoot = destinationRoot;
        this.Items = items;
        this.Warnings = warnings;
        this.Directories = directories ?? Array.Empty<string>();
    }

    /// <summary>
    /// Gets the destination root.
    /// </summary>
    public string DestinationRoot { get; }

    /// <summary>
    /// Gets the output files.
    /// </summary>
    public IReadOnlyList<ExtractionItem> Items { get; }

    /// <summary>
    /// Gets the output directories to create before writing files.
    /// </summary>
    public IReadOnlyList<string> Directories { get; }

    /// <summary>
    /// Gets non-fatal warnings.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }
}
