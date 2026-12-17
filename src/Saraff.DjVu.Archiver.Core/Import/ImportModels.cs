using System;
using System.Collections.Generic;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Import;

/// <summary>
/// Defines how a folder is converted to archives.
/// </summary>
public enum ImportMode {
    /// <summary>One document containing all source pages.</summary>
    OneDocument,
    /// <summary>One document per source file.</summary>
    PerFile,
    /// <summary>Mirror the source folder tree with one document per file.</summary>
    Mirror,
    /// <summary>One document per folder.</summary>
    PerFolder,
}

/// <summary>
/// Defines how scanned source files are ordered.
/// </summary>
public enum ImportSortOrder {
    /// <summary>Natural order by relative path.</summary>
    Natural,
    /// <summary>Order by last modification time.</summary>
    Date,
    /// <summary>Order by file size.</summary>
    Size,
}

/// <summary>
/// Describes an import request.
/// </summary>
public sealed class ImportRequest {

    /// <summary>
    /// Gets the source files and folders.
    /// </summary>
    public List<string> Sources { get; } = new();

    /// <summary>
    /// Gets the sources whose archive-relative paths are defined independently of <see cref="Sources"/>.
    /// </summary>
    public List<ImportSource> LogicalSources { get; } = new();

    /// <summary>
    /// Gets or sets the import mode.
    /// </summary>
    public ImportMode Mode { get; set; } = ImportMode.OneDocument;

    /// <summary>
    /// Gets or sets a value indicating whether subfolders are scanned.
    /// </summary>
    public bool Recursive { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the source root folder is kept as a tree node.
    /// </summary>
    public bool IncludeRootFolder { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether the folder hierarchy is preserved.
    /// </summary>
    public bool PreserveHierarchy { get; set; } = true;

    /// <summary>
    /// Gets or sets the source ordering.
    /// </summary>
    public ImportSortOrder SortOrder { get; set; } = ImportSortOrder.Natural;

    /// <summary>
    /// Gets or sets a value indicating whether imported DjVu pages are copied without re-encoding.
    /// </summary>
    public bool NoReencode { get; set; }

    /// <summary>
    /// Gets the accepted file extensions.
    /// </summary>
    public HashSet<string> Extensions { get; } = new(StringComparer.OrdinalIgnoreCase) {
        ".tif", ".tiff",
        ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif",
        ".pnm", ".pbm", ".pgm", ".ppm",
        ".djvu", ".djv",
    };
}

/// <summary>
/// Describes a source file with an explicit logical path relative to the import root.
/// </summary>
public sealed record ImportSource(string Path, string RelativePath);

/// <summary>
/// Describes one source file selected for import.
/// </summary>
public sealed record SourceFile(
    string FullPath,
    string RelativePath,
    string Name,
    long Length,
    DateTimeOffset LastWriteTimeUtc);

/// <summary>
/// Describes a planned import.
/// </summary>
public sealed class ImportPlan {

    /// <summary>
    /// Initializes a new import plan.
    /// </summary>
    public ImportPlan(
        ImportRequest request,
        ArchiveTree tree,
        IReadOnlyList<SourceFile> files,
        IReadOnlyList<string> skipped,
        string? rootName) {

        this.Request = request;
        this.Tree = tree;
        this.Files = files;
        this.Skipped = skipped;
        this.RootName = rootName;
    }

    /// <summary>
    /// Gets the original request.
    /// </summary>
    public ImportRequest Request { get; }

    /// <summary>
    /// Gets the planned archive tree.
    /// </summary>
    public ArchiveTree Tree { get; }

    /// <summary>
    /// Gets the selected source files.
    /// </summary>
    public IReadOnlyList<SourceFile> Files { get; }

    /// <summary>
    /// Gets the skipped paths and reasons.
    /// </summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>
    /// Gets the root folder name, or <see langword="null"/>.
    /// </summary>
    public string? RootName { get; }
}

/// <summary>
/// Describes one archive document in a multi-document import.
/// </summary>
public sealed class ImportDocumentPlan {

    /// <summary>
    /// Initializes a new document plan.
    /// </summary>
    public ImportDocumentPlan(string relativeOutputPath, ImportPlan plan) {
        this.RelativeOutputPath = relativeOutputPath
            ?? throw new ArgumentNullException(nameof(relativeOutputPath));
        this.Plan = plan ?? throw new ArgumentNullException(nameof(plan));
    }

    /// <summary>
    /// Gets the output path relative to the destination directory.
    /// </summary>
    public string RelativeOutputPath { get; }

    /// <summary>
    /// Gets the single-document import plan.
    /// </summary>
    public ImportPlan Plan { get; }
}

/// <summary>
/// Describes a multi-document import plan.
/// </summary>
public sealed class ImportBatchPlan {

    /// <summary>
    /// Initializes a new import batch plan.
    /// </summary>
    public ImportBatchPlan(
        ImportRequest request,
        IReadOnlyList<ImportDocumentPlan> documents,
        IReadOnlyList<string> skipped,
        string? rootName) {

        this.Request = request ?? throw new ArgumentNullException(nameof(request));
        this.Documents = documents ?? throw new ArgumentNullException(nameof(documents));
        this.Skipped = skipped ?? throw new ArgumentNullException(nameof(skipped));
        this.RootName = rootName;
    }

    /// <summary>
    /// Gets the original request.
    /// </summary>
    public ImportRequest Request { get; }

    /// <summary>
    /// Gets the planned archive documents.
    /// </summary>
    public IReadOnlyList<ImportDocumentPlan> Documents { get; }

    /// <summary>
    /// Gets the skipped paths and reasons.
    /// </summary>
    public IReadOnlyList<string> Skipped { get; }

    /// <summary>
    /// Gets the root folder name, or <see langword="null"/>.
    /// </summary>
    public string? RootName { get; }

    /// <summary>
    /// Resolves an output path under the destination directory.
    /// </summary>
    public string ResolveOutputPath(string outputDirectory, ImportDocumentPlan document) {
        if (document == null) {
            throw new ArgumentNullException(nameof(document));
        }
        return ArchivePathSanitizer.ResolveUnderRoot(
            outputDirectory,
            document.RelativeOutputPath);
    }
}
