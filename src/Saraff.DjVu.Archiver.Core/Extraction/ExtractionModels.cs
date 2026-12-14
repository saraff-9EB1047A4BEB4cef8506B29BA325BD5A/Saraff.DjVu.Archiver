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
    /// Gets or sets explicit page indices. When set, <see cref="NodePath"/> is ignored.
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
}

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
