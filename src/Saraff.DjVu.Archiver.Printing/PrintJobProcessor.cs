using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Delivers a PDF print job into an archive target.
/// </summary>
public delegate PrintJobOutcome PrintArchiveDelivery(
    string sourcePath,
    CancellationToken cancellationToken,
    IProgress<ArchiveProgress>? progress);

/// <summary>
/// Converts one PDF print job into a DjVu archive.
/// </summary>
public sealed class PrintJobProcessor {

    private readonly PrintJobTarget _target;
    private readonly PdfRenderOptions _renderOptions;
    private readonly ArchiveCreationOptions _creationOptions;
    private readonly PrintArchiveDelivery? _archiveDelivery;
    private readonly IPdfArchiveService _pdfService;
    private readonly IArchiveInspector _inspector;
    private readonly IArchiveEditor _editor;

    public PrintJobProcessor(
        PrintJobTarget target,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        PrintArchiveDelivery? archiveDelivery = null)
        : this(
            target,
            renderOptions,
            creationOptions,
            archiveDelivery,
            new PdfArchiveServiceAdapter(new TesseractOcrEngine()),
            new ArchiveInspectorAdapter(),
            new ArchiveEditorAdapter()) {
    }

    public PrintJobProcessor(
        PrintJobTarget target,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        PrintArchiveDelivery? archiveDelivery,
        IPdfArchiveService pdfService)
        : this(
            target,
            renderOptions,
            creationOptions,
            archiveDelivery,
            pdfService,
            new ArchiveInspectorAdapter(),
            new ArchiveEditorAdapter()) {
    }

