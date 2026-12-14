using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Tiff;
using Saraff.DjVu.Archiver.Import;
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
    /// Decides whether to skip an image that could not be decoded. Returning false cancels creation.
    /// If unset, decoding failures are reported as errors.
    /// </summary>
    public Func<string, CancellationToken, bool>? ConfirmSkipImage { get; set; }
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

        if (plan == null) {
            throw new ArgumentNullException(nameof(plan));
        }
        if (string.IsNullOrWhiteSpace(outputPath)) {
            throw new ArgumentException("An output path is required.", nameof(outputPath));
        }

        options ??= new ArchiveCreationOptions();
        var warnings = new List<string>();
        var encoder = new DjVuEncoder(options.EncoderOptions);
        string tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-create-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);

        try {
            var conversions = new List<SourceConversion>();
            int index = 0;
            int sourceNumber = 0;
            foreach (SourceFile source in plan.Files) {
                cancellationToken.ThrowIfCancellationRequested();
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
                if (conversion.PageCount == 1) {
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
                documentMetadata: null,
                requireOutline: options.RequireOutline,
                cancellationToken);
            document = writeResult.Document;
            warnings.AddRange(writeResult.Warnings);
            AtomicWrite(outputPath, document);
            return new ArchiveCreationResult(Path.GetFullPath(outputPath), pages.Count, warnings) {
                SkippedSourceCount = skippedSourceCount,
            };
        } finally {
            DeleteDirectory(tempDirectory);
        }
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
            string name = i == 0
                ? page.Name
                : baseName + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            string original = i == 0
                ? page.OriginalPath
                : (string.IsNullOrEmpty(originalDirectory)
                    ? originalBase + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + originalExtension
                    : originalDirectory + "/" + originalBase + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + originalExtension);
            var expanded = new ArchivePage(name, original) {
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
            parent.Insert(index + i, expanded);
            pageMap[expanded] = new SourcePageLink(conversion.TempPath, i, null) { PageCount = conversion.PageCount };
        }
    }

    private static bool IsTiff(string path) {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private static void AtomicWrite(string outputPath, byte[] data) {
        string fullPath = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllBytes(temporary, data);
            if (File.Exists(fullPath)) {
                File.Replace(temporary, fullPath, null);
            } else {
                File.Move(temporary, fullPath);
            }
        } catch {
            TryDelete(temporary);
            throw;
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
        byte[]? SinglePageBytes);

    private sealed record SourcePageLink(
        string? TempPath,
        int PageIndex,
        byte[]? SinglePageBytes) {
        public int PageCount { get; init; } = 1;
    }
}
