using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu;
using Saraff.DjVu.Tiff;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Options for creating an archive document.
/// </summary>
public sealed class ArchiveCreationOptions {

    /// <summary>
    /// Gets or sets the encoder options.
    /// </summary>
    public DjVuEncoderOptions EncoderOptions { get; set; } = DjVuEnvironment.CreateEncoderOptions();

    /// <summary>
    /// Gets or sets the page encoding options.
    /// </summary>
    public DjVuEncodeOptions EncodeOptions { get; set; } = new();

    /// <summary>
    /// Gets or sets a value indicating whether an outline is required.
    /// </summary>
    public bool RequireOutline { get; set; } = true;

    /// <summary>
    /// Gets or sets a value indicating whether an existing output file may be replaced.
    /// </summary>
    public bool AllowOverwrite { get; set; } = true;

    /// <summary>
    /// Gets or sets an optional root directory for temporary files.
    /// </summary>
    public string? TempDirectory { get; set; }

    /// <summary>
    /// Gets or sets how imported subtrees are merged into existing folders.
    /// </summary>
    public ArchiveMergePolicy MergePolicy { get; set; } = ArchiveMergePolicy.Suffix;

    /// <summary>
    /// Gets or sets the maximum number of documents processed in parallel in a batch.
    /// </summary>
    public int MaxDegreeOfParallelism { get; set; } = 1;

    /// <summary>
    /// Gets or sets a value indicating whether imported DjVu pages are copied without re-encoding.
    /// </summary>
    public bool NoReencode { get; set; }

    /// <summary>
    /// Gets or sets the source ordering used when adding pages.
    /// </summary>
    public ImportSortOrder SortOrder { get; set; } = ImportSortOrder.Natural;

    /// <summary>
    /// Decides whether to skip an image that could not be decoded. Returning false cancels creation.
    /// If unset, decoding failures are reported as errors.
    /// </summary>
    public Func<string, CancellationToken, bool>? ConfirmSkipImage { get; set; }

    /// <summary>
    /// Gets or sets optional document metadata written to the created archive.
    /// </summary>
    public IReadOnlyDictionary<string, string>? DocumentMetadata { get; set; }
}

/// <summary>
/// Describes the result of archive creation.
/// </summary>
public sealed record ArchiveCreationResult(
    string OutputPath,
    int PageCount,
    IReadOnlyList<string> Warnings) {

    /// <summary>
    /// Gets the number of source images skipped during creation.
    /// </summary>
    public int SkippedSourceCount { get; init; }
}

/// <summary>
/// Describes one created document in a multi-document batch.
/// </summary>
public sealed record ArchiveBatchItemResult(
    string RelativeOutputPath,
    ArchiveCreationResult Result);

/// <summary>
/// Describes the result of creating a multi-document archive batch.
/// </summary>
public sealed class ArchiveBatchCreationResult {

    /// <summary>
    /// Initializes a new batch creation result.
    /// </summary>
    public ArchiveBatchCreationResult(
        IReadOnlyList<ArchiveBatchItemResult> documents,
        int skippedSourceCount = 0,
        IEnumerable<string>? warnings = null) {

        this.Documents = documents ?? throw new ArgumentNullException(nameof(documents));
        int pages = 0;
        int skipped = skippedSourceCount;
        var allWarnings = new List<string>();
        if (warnings != null) {
            allWarnings.AddRange(warnings);
        }
        foreach (ArchiveBatchItemResult document in documents) {
            pages += document.Result.PageCount;
            skipped += document.Result.SkippedSourceCount;
            allWarnings.AddRange(document.Result.Warnings);
        }
        this.PageCount = pages;
        this.SkippedSourceCount = skipped;
        this.Warnings = allWarnings;
    }

    /// <summary>
    /// Gets the created documents.
    /// </summary>
    public IReadOnlyList<ArchiveBatchItemResult> Documents { get; }

    /// <summary>
    /// Gets the total number of pages across all documents.
    /// </summary>
    public int PageCount { get; }

    /// <summary>
    /// Gets the number of skipped source images.
    /// </summary>
    public int SkippedSourceCount { get; }

    /// <summary>
    /// Gets the warnings from all documents.
    /// </summary>
    public IReadOnlyList<string> Warnings { get; }
}