    public PrintJobProcessor(
        PrintJobTarget target,
        PdfRenderOptions? renderOptions,
        ArchiveCreationOptions? creationOptions,
        PrintArchiveDelivery? archiveDelivery,
        IPdfArchiveService pdfService,
        IArchiveInspector inspector,
        IArchiveEditor editor) {

        this._target = target ?? throw new ArgumentNullException(nameof(target));
        this._renderOptions = renderOptions ?? new PdfRenderOptions();
        this._creationOptions = creationOptions ?? new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            AllowOverwrite = true,
        };
        this._archiveDelivery = archiveDelivery;
        this._pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
        this._inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        this._editor = editor ?? throw new ArgumentNullException(nameof(editor));
    }

    public PrintJobOutcome Process(
        string sourcePath,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (string.IsNullOrWhiteSpace(sourcePath)) {
            throw new ArgumentException("A source PDF path is required.", nameof(sourcePath));
        }
        string fullSource = Path.GetFullPath(sourcePath);
        if (!File.Exists(fullSource)) {
            throw new FileNotFoundException("The printed PDF file was not found.", fullSource);
        }
        if (!string.Equals(Path.GetExtension(fullSource), ".pdf", StringComparison.OrdinalIgnoreCase)) {
            throw new NotSupportedException("Only PDF print jobs are supported: " + fullSource);
        }
        try {
            if (this._target.Mode == PrintDeliveryMode.AddToArchive) {
                if (this._archiveDelivery != null) {
                    return this._archiveDelivery(fullSource, cancellationToken, progress);
                }
                return AddToArchiveDirect(
                    fullSource,
                    this._target,
                    this._renderOptions,
                    this._creationOptions,
                    cancellationToken,
                    progress,
                    this._pdfService,
                    this._inspector,
                    this._editor);
            }
            return this.CreateArchive(fullSource, cancellationToken, progress);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) {
            return new PrintJobOutcome(fullSource, null, 0, false, exception.Message);
        }
    }

    private PrintJobOutcome CreateArchive(
        string sourcePath,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        string outputPath;
        if (!string.IsNullOrWhiteSpace(this._target.ExplicitOutputPath)) {
            outputPath = Path.GetFullPath(this._target.ExplicitOutputPath!);
            string? directory = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
        } else {
            string directory = this._target.OutputDirectory ?? "";
            if (string.IsNullOrWhiteSpace(directory)) {
                throw new InvalidOperationException("An output directory is required for printed archives.");
            }
            outputPath = PrintOutputNaming.SuggestArchivePath(sourcePath, directory);
        }
        ArchiveCreationResult result = this._pdfService.CreateArchive(
            sourcePath,
            outputPath,
            this._renderOptions,
            this._creationOptions,
            cancellationToken,
            progress);
        return new PrintJobOutcome(sourcePath, result.OutputPath, result.PageCount, true, null);
    }

    public static PrintJobOutcome AddToArchiveDirect(
        string sourcePath,
        PrintJobTarget target,
        PdfRenderOptions renderOptions,
        ArchiveCreationOptions creationOptions,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        AddToArchiveDirect(
            sourcePath,
            target,
            renderOptions,
            creationOptions,
            cancellationToken,
            progress,
            new PdfArchiveServiceAdapter(new TesseractOcrEngine()),
            new ArchiveInspectorAdapter(),
            new ArchiveEditorAdapter());

    public static PrintJobOutcome AddToArchiveDirect(
        string sourcePath,
        PrintJobTarget target,
        PdfRenderOptions renderOptions,
        ArchiveCreationOptions creationOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress,
        IPdfArchiveService pdfService) =>
        AddToArchiveDirect(
            sourcePath,
            target,
            renderOptions,
            creationOptions,
            cancellationToken,
            progress,
            pdfService,
            new ArchiveInspectorAdapter(),
            new ArchiveEditorAdapter());

    public static PrintJobOutcome AddToArchiveDirect(
        string sourcePath,
        PrintJobTarget target,
        PdfRenderOptions renderOptions,
        ArchiveCreationOptions creationOptions,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress,
        IPdfArchiveService pdfService,
        IArchiveInspector inspector,
        IArchiveEditor editor) {

        if (pdfService == null) {
            throw new ArgumentNullException(nameof(pdfService));
        }
        if (inspector == null) {
            throw new ArgumentNullException(nameof(inspector));
        }
        if (editor == null) {
            throw new ArgumentNullException(nameof(editor));
        }
        string archivePath = target.ArchivePath?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(archivePath)) {
            throw new InvalidOperationException("An archive path is required to add printed pages.");
        }
        archivePath = Path.GetFullPath(archivePath);
        string? directory = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        if (!File.Exists(archivePath)) {
            ArchiveCreationResult created = pdfService.CreateArchive(
                sourcePath,
                archivePath,
                renderOptions,
                creationOptions,
                cancellationToken,
                progress);
            try {
                PlaceCreatedPagesInFolder(
                    archivePath,
                    target,
                    creationOptions,
                    cancellationToken,
                    inspector,
                    editor);
            } catch {
                TryDeleteFile(archivePath);
                throw;
            }
            return new PrintJobOutcome(sourcePath, created.OutputPath, created.PageCount, true, null);
        }
        var createdFolders = new List<string>();
        try {
            if (!string.IsNullOrWhiteSpace(target.FolderPath)) {
                EnsureFolder(
                    archivePath,
                    target.FolderPath!,
                    createdFolders,
                    creationOptions,
                    cancellationToken,
                    inspector,
                    editor);
            }
            int before = inspector.Read(archivePath).PageCount;
            ArchiveEditResult result = pdfService.AddToArchive(
                archivePath,
                sourcePath,
                target.FolderPath,
                renderOptions,
                creationOptions,
                cancellationToken,
                progress);
            int added = Math.Max(0, result.PageCount - before);
            return new PrintJobOutcome(sourcePath, result.ArchivePath, added, true, null);
        } catch {
            CleanupCreatedFolders(archivePath, createdFolders, creationOptions, editor);
            throw;
        }
    }

    private static void PlaceCreatedPagesInFolder(
        string archivePath,
        PrintJobTarget target,
        ArchiveCreationOptions creationOptions,
        CancellationToken cancellationToken,
        IArchiveInspector inspector,
        IArchiveEditor editor) {

        if (string.IsNullOrWhiteSpace(target.FolderPath)) {
            return;
        }
        string folder = target.FolderPath!.Replace('\\', '/').Trim('/');
        if (folder.Length == 0) {
            return;
        }
        EnsureFolder(
            archivePath,
            folder,
            new List<string>(),
            creationOptions,
            cancellationToken,
            inspector,
            editor);
        ArchiveInfo info = inspector.Read(archivePath);
        string[] pages = info.Tree.Root.Children
            .Where(node => node.Kind == ArchiveNodeKind.Page)
            .Select(node => node.Path)
            .ToArray();
        if (pages.Length == 0) {
            return;
        }
        editor.MoveMany(
            archivePath,
            pages,
            folder,
            options: creationOptions,
            cancellationToken: cancellationToken);
    }

    private static void EnsureFolder(
        string archivePath,
        string folderPath,
        ICollection<string> createdFolders,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IArchiveInspector inspector,
        IArchiveEditor editor) {

        string normalized = folderPath.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0) {
            return;
        }
        string[] segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        string current = "";
        foreach (string segment in segments) {
            current = current.Length == 0 ? segment : current + "/" + segment;
            ArchiveInfo info = inspector.Read(archivePath);
            if (info.Tree.FindFolder(current) != null) {
                continue;
            }
            editor.CreateFolder(archivePath, current, options, cancellationToken);
            createdFolders.Add(current);
        }
    }

    private static void CleanupCreatedFolders(
        string archivePath,
        IReadOnlyList<string> createdFolders,
        ArchiveCreationOptions options,
        IArchiveEditor editor) {

        for (int index = createdFolders.Count - 1; index >= 0; index--) {
            try {
                editor.Remove(
                    archivePath,
                    createdFolders[index],
                    keepPages: false,
                    options: options,
                    cancellationToken: CancellationToken.None);
            } catch (Exception) {
            }
        }
    }

    private static void TryDeleteFile(string path) {
        try {
            if (File.Exists(path)) {
                File.Delete(path);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