/// <summary>
/// Creates a bundled DjVu document from a planned import.
/// </summary>
public static class ArchiveCreator {

    /// <summary>
    /// Creates an archive document.
    /// </summary>
    public static ArchiveCreationResult Create(
        ImportPlan plan,
        string outputPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        options ??= new ArchiveCreationOptions();
        return CreateCore(
            plan,
            outputPath,
            options,
            cancellationToken,
            progress,
            options.AllowOverwrite,
            skipEmptyDocument: false);
    }

    private static ArchiveCreationResult CreateCore(
        ImportPlan plan,
        string outputPath,
        ArchiveCreationOptions? options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress,
        bool allowOverwrite,
        bool skipEmptyDocument) {

        if (plan == null) {
            throw new ArgumentNullException(nameof(plan));
        }
        if (string.IsNullOrWhiteSpace(outputPath)) {
            throw new ArgumentException("An output path is required.", nameof(outputPath));
        }

        options ??= new ArchiveCreationOptions();
        string fullOutputPath = Path.GetFullPath(outputPath);
        if (plan.Files.Any(source => ArchivePathSanitizer.AreSamePath(source.FullPath, fullOutputPath))) {
            throw new IOException("The output path matches an input source file: " + fullOutputPath);
        }
        if (!allowOverwrite && File.Exists(fullOutputPath)) {
            throw new IOException("Файл уже существует. Перезапись не разрешена: " + outputPath);
        }
        var warnings = new List<string>();
        var encoder = new DjVuEncoder(options.EncoderOptions);
        bool noReencode = options.NoReencode || plan.Request.NoReencode;
        string tempRoot = string.IsNullOrWhiteSpace(options.TempDirectory)
            ? Path.GetTempPath()
            : Path.GetFullPath(options.TempDirectory!);
        Directory.CreateDirectory(tempRoot);
        string tempDirectory = Path.Combine(
            tempRoot,
            "dvfolio-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try {
            var conversions = new List<SourceConversion>();
            int index = 0;
            int sourceNumber = 0;
            foreach (SourceFile source in plan.Files) {
                cancellationToken.ThrowIfCancellationRequested();
                if (DjVuPageSource.IsDjVu(source.FullPath)) {
                    byte[][] rawPages = DjVuPageSource.ReadPages(
                        source.FullPath,
                        encoder,
                        options.EncodeOptions,
                        noReencode,
                        cancellationToken);
                    if (rawPages.Length == 0) {
                        throw new InvalidDataException(
                            "The DjVu source contains no pages: " + source.FullPath);
                    }
                    conversions.Add(new SourceConversion(
                        source,
                        null,
                        rawPages.Length,
                        rawPages.Length == 1 ? rawPages[0] : null,
                        rawPages));
                    sourceNumber++;
                    progress?.Report(new ArchiveProgress("encode", sourceNumber, plan.Files.Count, source.Name));
                    continue;
                }
                if (!IsTiff(source.FullPath)) {
                    try {
                        byte[] pageBytes = ImagePageEncoder.EncodeFile(
                            source.FullPath,
                            encoder,
                            options.EncodeOptions);
                        conversions.Add(new SourceConversion(source, null, 1, pageBytes));
                    } catch (ImageDecodeException) when (options.ConfirmSkipImage is { } confirmSkip) {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!confirmSkip(source.FullPath, cancellationToken)) {
                            throw new OperationCanceledException(cancellationToken);
                        }
                        cancellationToken.ThrowIfCancellationRequested();
                        conversions.Add(new SourceConversion(source, null, 0, null));
                        warnings.Add("Skipped an image that could not be decoded: " + source.FullPath);
                    }
                    sourceNumber++;
                    progress?.Report(new ArchiveProgress("encode", sourceNumber, plan.Files.Count, source.Name));
                    continue;
                }

                string tempPath = Path.Combine(
                    tempDirectory,
                    "source-" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".djvu");
                index++;
                var tiffOptions = new TiffToDjVuOptions {
                    EncoderOptions = options.EncoderOptions,
                    DpiOverride = options.EncodeOptions.Dpi,
                    TempDirectory = tempDirectory,
                };
                var converter = new TiffToDjVuConverter(tiffOptions);
                converter.ConvertFile(source.FullPath, tempPath, options.EncodeOptions);

                int pageCount;
                using (DjVuDocument sourceDocument = DjVuDocument.Open(tempPath)) {
                    pageCount = sourceDocument.PageCount;
                }
                if (pageCount <= 0) {
                    throw new InvalidDataException("The TIFF source produced no pages: " + source.FullPath);
                }
                conversions.Add(new SourceConversion(source, tempPath, pageCount, null));
                sourceNumber++;
                progress?.Report(new ArchiveProgress("encode", sourceNumber, plan.Files.Count, source.Name));
            }

            cancellationToken.ThrowIfCancellationRequested();
            int totalPages = conversions.Sum(item => item.PageCount);
            if (totalPages == 0) {
                if (skipEmptyDocument) {
                    return new ArchiveCreationResult(
                        Path.GetFullPath(outputPath),
                        0,
                        warnings) {
                        SkippedSourceCount = conversions.Count(item => item.PageCount == 0),
                    };
                }
                throw new InvalidDataException("No readable pages remain to create the archive.");
            }

            var plannedPages = new List<(ArchivePage Page, SourceConversion Conversion)>();
            var claimed = new HashSet<ArchivePage>();
            int skippedSourceCount = 0;
            foreach (SourceConversion conversion in conversions) {
                ArchivePage? page = FindPlannedPage(plan, conversion, claimed);
                if (page == null) {
                    throw new InvalidOperationException(
                        "The planned tree does not contain a page for source: " + conversion.File.FullPath);
                }
                claimed.Add(page);
                if (conversion.PageCount == 0) {
                    RemoveSkippedPage(page);
                    skippedSourceCount++;
                } else {
                    plannedPages.Add((page, conversion));
                }
            }

            var pageMap = new Dictionary<ArchivePage, SourcePageLink>();
            foreach ((ArchivePage page, SourceConversion conversion) in plannedPages) {
                if (conversion.DirectPages != null) {
                    if (conversion.DirectPages.Count == 1) {
                        pageMap[page] = new SourcePageLink(null, 0, conversion.DirectPages[0]);
                    } else {
                        ExpandDirectPage(page, conversion, pageMap);
                    }
                } else if (conversion.PageCount == 1) {
                    pageMap[page] = new SourcePageLink(conversion.TempPath, 0, conversion.SinglePageBytes);
                } else {
                    ExpandPage(page, conversion, pageMap);
                }
            }

            plan.Tree.RefreshPageIndices();
            plan.Tree.Validate(totalPages, allowEmptyFolders: false);

            var pages = new List<byte[]>(totalPages);
            foreach (ArchivePage page in plan.Tree.EnumeratePages()) {
                cancellationToken.ThrowIfCancellationRequested();
                SourcePageLink link = pageMap[page];
                byte[] pageBytes = link.SinglePageBytes
                    ?? (link.PageCount == 1
                        ? File.ReadAllBytes(link.TempPath!)
                        : encoder.ExtractPage(
                            File.ReadAllBytes(link.TempPath!),
                            link.PageIndex,
                            options.EncodeOptions));
                pages.Add(pageBytes);
                progress?.Report(new ArchiveProgress("pages", pages.Count, totalPages, page.Path));
            }

            byte[] document = pages.Count == 1
                ? pages[0]
                : encoder.EncodeDocument(pages, options.EncodeOptions);

            ArchiveWriteResult writeResult = ArchiveDocumentWriter.Apply(
                document,
                plan.Tree,
                encoder,
                options.EncodeOptions,
                documentMetadata: options.DocumentMetadata,
                requireOutline: options.RequireOutline,
                cancellationToken);
            document = writeResult.Document;
            warnings.AddRange(writeResult.Warnings);
            AtomicWrite(outputPath, document, allowOverwrite);
            return new ArchiveCreationResult(Path.GetFullPath(outputPath), pages.Count, warnings) {
                SkippedSourceCount = skippedSourceCount,
            };
        } finally {
            DeleteDirectory(tempDirectory);
        }
    }

    /// <summary>
    /// Creates multiple archive documents under an output directory.
    /// </summary>
    public static ArchiveBatchCreationResult CreateBatch(
        ImportBatchPlan batch,
        string outputDirectory,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyCollection<string>? approvedOverwritePaths = null) {

        if (batch == null) {
            throw new ArgumentNullException(nameof(batch));
        }
        if (string.IsNullOrWhiteSpace(outputDirectory)) {
            throw new ArgumentException("An output directory is required.", nameof(outputDirectory));
        }

        options ??= new ArchiveCreationOptions();
        string fullOutputDirectory = Path.GetFullPath(outputDirectory);
        var plannedOutputs = batch.Documents
            .Select(document => batch.ResolveOutputPath(fullOutputDirectory, document))
            .ToArray();
        var inputPaths = batch.Documents
            .SelectMany(document => document.Plan.Files)
            .Select(file => file.FullPath)
            .ToArray();
        for (int i = 0; i < plannedOutputs.Length; i++) {
            if (inputPaths.Any(input => ArchivePathSanitizer.AreSamePath(input, plannedOutputs[i]))) {
                throw new IOException("The output path matches an input source file: " + plannedOutputs[i]);
            }
            for (int j = 0; j < i; j++) {
                if (ArchivePathSanitizer.AreSamePath(plannedOutputs[j], plannedOutputs[i])) {
                    throw new IOException("Duplicate batch output path: " + plannedOutputs[i]);
                }
            }
        }
        Directory.CreateDirectory(fullOutputDirectory);
        var results = new ArchiveBatchItemResult?[batch.Documents.Count];
        var warningsByDocument = new List<string>?[batch.Documents.Count];
        var skippedByDocument = new int[batch.Documents.Count];
        var createdFiles = new List<string>();
        var backups = new List<(string OutputPath, string BackupPath)>();
        var sync = new object();
        int degree = Math.Max(1, options.MaxDegreeOfParallelism);
        try {
            void ProcessDocument(int index) {
                ImportDocumentPlan document = batch.Documents[index];
                cancellationToken.ThrowIfCancellationRequested();
                string outputPath = batch.ResolveOutputPath(fullOutputDirectory, document);
                bool existed = File.Exists(outputPath);
                bool allowOverwrite = options.AllowOverwrite || IsApprovedOverwrite(
                    approvedOverwritePaths,
                    outputPath);
                if (existed && !allowOverwrite) {
                    throw new IOException("Файл уже существует. Перезапись не разрешена: " + outputPath);
                }
                string? backup = null;
                if (existed) {
                    backup = outputPath + "." + Guid.NewGuid().ToString("N") + ".bak";
                    File.Copy(outputPath, backup, overwrite: false);
                    lock (sync) {
                        backups.Add((outputPath, backup));
                    }
                }
                ArchiveCreationResult result = CreateCore(
                    document.Plan,
                    outputPath,
                    options,
                    cancellationToken,
                    progress,
                    allowOverwrite,
                    skipEmptyDocument: true);
                if (result.PageCount == 0) {
                    skippedByDocument[index] = result.SkippedSourceCount;
                    warningsByDocument[index] = result.Warnings.ToList();
                    if (backup != null) {
                        lock (sync) {
                            backups.RemoveAll(item => string.Equals(item.BackupPath, backup, StringComparison.Ordinal));
                        }
                        TryDelete(backup);
                    }
                    return;
                }
                results[index] = new ArchiveBatchItemResult(document.RelativeOutputPath, result);
                if (!existed) {
                    lock (sync) {
                        createdFiles.Add(outputPath);
                    }
                }
            }

            if (degree <= 1 || batch.Documents.Count <= 1) {
                for (int index = 0; index < batch.Documents.Count; index++) {
                    ProcessDocument(index);
                }
            } else {
                Parallel.For(
                    0,
                    batch.Documents.Count,
                    new ParallelOptions {
                        MaxDegreeOfParallelism = degree,
                        CancellationToken = cancellationToken,
                    },
                    ProcessDocument);
            }
        } catch (Exception exception) {
            Exception effective = exception is AggregateException aggregate
                && aggregate.Flatten().InnerExceptions.Count != 0
                    ? aggregate.Flatten().InnerExceptions[0]
                    : exception;
            foreach (string created in createdFiles) {
                TryDelete(created);
            }
            var rollbackErrors = new List<string>();
            for (int i = backups.Count - 1; i >= 0; i--) {
                if (!RestoreBackup(backups[i].BackupPath, backups[i].OutputPath)) {
                    rollbackErrors.Add(
                        File.Exists(backups[i].BackupPath)
                            ? "Не удалось восстановить " + backups[i].OutputPath
                                + ". Резервная копия сохранена: " + backups[i].BackupPath
                            : "Не удалось восстановить " + backups[i].OutputPath
                                + ": резервная копия не найдена (" + backups[i].BackupPath + ").");
                }
            }
            if (rollbackErrors.Count != 0) {
                throw new IOException(
                    effective.Message + Environment.NewLine + string.Join(Environment.NewLine, rollbackErrors),
                    effective);
            }
            if (!ReferenceEquals(effective, exception)) {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(effective).Throw();
            }
            throw;
        }
        foreach ((_, string backup) in backups) {
            TryDelete(backup);
        }
        var documents = new List<ArchiveBatchItemResult>(batch.Documents.Count);
        var warnings = new List<string>();
        int skippedSources = 0;
        for (int index = 0; index < batch.Documents.Count; index++) {
            if (results[index] != null) {
                documents.Add(results[index]!);
            }
            if (warningsByDocument[index] != null) {
                warnings.AddRange(warningsByDocument[index]!);
            }
            skippedSources += skippedByDocument[index];
        }
        return new ArchiveBatchCreationResult(documents, skippedSources, warnings);
    }

    private static bool IsApprovedOverwrite(
        IReadOnlyCollection<string>? approvedPaths,
        string outputPath) {

        if (approvedPaths == null || approvedPaths.Count == 0) {
            return false;
        }
        string fullPath = Path.GetFullPath(outputPath);
        foreach (string approved in approvedPaths) {
            if (ArchivePathSanitizer.AreSamePath(approved, fullPath)) {
                return true;
            }
        }
        return false;
    }

    private static ArchivePage? FindPlannedPage(
        ImportPlan plan,
        SourceConversion conversion,
        HashSet<ArchivePage> claimed) {

        string expected = plan.Request.IncludeRootFolder && !string.IsNullOrWhiteSpace(plan.RootName)
            ? plan.RootName + "/" + conversion.File.RelativePath
            : conversion.File.RelativePath;
        expected = ArchivePage.NormalizePath(expected);
        return plan.Tree.EnumeratePages().FirstOrDefault(
            page => !claimed.Contains(page)
                && string.Equals(page.OriginalPath, expected, StringComparison.Ordinal));
    }

    private static void RemoveSkippedPage(ArchivePage page) {
        ArchiveFolder? folder = page.Parent;
        folder?.Remove(page);
        while (folder is { Parent: { } parent } && folder.Children.Count == 0) {
            parent.Remove(folder);
            folder = parent;
        }
    }

    private static void ExpandPage(
        ArchivePage page,
        SourceConversion conversion,
        Dictionary<ArchivePage, SourcePageLink> pageMap) {

        ArchiveFolder parent = page.Parent
            ?? throw new InvalidOperationException("A page must have a parent folder.");
        int index = parent.Children.ToList().IndexOf(page);
        if (index < 0) {
            throw new InvalidOperationException("The page is not in its parent folder.");
        }
        parent.Remove(page);

        string baseName = Path.GetFileNameWithoutExtension(page.Name);
        string extension = Path.GetExtension(page.Name);
        string originalDirectory = Path.GetDirectoryName(page.OriginalPath)?.Replace('\\', '/') ?? "";
        string originalBase = Path.GetFileNameWithoutExtension(page.OriginalPath);
        string originalExtension = Path.GetExtension(page.OriginalPath);

        for (int i = 0; i < conversion.PageCount; i++) {
            (string name, string original) = i == 0
                ? (page.Name, page.OriginalPath)
                : GetExpandedIdentity(
                    parent,
                    baseName,
                    extension,
                    originalDirectory,
                    originalBase,
                    originalExtension,
                    i + 1);
            var expanded = new ArchivePage(name, original) {
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
            parent.Insert(index + i, expanded);
            pageMap[expanded] = new SourcePageLink(conversion.TempPath, i, null) { PageCount = conversion.PageCount };
        }
    }

    private static void ExpandDirectPage(
        ArchivePage page,
        SourceConversion conversion,
        Dictionary<ArchivePage, SourcePageLink> pageMap) {

        ArchiveFolder parent = page.Parent
            ?? throw new InvalidOperationException("A page must have a parent folder.");
        int index = parent.Children.ToList().IndexOf(page);
        if (index < 0) {
            throw new InvalidOperationException("The page is not in its parent folder.");
        }
        parent.Remove(page);

        string baseName = Path.GetFileNameWithoutExtension(page.Name);
        string extension = Path.GetExtension(page.Name);
        string originalDirectory = Path.GetDirectoryName(page.OriginalPath)?.Replace('\\', '/') ?? "";
        string originalBase = Path.GetFileNameWithoutExtension(page.OriginalPath);
        string originalExtension = Path.GetExtension(page.OriginalPath);

        for (int i = 0; i < conversion.DirectPages!.Count; i++) {
            (string name, string original) = i == 0
                ? (page.Name, page.OriginalPath)
                : GetExpandedIdentity(
                    parent,
                    baseName,
                    extension,
                    originalDirectory,
                    originalBase,
                    originalExtension,
                    i + 1);
            var expanded = new ArchivePage(name, original) {
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
            parent.Insert(index + i, expanded);
            pageMap[expanded] = new SourcePageLink(null, i, conversion.DirectPages[i]) { PageCount = conversion.DirectPages.Count };
        }
    }

    private static (string Name, string OriginalPath) GetExpandedIdentity(
        ArchiveFolder parent,
        string baseName,
        string extension,
        string originalDirectory,
        string originalBase,
        string originalExtension,
        int initialSuffix) {

        int suffix = initialSuffix;
        while (true) {
            string suffixText = " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
            string candidateName = baseName + suffixText + extension;
            string candidateOriginal = string.IsNullOrEmpty(originalDirectory)
                ? originalBase + suffixText + originalExtension
                : originalDirectory + "/" + originalBase + suffixText + originalExtension;
            bool nameUsed = parent.Children.Any(child => string.Equals(child.Name, candidateName, StringComparison.Ordinal));
            bool originalUsed = parent.Children
                .OfType<ArchivePage>()
                .Any(page => string.Equals(
                    ArchivePage.NormalizePath(page.OriginalPath),
                    ArchivePage.NormalizePath(candidateOriginal),
                    StringComparison.Ordinal));
            if (!nameUsed && !originalUsed) {
                return (candidateName, candidateOriginal);
            }
            suffix++;
        }
    }

    private static bool IsTiff(string path) {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private static void AtomicWrite(string outputPath, byte[] data, bool allowOverwrite) {
        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        if (!allowOverwrite && File.Exists(fullPath)) {
            throw new IOException("Файл уже существует. Перезапись не разрешена: " + outputPath);
        }
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(temporary, data);
            if (File.Exists(fullPath)) {
                if (!allowOverwrite) {
                    throw new IOException("Файл уже существует. Перезапись не разрешена: " + outputPath);
                }
                File.Replace(temporary, fullPath, null);
            } else {
                File.Move(temporary, fullPath);
            }
        } catch {
            TryDelete(temporary);
            throw;
        }
    }

    private static bool RestoreBackup(string backupPath, string outputPath) {
        try {
            if (!File.Exists(backupPath)) {
                return false;
            }
            File.Move(backupPath, outputPath, overwrite: true);
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private static void DeleteDirectory(string directory) {
        for (int attempt = 0; attempt < 10; attempt++) {
            try {
                if (Directory.Exists(directory)) {
                    Directory.Delete(directory, recursive: true);
                }
                return;
            } catch (IOException) when (attempt < 9) {
                Thread.Sleep(20);
            } catch (UnauthorizedAccessException) when (attempt < 9) {
                Thread.Sleep(20);
            } catch (IOException) {
                return;
            } catch (UnauthorizedAccessException) {
                return;
            }
        }
    }

    private static void TryDelete(string path) {
        try {
            File.Delete(path);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private sealed record SourceConversion(
        SourceFile File,
        string? TempPath,
        int PageCount,
        byte[]? SinglePageBytes,
        IReadOnlyList<byte[]>? DirectPages = null);

    private sealed record SourcePageLink(
        string? TempPath,
        int PageIndex,
        byte[]? SinglePageBytes) {
        public int PageCount { get; init; } = 1;
    }
}
