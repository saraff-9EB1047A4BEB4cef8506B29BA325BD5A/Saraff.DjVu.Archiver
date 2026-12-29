using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable {

    private readonly ArchiveSession _session;
    private readonly JobQueue _jobs;
    private readonly IPdfArchiveService _pdfService;
    private readonly IArchiveInspector _inspector;
    private readonly IArchiveEditor _editor;
    private readonly IArchivePrintService _printService;
    private bool _disposed;
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _thumbnailCancellation;
    private int _generation;
    private bool _syncingSelection;
    private JobItem? _observedJob;
    private string? _lastJournalMessage;
    private string? _pendingJobOutput;
    private int _documentVersion;
    private int _searchMatchCount;

    internal MainWindowViewModel(
        ArchiveSession session,
        JobQueue jobs,
        IPdfArchiveService pdfService,
        IArchiveInspector inspector,
        IArchiveEditor editor,
        IArchivePrintService? printService = null) {

        this._session = session ?? throw new ArgumentNullException(nameof(session));
        this._jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        this._pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
        this._inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        this._editor = editor ?? throw new ArgumentNullException(nameof(editor));
        this._printService = printService
            ?? new ArchivePrintService(new UnavailablePrintBackend("Печать недоступна в этой сборке."));
        this.Status = Loc.T("Status.Initial");
        this._jobs.ActiveJobChanged += this.OnActiveJobChanged;
        this._jobs.QueueStateChanged += this.OnQueueStateChanged;
        this._jobs.JournalLogged += this.OnJournalLogged;
        LocalizationManager.LanguageChanged += this.OnLanguageChanged;
        this.UpdateStatusLabels();
    }

    public ObservableCollection<ArchiveNodeViewModel> Nodes { get; } = new();

    public ObservableCollection<PageItemViewModel> Pages { get; } = new();

    public ObservableCollection<PropertyItemViewModel> Properties { get; } = new();

    public ObservableCollection<OutlineItemViewModel> Outline { get; } = new();

    public ObservableCollection<JobLogEntry> Journal { get; } = new();

    public ObservableCollection<JobItem> Jobs => this._jobs.Jobs;

    [ObservableProperty]
    private ArchiveNodeViewModel? selectedNode;

    [ObservableProperty]
    private PageItemViewModel? selectedPage;

    [ObservableProperty]
    private Bitmap? preview;

    [ObservableProperty]
    private string status;

    [ObservableProperty]
    private string archivePath = "";

    [ObservableProperty]
    private string pageInfo = "";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private int pageCount;

    [ObservableProperty]
    private bool isProgressIndeterminate = true;

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private double progressMaximum = 1;

    [ObservableProperty]
    private string progressText = "";

    [ObservableProperty]
    private bool canCancel;

    [ObservableProperty]
    private bool hasDependencyError;

    [ObservableProperty]
    private bool isDirty;

    [ObservableProperty]
    private bool canUndo;

    [ObservableProperty]
    private bool canRedo;

    [ObservableProperty]
    private string searchQuery = "";

    [ObservableProperty]
    private string searchSummary = "";

    [ObservableProperty]
    private JobItem? selectedJob;

    [ObservableProperty]
    private bool isQueuePaused;

    [ObservableProperty]
    private string queuePauseLabel = "";

    [ObservableProperty]
    private string pagesHeader = "";

    [ObservableProperty]
    private string pagesOfLabel = "";

    [ObservableProperty]
    private string dirtyText = "";

    public bool HasArchive => this._session.HasArchive;

    public bool HasSearchQuery => !string.IsNullOrWhiteSpace(this.SearchQuery);

    public bool HasOutline => this.Outline.Count != 0;

    public bool IsOutlineEmpty => !this.HasOutline;

    public bool HasJournal => this.Journal.Count != 0;

    public bool IsJournalEmpty => !this.HasJournal;

    public bool HasJobs => this.Jobs.Count != 0;

    public bool IsJobsEmpty => !this.HasJobs;

    public bool CanToggleSelectedJob => this.SelectedJob?.CanPause == true;

    public bool CanCancelSelectedJob => this.SelectedJob?.CanCancel == true;

    public bool CanRetrySelectedJob => this.SelectedJob?.CanRetry == true;

    public bool SelectedJobHasOutput => this.SelectedJob?.HasOutput == true;

    public bool CanRetryFailed => this.Jobs.Any(job => job.CanRetry);

    public bool CanPauseQueue => this.IsBusy
        || this.IsQueuePaused
        || this.Jobs.Any(job => job.State is JobState.Queued or JobState.Running or JobState.Paused);

    public Func<Task<UnsavedChangesChoice>>? UnsavedChangesPrompt { get; set; }

    public string TargetFolderPath {
        get {
            if (this.SelectedNode == null) {
                return "";
            }
            if (this.SelectedNode.IsFolder) {
                return this.SelectedNode.Path;
            }
            return this.SelectedNode.Node.Parent?.Path ?? "";
        }
    }

    public IReadOnlyDictionary<string, string> ArchiveMetadata =>
        this._session.Info?.Metadata
        ?? new Dictionary<string, string>(StringComparer.Ordinal);

    public IArchivePrintService ArchivePrintService => this._printService;

    public Task<Bitmap?> RenderPrintPreviewPageAsync(
        int pageIndex,
        int maxSize,
        CancellationToken cancellationToken = default) {
        return this._session.RenderThumbnailAsync(pageIndex, maxSize, cancellationToken);
    }

    public Task<IReadOnlyList<PrintLayoutPage>> ReadPrintLayoutPagesAsync(
        IReadOnlyList<int> pageIndices,
        CancellationToken cancellationToken = default) {

        string archivePath = this._session.ArchivePath
            ?? throw new InvalidOperationException("The archive is not open.");
        return Task.Run(
            () => PrintSheetPdfComposer.ReadLayoutPages(archivePath, pageIndices, cancellationToken),
            cancellationToken);
    }

    public async Task<bool> SavePendingForPrintAsync() {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        if (!this._session.HasUnsavedChanges) {
            return true;
        }
        return await this.RunAsync(Loc.T("Progress.Stage.Save"), "Save", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress).ConfigureAwait(true);
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F("Status.Saved", this._session.ArchivePath ?? "");
        });
    }

    public async Task<bool> PrintAsync(
        ArchivePrintRequest request,
        CancellationToken cancellationToken = default) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        string archive = this._session.ArchivePath!;
        var effectiveRequest = new ArchivePrintRequest {
            ArchivePath = archive,
            PageIndices = request.PageIndices,
            PrinterName = request.PrinterName,
            Paper = request.Paper,
            Orientation = request.Orientation,
            PagesPerSheet = request.PagesPerSheet,
            Copies = request.Copies,
            Title = request.Title,
            KeepPdfPath = request.KeepPdfPath,
        };
        return await this.RunAsync(Loc.T("Status.Printing"), "Print", async (operationToken, progress) => {
            await this.SavePendingIfDirtyAsync(operationToken, progress);
            ArchivePrintResult result = await Task.Run(
                () => this._printService.Print(effectiveRequest, operationToken, progress),
                operationToken).ConfigureAwait(true);
            this.Status = Loc.F(
                "Status.PrintDone",
                result.PageCount,
                result.SheetCount,
                result.PrinterName);
        }, cancellationToken);
    }

    public void ApplySettings(AppSettings settings) {
        this._session.CreationSettings = new ArchiveCreationSettings(
            settings.DefaultProfile,
            settings.CreateDpi,
            settings.IncludeRootFolder,
            settings.Recursive,
            settings.PreserveHierarchy) {
            Mode = settings.FolderImportMode,
        };
    }

    public async Task<bool> OpenAsync(string path) {
        return await this.RunAsync(
            Loc.T("Status.Opening"),
            "Read",
            async (cancellationToken, progress) => {
                if (this._session.HasArchive && this._session.HasUnsavedChanges) {
                    if (!await this.ResolveUnsavedChangesAsync(inJob: true, cancellationToken, progress).ConfigureAwait(true)) {
                        throw new OperationCanceledException();
                    }
                }
                await Task.Run(() => this._session.Load(path), cancellationToken);
                this._documentVersion++;
                this._pendingJobOutput = path;
                this.Rebuild();
                this.NotifyEditState();
                this.Status = Loc.F("Status.Opened", path);
            },
            bindToCurrentDocument: false);
    }

    public async Task<bool> ResolveUnsavedChangesAsync(
        bool inJob,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (!this._session.HasUnsavedChanges) {
            return true;
        }
        UnsavedChangesChoice choice = this.UnsavedChangesPrompt == null
            ? UnsavedChangesChoice.Cancel
            : await this.UnsavedChangesPrompt().ConfigureAwait(true);
        switch (choice) {
            case UnsavedChangesChoice.Save:
                if (inJob) {
                    await this._session.SaveAsync(cancellationToken, progress).ConfigureAwait(true);
                    this.Rebuild();
                    this.NotifyEditState();
                    return true;
                }
                return await this.SaveAsync();
            case UnsavedChangesChoice.Discard:
                if (inJob) {
                    await this.DiscardPendingChangesAsync(cancellationToken).ConfigureAwait(true);
                    return true;
                }
                return await this.RunAsync(Loc.T("History.Discard"), "Edit", async (cancellationToken, _) => {
                    await this.DiscardPendingChangesAsync(cancellationToken).ConfigureAwait(true);
                }, CancellationToken.None, bindToCurrentDocument: true);
            default:
                return false;
        }
    }

    public async Task DiscardPendingChangesAsync(CancellationToken cancellationToken = default) {
        if (!this._session.HasUnsavedChanges) {
            return;
        }
        await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            this._session.DiscardChanges();
        }, cancellationToken).ConfigureAwait(true);
        if (this._session.HasArchive) {
            this.Rebuild();
            this.NotifyEditState();
        }
    }

    public Task<bool> CreateAsync(
        IReadOnlyList<string> sources,
        string outputPath,
        bool includeRootFolder,
        CancellationToken cancellationToken = default,
        bool allowOverwrite = false) {

        return this.CreateAsync(
            sources,
            outputPath,
            this._session.CreationSettings with {
                IncludeRootFolder = includeRootFolder,
                Mode = ImportMode.OneDocument,
            },
            cancellationToken,
            allowOverwrite: allowOverwrite);
    }

    public async Task<bool> CreateAsync(
        IReadOnlyList<string> sources,
        string outputPath,
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken = default,
        Func<string, CancellationToken, bool>? confirmSkipImage = null,
        IReadOnlyList<ImportSource>? logicalSources = null,
        bool allowOverwrite = false,
        IReadOnlyCollection<string>? approvedOverwritePaths = null) {

        return await this.RunAsync(
            Loc.T("Status.Creating"),
            "Create",
            async (operationToken, progress) => {
                await this.SavePendingIfDirtyAsync(operationToken, progress);
                if (settings.Mode == ImportMode.OneDocument) {
                    ArchiveCreationResult result = await this._session.CreateAsync(
                        sources,
                        outputPath,
                        settings,
                        operationToken,
                        progress,
                        confirmSkipImage,
                        logicalSources,
                        allowOverwrite);
                    this._documentVersion++;
                    this._pendingJobOutput = outputPath;
                    this.Rebuild();
                    this.NotifyEditState();
                    this.Status = result.SkippedSourceCount == 0
                        ? Loc.F("Status.Created", outputPath)
                        : Loc.F("Status.CreatedSkipped", outputPath, result.SkippedSourceCount);
                    return;
                }
                ArchiveBatchCreationResult batch = await this._session.CreateBatchAsync(
                    sources,
                    outputPath,
                    settings,
                    operationToken,
                    progress,
                    confirmSkipImage,
                    logicalSources,
                    allowOverwrite,
                    approvedOverwritePaths);
                this._documentVersion++;
                this._pendingJobOutput = outputPath;
                this.Rebuild();
                this.NotifyEditState();
                this.Status = batch.SkippedSourceCount == 0
                    ? Loc.F("Status.BatchCreated", batch.Documents.Count, batch.PageCount, outputPath)
                    : Loc.F("Status.BatchCreatedSkipped", batch.Documents.Count, batch.PageCount, outputPath, batch.SkippedSourceCount);
            },
            cancellationToken,
            bindToCurrentDocument: false);
    }

    public async Task<bool> AddAsync(
        IReadOnlyList<string> sources,
        CancellationToken cancellationToken = default) {

        string? folder = this.SelectedNode == null
            ? null
            : this.SelectedNode.IsFolder
                ? this.SelectedNode.Path
                : this.SelectedNode.Node.Parent?.Path;
        return await this.AddToFolderAsync(sources, folder, cancellationToken);
    }

    public async Task<bool> CreateFromPdfAsync(
        string pdfPath,
        string outputPath,
        ArchiveCreationSettings settings,
        bool allowOverwrite = false,
        PdfRenderOptions? renderOptions = null) {

        return await this.RunAsync(Loc.T("Status.ImportPdf"), "Import", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            var render = renderOptions ?? new PdfRenderOptions();
            if (render.Dpi <= 0) {
                render.Dpi = settings.Dpi > 0 ? settings.Dpi : 300;
            }
            await this._session.CreateFromPdfAsync(
                pdfPath,
                outputPath,
                render,
                settings,
                cancellationToken,
                progress,
                allowOverwrite);
            this._pendingJobOutput = outputPath;
            this._documentVersion++;
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F("Status.CreatedFromPdf", outputPath);
        }, bindToCurrentDocument: false);
    }

    public async Task<bool> AddPdfAsync(
        string pdfPath,
        string? folderPath,
        PdfRenderOptions? renderOptions = null) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        ArchiveCreationSettings settings = this._session.CreationSettings;
        return await this.RunAsync(Loc.T("Status.AddingPdf"), "Import", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            string archive = this._session.ArchivePath!;
            var render = renderOptions ?? new PdfRenderOptions();
            if (render.Dpi <= 0) {
                render.Dpi = settings.Dpi > 0 ? settings.Dpi : 300;
            }
            await this._session.AddPdfAsync(
                archive,
                pdfPath,
                folderPath,
                render,
                settings,
                cancellationToken,
                progress);
            this.Rebuild(folderPath ?? "");
            this.NotifyEditState();
            this.Status = Loc.F("Status.PdfAdded", this.PageCount);
        });
    }

    public async Task<PrintJobOutcome> AddPrintedPdfAsync(
        string pdfPath,
        PrintJobTarget target,
        PdfRenderOptions renderOptions,
        ArchiveCreationOptions creationOptions,
        CancellationToken cancellationToken = default) {

        PrintJobOutcome? outcome = null;
        string message = Loc.T("Status.ImportPdf");
        await this.RunAsyncCoreAsync(
            message,
            "Import",
            async context => {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    context.CancellationToken,
                    cancellationToken);
                IProgress<ArchiveProgress> progress = context.CreateProgress(message);
                linked.Token.ThrowIfCancellationRequested();
                string archivePath = Path.GetFullPath(target.ArchivePath!.Trim());
                bool archiveIsOpen = ArchivePathSanitizer.AreSamePath(this._session.ArchivePath, archivePath);
                if (archiveIsOpen) {
                    await this.SavePendingIfDirtyAsync(linked.Token, progress).ConfigureAwait(true);
                }
                outcome = await Task.Run(
                    () => PrintJobProcessor.AddToArchiveDirect(
                        pdfPath,
                        target,
                        renderOptions,
                        creationOptions,
                        linked.Token,
                        progress,
                        this._pdfService,
                        this._inspector,
                        this._editor),
                    linked.Token).ConfigureAwait(true);
                if (archiveIsOpen) {
                    this._documentVersion++;
                    this._pendingJobOutput = archivePath;
                    try {
                        await Task.Run(
                            () => this._session.Load(archivePath),
                            CancellationToken.None).ConfigureAwait(true);
                        this.Rebuild(target.FolderPath ?? "");
                        this.NotifyEditState();
                        this.Status = Loc.F("Status.PdfAdded", this.PageCount);
                    } catch (Exception exception) {
                        this.Status = Loc.F("Status.Error", exception.Message);
                    }
                } else {
                    this._pendingJobOutput = outcome.OutputPath;
                    this.Status = Loc.F("Status.PdfAdded", outcome.PageCount);
                }
            },
            cancellationToken,
            bindToCurrentDocument: false).ConfigureAwait(true);
        if (outcome == null) {
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(this.Status);
        }
        return outcome;
    }

    public async Task<bool> OcrAsync(OcrOptions options, string? nodePath = null) {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        options.NodePath ??= nodePath;
        string archive = this._session.ArchivePath!;
        return await this.RunAsync(Loc.T("Status.Ocr"), "Ocr", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            int count = await this._session.OcrAsync(
                archive,
                options,
                cancellationToken,
                progress);
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F("Status.OcrDone", count);
        });
    }

    public async Task<IReadOnlyList<TextSearchMatch>> SearchTextAsync(
        string query,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        string? expectedArchivePath = null) {

        if (!this._session.HasArchive) {
            throw new InvalidOperationException(Loc.T("Status.OpenFirst"));
        }
        options ??= new TextSearchOptions();
        string archive = expectedArchivePath ?? this._session.ArchivePath!;
        IReadOnlyList<TextSearchMatch> results = Array.Empty<TextSearchMatch>();
        bool completed = await this.RunAsyncCoreAsync(Loc.T("TextSearch.Searching"), "Read", async context => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                context.CancellationToken,
                cancellationToken);
            linked.Token.ThrowIfCancellationRequested();
            if (!this.IsSamePath(this._session.ArchivePath, archive)) {
                throw new InvalidOperationException(Loc.T("Status.DocumentChanged"));
            }
            IProgress<ArchiveProgress> progress = context.CreateProgress(Loc.T("TextSearch.Searching"));
            await this.SavePendingIfDirtyAsync(linked.Token, progress).ConfigureAwait(true);
            results = await this._session.SearchTextAsync(
                archive,
                query,
                options,
                linked.Token,
                progress).ConfigureAwait(true);
        }, cancellationToken, bindToCurrentDocument: true).ConfigureAwait(true);
        if (!completed) {
            if (cancellationToken.IsCancellationRequested) {
                throw new OperationCanceledException(cancellationToken);
            }
            throw new InvalidOperationException(
                string.IsNullOrWhiteSpace(this.Status) ? Loc.T("TextSearch.Searching") : this.Status);
        }
        return results;
    }

    public async Task<bool> ExportTextAsync(
        string outputPath,
        string? nodePath,
        bool includePageHeaders,
        IReadOnlyList<string>? nodePaths = null) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        string archive = this._session.ArchivePath!;
        bool hasMultipleNodes = nodePaths is { Count: > 0 };
        var options = new TextExportOptions {
            NodePath = hasMultipleNodes ? null : nodePath,
            NodePaths = hasMultipleNodes ? nodePaths : null,
            IncludePageHeaders = includePageHeaders,
            HeaderFormat = Loc.T("ExportText.HeaderFormat"),
        };
        return await this.RunAsync(Loc.T("Status.ExportText"), "Export", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            this._pendingJobOutput = outputPath;
            TextExportResult result = await this._session.ExportTextAsync(
                archive,
                outputPath,
                options,
                cancellationToken,
                progress);
            this.Status = Loc.F("Status.ExportTextDone", result.ExportedPageCount);
        });
    }

    public async Task<bool> ExportPdfAsync(
        string outputPath,
        string? nodePath,
        bool allPages,
        bool includeTextLayer,
        bool includeOutline = true,
        PdfExportOptions? exportOptions = null,
        IReadOnlyList<string>? nodePaths = null) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        string archive = this._session.ArchivePath!;
        PdfExportOptions? effectiveExportOptions = allPages
            ? WithoutNodeSelection(exportOptions)
            : exportOptions;
        return await this.RunAsync(Loc.T("Status.ExportPdf"), "Export", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            this._pendingJobOutput = outputPath;
            int count = await this._session.ExportPdfAsync(
                archive,
                outputPath,
                allPages ? null : nodePath,
                null,
                includeTextLayer,
                includeOutline,
                cancellationToken,
                progress,
                effectiveExportOptions,
                allPages ? null : nodePaths);
            this.Status = Loc.F("Status.ExportPdfDone", count);
        });
    }

    public async Task<bool> ExportTiffAsync(
        string outputPath,
        string? nodePath,
        bool allPages,
        IReadOnlyList<string>? nodePaths = null) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        string archive = this._session.ArchivePath!;
        return await this.RunAsync(Loc.T("Status.ExportTiff"), "Export", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            this._pendingJobOutput = outputPath;
            int count = await this._session.ExportTiffAsync(
                archive,
                outputPath,
                allPages ? null : nodePath,
                null,
                cancellationToken,
                progress,
                allPages ? null : nodePaths);
            this.Status = Loc.F("Status.ExportTiffDone", count);
        });
    }

    public async Task<bool> AddToFolderAsync(
        IReadOnlyList<string> sources,
        string? folderPath,
        CancellationToken cancellationToken = default) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(
            Loc.T("Status.AddingPages"),
            "Edit",
            async (operationToken, progress) => {
                await this._session.AddAsync(sources, folderPath, operationToken, progress);
                string select = folderPath ?? "";
                this.Rebuild(select);
                this.NotifyEditState();
                this.Status = Loc.F("Status.AddedPages", this.PageCount);
            },
            cancellationToken);
    }

    public async Task<bool> CreateFolderAsync(string folderPath) {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("Status.CreatingFolder"), "Edit", async (cancellationToken, _) => {
            await this._session.CreateFolderAsync(folderPath, cancellationToken);
            this.Rebuild(folderPath);
            this.NotifyEditState();
            this.Status = Loc.F("Status.CreatedFolder", folderPath);
        });
    }

    public async Task<bool> RenameAsync(string path, string newName) {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        int slash = path.LastIndexOf('/');
        string newPath = slash < 0 ? newName : path.Substring(0, slash + 1) + newName;
        return await this.RunAsync(Loc.T("Status.Renaming"), "Edit", async (cancellationToken, _) => {
            await this._session.RenameAsync(path, newName, cancellationToken);
            this.Rebuild(newPath);
            this.NotifyEditState();
            this.Status = Loc.F("Status.Renamed", newPath);
        });
    }

    public Task<bool> MoveAsync(
        string path,
        string destinationFolder,
        string? beforePath,
        string? afterPath) {

        return this.MoveManyAsync(
            new[] { path },
            destinationFolder,
            beforePath,
            afterPath);
    }

    public async Task<bool> MoveManyAsync(
        IReadOnlyList<string> paths,
        string destinationFolder,
        string? beforePath,
        string? afterPath) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        if (paths.Count == 0) {
            return false;
        }
        string firstPath = paths[0];
        int slash = firstPath.LastIndexOf('/');
        string firstName = slash < 0 ? firstPath : firstPath.Substring(slash + 1);
        string newPath = string.IsNullOrEmpty(destinationFolder)
            ? firstName
            : destinationFolder + "/" + firstName;
        return await this.RunAsync(Loc.T("Status.Moving"), "Edit", async (cancellationToken, _) => {
            await this._session.MoveManyAsync(
                paths,
                destinationFolder,
                beforePath,
                afterPath,
                cancellationToken);
            this.Rebuild(newPath);
            this.NotifyEditState();
            this.Status = paths.Count == 1
                ? Loc.F("Status.MovedOne", newPath)
                : Loc.F("Status.MovedMany", paths.Count);
        });
    }

    public async Task<bool> RemoveAsync(string path, bool keepPages) {
        return await this.RemoveManyAsync(new[] { path }, keepPages);
    }

    public async Task<bool> RemoveManyAsync(IReadOnlyList<string> paths, bool keepPages) {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        if (paths.Count == 0) {
            return false;
        }
        string firstPath = paths[0];
        string parentPath = GetCommonParentPath(paths);
        return await this.RunAsync(Loc.T("Status.Removing"), "Edit", async (cancellationToken, _) => {
            await this._session.RemoveManyAsync(paths, keepPages, cancellationToken);
            this.Rebuild(parentPath);
            this.NotifyEditState();
            this.Status = paths.Count == 1
                ? Loc.F("Status.Removed", firstPath)
                : Loc.F("Status.RemovedMany", paths.Count);
        });
    }

    public async Task<bool> ExtractAsync(
        string destinationRoot,
        ArchiveExtractionFormat format,
        ExtractionOptions options,
        string? nodePath = null,
        Func<ExtractionConflict, CancellationToken, ExtractionConflictResolution>? resolveConflict = null,
        IReadOnlyList<string>? nodePaths = null) {

        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        string? node = null;
        IReadOnlyList<string>? nodes = null;
        if (!options.AllPages) {
            if (nodePaths is { Count: > 0 }) {
                nodes = nodePaths;
            } else {
                node = nodePath ?? this.SelectedNode?.Path;
            }
        }
        return await this.RunAsync(Loc.T("Status.Extracting"), "Extract", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            this._pendingJobOutput = destinationRoot;
            int count = await this._session.ExtractAsync(
                destinationRoot,
                node,
                format,
                options.RestoreOriginalPaths,
                options.StripRoot,
                options.Flat,
                options.Overwrite,
                resolveConflict,
                cancellationToken,
                progress,
                nodes);
            this.Status = Loc.F("Status.Extracted", count);
        });
    }

    public async Task<bool> TestAsync() {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("Status.Testing"), "Read", async (cancellationToken, progress) => {
            await this.SavePendingIfDirtyAsync(cancellationToken, progress);
            ArchiveInfo info = await this._session.TestAsync(cancellationToken);
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F(
                "Status.TestPassed",
                info.PageCount,
                info.HasManifest ? Loc.T("Properties.Yes") : Loc.T("Properties.No"));
        });
    }

    public async Task<bool> RefreshAsync() {
        if (!this._session.HasArchive) {
            return false;
        }
        string path = this._session.ArchivePath!;
        return await this.RunAsync(
            Loc.T("Status.Opening"),
            "Read",
            async (cancellationToken, progress) => {
                if (this._session.HasUnsavedChanges) {
                    if (!await this.ResolveUnsavedChangesAsync(inJob: true, cancellationToken, progress).ConfigureAwait(true)) {
                        throw new OperationCanceledException();
                    }
                }
                await Task.Run(() => this._session.Load(path), cancellationToken);
                this._documentVersion++;
                this._pendingJobOutput = path;
                this.Rebuild();
                this.NotifyEditState();
                this.Status = Loc.F("Status.Opened", path);
            });
    }

    private async Task SavePendingIfDirtyAsync(
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        if (!this._session.HasUnsavedChanges) {
            return;
        }
        await this._session.SaveIfDirtyAsync(cancellationToken, progress).ConfigureAwait(true);
        this.NotifyEditState();
    }

    public async Task<bool> SaveAsync() {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("Progress.Stage.Save"), "Edit", async (cancellationToken, progress) => {
            await this._session.SaveIfDirtyAsync(cancellationToken, progress);
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F("Status.Saved", this._session.ArchivePath ?? "");
        });
    }

    public async Task<bool> SaveAsAsync(string targetPath) {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("Progress.Stage.Save"), "Edit", async (cancellationToken, progress) => {
            await this._session.SaveAsAsync(targetPath, cancellationToken, progress);
            this._documentVersion++;
            this._pendingJobOutput = targetPath;
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.F("Status.SaveAsDone", targetPath);
        });
    }

    public async Task<bool> UndoAsync() {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("History.Undo"), "Edit", async (cancellationToken, _) => {
            cancellationToken.ThrowIfCancellationRequested();
            bool changed = await Task.Run(
                () => this._session.Undo(),
                cancellationToken).ConfigureAwait(true);
            if (!changed) {
                this.NotifyEditState();
                this.Status = Loc.T("Status.NothingToUndo");
                return;
            }
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.T("Status.Undone");
        }, CancellationToken.None, bindToCurrentDocument: true);
    }

    public async Task<bool> RedoAsync() {
        if (!this._session.HasArchive) {
            this.Status = Loc.T("Status.OpenFirst");
            return false;
        }
        return await this.RunAsync(Loc.T("History.Redo"), "Edit", async (cancellationToken, _) => {
            cancellationToken.ThrowIfCancellationRequested();
            bool changed = await Task.Run(
                () => this._session.Redo(),
                cancellationToken).ConfigureAwait(true);
            if (!changed) {
                this.NotifyEditState();
                this.Status = Loc.T("Status.NothingToRedo");
                return;
            }
            this.Rebuild();
            this.NotifyEditState();
            this.Status = Loc.T("Status.Redone");
        }, CancellationToken.None, bindToCurrentDocument: true);
    }

    public void ClearSearch() {
        this.SearchQuery = "";
    }

    public void ClearJournal() {
        this.Journal.Clear();
        this.OnPropertyChanged(nameof(HasJournal));
        this.OnPropertyChanged(nameof(IsJournalEmpty));
    }

    public void ResumeQueueForClose() {
        if (this._jobs.IsQueuePaused) {
            this._jobs.ResumeAll();
        }
    }

    public void ToggleQueuePause() {
        if (this._jobs.IsQueuePaused) {
            this._jobs.ResumeAll();
        } else {
            this._jobs.PauseAll();
        }
    }

    public void ToggleJobPause(JobItem? job) {
        this._jobs.TogglePause(job);
    }

    public void CancelJob(JobItem? job) {
        if (job != null) {
            this._jobs.CancelJob(job);
        }
    }

    public void RetryJob(JobItem? job) {
        if (job != null) {
            this._jobs.Retry(job);
        }
    }

    public void RetryFailedJobs() {
        this._jobs.RetryFailed();
    }

    public string BuildJobsReport() => this._jobs.BuildReportText();

    private void OnLanguageChanged() {
        this.RefreshLocalization();
    }

    public void RefreshLocalization() {
        this.UpdateStatusLabels();
        this.OnPropertyChanged(nameof(PagesHeader));
        this.OnPropertyChanged(nameof(PagesOfLabel));
        this.OnPropertyChanged(nameof(DirtyText));
        this.OnPropertyChanged(nameof(ArchivePath));
        this.SearchSummary = this.HasSearchQuery
            ? Loc.F("Search.Summary", this._searchMatchCount)
            : "";
        this.UpdateProperties();
        this.UpdateOutline();
    }

    public void CancelOperation() {
        this._jobs.CancelActive();
        if (this.IsBusy) {
            this.CanCancel = false;
            this.ProgressText = Loc.T("Status.ProgressCancel");
        }
    }

    public bool GoToPage(int pageNumber) {
        if (pageNumber < 1 || pageNumber > this.PageCount) {
            return false;
        }
        PageItemViewModel? page = this.Pages.FirstOrDefault(item => item.PageIndex == pageNumber - 1);
        if (page == null) {
            return false;
        }
        this.SelectedPage = page;
        this.SyncNodeFromPage(page);
        return true;
    }

    public ArchiveNodeViewModel? FindNode(string? path) {
        return string.IsNullOrEmpty(path) ? null : FindNodeByPath(this.Nodes, path!);
    }

    public void Dispose() {
        if (this._disposed) {
            return;
        }
        this._disposed = true;
        this._jobs.ActiveJobChanged -= this.OnActiveJobChanged;
        this._jobs.QueueStateChanged -= this.OnQueueStateChanged;
        this._jobs.JournalLogged -= this.OnJournalLogged;
        LocalizationManager.LanguageChanged -= this.OnLanguageChanged;
        this._jobs.Dispose();
        this._previewCancellation?.Cancel();
        this._previewCancellation?.Dispose();
        this._previewCancellation = null;
        this._thumbnailCancellation?.Cancel();
        this._thumbnailCancellation?.Dispose();
        this._thumbnailCancellation = null;
        this.Preview?.Dispose();
        this.Preview = null;
        foreach (PageItemViewModel page in this.Pages) {
            page.Dispose();
        }
    }

    partial void OnSelectedNodeChanged(ArchiveNodeViewModel? value) {
        this.OnPropertyChanged(nameof(this.TargetFolderPath));
        this.UpdateProperties();
        if (this._syncingSelection || value == null || value.IsFolder) {
            return;
        }
        PageItemViewModel? page = this.Pages.FirstOrDefault(
            item => item.PageIndex == value.PageIndex);
        if (page != null && !ReferenceEquals(page, this.SelectedPage)) {
            this._syncingSelection = true;
            try {
                this.SelectedPage = page;
            } finally {
                this._syncingSelection = false;
            }
        }
    }

    partial void OnSelectedPageChanged(PageItemViewModel? value) {
        this.SyncNodeFromPage(value);
        this.UpdateProperties();
        _ = this.UpdatePreviewAsync(value);
    }

    partial void OnSelectedJobChanged(JobItem? value) {
        this.NotifySelectedJobState();
    }

    partial void OnPageCountChanged(int value) {
        this.PagesHeader = Loc.F("Pages.Header", value);
        this.PagesOfLabel = Loc.F("Pages.Of", value);
    }

    partial void OnSearchQueryChanged(string value) {
        this.OnPropertyChanged(nameof(this.HasSearchQuery));
        this.ApplySearchFilter();
    }

    partial void OnStatusChanged(string value) {
        if (!this.IsBusy) {
            this.AppendJournal(value, "Info");
        }
    }

    private void UpdateStatusLabels() {
        this.PagesHeader = Loc.F("Pages.Header", this.PageCount);
        this.PagesOfLabel = Loc.F("Pages.Of", this.PageCount);
        this.DirtyText = Loc.T("Status.Unsaved");
        this.QueuePauseLabel = this._jobs.IsQueuePaused ? Loc.T("Jobs.ResumeAll") : Loc.T("Jobs.PauseAll");
    }

    private void NotifyEditState() {
        this.IsDirty = this._session.HasUnsavedChanges;
        this.CanUndo = this._session.CanUndo;
        this.CanRedo = this._session.CanRedo;
        this.OnPropertyChanged(nameof(this.HasArchive));
        this.OnPropertyChanged(nameof(this.TargetFolderPath));
    }

    private void SyncNodeFromPage(PageItemViewModel? page) {
        if (this._syncingSelection || page == null) {
            return;
        }
        ArchiveNodeViewModel? node = FindNodeByPageIndex(this.Nodes, page.PageIndex);
        if (node != null && !ReferenceEquals(node, this.SelectedNode)) {
            this._syncingSelection = true;
            try {
                this.SelectedNode = node;
            } finally {
                this._syncingSelection = false;
            }
        }
    }

    private static ArchiveNodeViewModel? FindNodeByPath(
        IEnumerable<ArchiveNodeViewModel> nodes,
        string path) {

        foreach (ArchiveNodeViewModel node in nodes) {
            if (string.Equals(node.Path, path, StringComparison.Ordinal)) {
                return node;
            }
            ArchiveNodeViewModel? nested = FindNodeByPath(node.Children, path);
            if (nested != null) {
                return nested;
            }
        }
        return null;
    }

    private static ArchiveNodeViewModel? FindNodeByPageIndex(
        IEnumerable<ArchiveNodeViewModel> nodes,
        int pageIndex) {

        foreach (ArchiveNodeViewModel node in nodes) {
            if (!node.IsFolder && node.PageIndex == pageIndex) {
                return node;
            }
            ArchiveNodeViewModel? nested = FindNodeByPageIndex(node.Children, pageIndex);
            if (nested != null) {
                return nested;
            }
        }
        return null;
    }

    private async Task UpdatePreviewAsync(PageItemViewModel? page) {
        this._previewCancellation?.Cancel();
        this._previewCancellation?.Dispose();
        this._previewCancellation = null;

        if (page == null || !this._session.HasArchive) {
            this.Preview?.Dispose();
            this.Preview = null;
            this.PageInfo = "";
            return;
        }

        Bitmap? previous = this.Preview;
        this.Preview = null;
        previous?.Dispose();
        this.PageInfo = Loc.F("Preview.Loading", page.PageIndex + 1);
        int generation = this._generation;
        var cancellation = new CancellationTokenSource();
        this._previewCancellation = cancellation;
        try {
            Bitmap bitmap = await this._session.RenderPageAsync(
                page.PageIndex,
                cancellation.Token);
            if (cancellation.IsCancellationRequested
                || generation != this._generation) {
                bitmap.Dispose();
                return;
            }
            this.Preview = bitmap;
            this.PageInfo = page.Path;
        } catch (OperationCanceledException) {
        } catch (Exception exception) {
            if (!cancellation.IsCancellationRequested && generation == this._generation) {
                this.PageInfo = exception.Message;
            }
        }
    }

    private async Task LoadThumbnailsAsync(int generation, CancellationToken cancellationToken) {
        foreach (PageItemViewModel page in this.Pages) {
            if (cancellationToken.IsCancellationRequested || generation != this._generation) {
                return;
            }
            page.IsThumbnailLoading = true;
            try {
                Bitmap? bitmap = await this._session.RenderThumbnailAsync(
                    page.PageIndex,
                    120,
                    cancellationToken);
                if (cancellationToken.IsCancellationRequested || generation != this._generation) {
                    bitmap?.Dispose();
                    return;
                }
                page.Thumbnail?.Dispose();
                page.Thumbnail = bitmap;
            } catch (OperationCanceledException) {
                return;
            } catch {
            } finally {
                page.IsThumbnailLoading = false;
            }
        }
    }

    private static string GetCommonParentPath(IReadOnlyList<string> paths) {
        string? common = null;
        foreach (string path in paths) {
            int slash = path.LastIndexOf('/');
            string parent = slash < 0 ? "" : path.Substring(0, slash);
            if (common == null) {
                common = parent;
                continue;
            }
            var left = common.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var right = parent.Split('/', StringSplitOptions.RemoveEmptyEntries);
            int length = 0;
            while (length < left.Length
                && length < right.Length
                && string.Equals(left[length], right[length], StringComparison.Ordinal)) {
                length++;
            }
            common = length == 0 ? "" : string.Join("/", left.Take(length));
        }
        return common ?? "";
    }

    private void Rebuild(string? selectPath = null) {
        ArchiveInfo info = this._session.Info
            ?? throw new InvalidOperationException("Archive is not open.");
        string? previousPath = selectPath ?? this.SelectedNode?.Path;
        var expandedPaths = new HashSet<string>(StringComparer.Ordinal);
        CollectExpandedPaths(this.Nodes, expandedPaths);
        if (!string.IsNullOrEmpty(previousPath)) {
            AddAncestorPaths(previousPath!, expandedPaths);
            expandedPaths.Add(previousPath!);
        }

        this._generation++;
        this._previewCancellation?.Cancel();
        this._previewCancellation?.Dispose();
        this._previewCancellation = null;
        this._thumbnailCancellation?.Cancel();
        this._thumbnailCancellation?.Dispose();
        this._thumbnailCancellation = null;
        this.Preview?.Dispose();
        this.Preview = null;
        this.PageInfo = "";
        foreach (PageItemViewModel page in this.Pages) {
            page.Dispose();
        }

        this.BuildVisibleNodes(info, expandedPaths);
        this.Pages.Clear();
        foreach (ArchivePage page in info.Tree.EnumeratePages()) {
            this.Pages.Add(new PageItemViewModel(page));
        }
        this.ArchivePath = info.Path;
        this.PageCount = info.PageCount;
        this.UpdateProperties();
        this.UpdateOutline();
        this.OnPropertyChanged(nameof(this.HasArchive));
        this.OnPropertyChanged(nameof(this.TargetFolderPath));

        ArchiveNodeViewModel? desiredNode = previousPath == null
            ? null
            : FindNodeByPath(this.Nodes, previousPath);
        if (desiredNode is { IsFolder: true } && !desiredNode.IsExpanded) {
            desiredNode.IsExpanded = true;
        }
        PageItemViewModel? desiredPage = desiredNode != null && !desiredNode.IsFolder
            ? this.Pages.FirstOrDefault(page => page.PageIndex == desiredNode.PageIndex)
            : this.Pages.FirstOrDefault();

        this._syncingSelection = true;
        try {
            this.SelectedNode = desiredNode ?? this.Nodes.FirstOrDefault();
            this.SelectedPage = desiredPage;
        } finally {
            this._syncingSelection = false;
        }

        var cancellation = new CancellationTokenSource();
        this._thumbnailCancellation = cancellation;
        int generation = this._generation;
        _ = this.LoadThumbnailsAsync(generation, cancellation.Token);
    }

    private void BuildVisibleNodes(ArchiveInfo info, ISet<string> expandedPaths) {
        string? query = this.SearchQuery?.Trim();
        this.Nodes.Clear();
        int matches = 0;
        foreach (ArchiveNode child in info.Tree.Root.Children) {
            ArchiveNodeViewModel? node = this.CreateNodeViewModel(
                child,
                expandedPaths,
                string.IsNullOrEmpty(query) ? null : query,
                includeAll: string.IsNullOrEmpty(query),
                ref matches);
            if (node != null) {
                this.Nodes.Add(node);
            }
        }
        this._searchMatchCount = matches;
        this.SearchSummary = string.IsNullOrEmpty(query)
            ? ""
            : Loc.F("Search.Summary", matches);
    }

    private ArchiveNodeViewModel? CreateNodeViewModel(
        ArchiveNode node,
        ISet<string> expandedPaths,
        string? query,
        bool includeAll,
        ref int matches) {

        if (node is ArchivePage) {
            bool explicitMatch = query != null
                && (Contains(query, node.Name) || Contains(query, node.Path));
            bool match = includeAll || query == null || explicitMatch;
            if (match) {
                if (explicitMatch) {
                    matches++;
                }
                return new ArchiveNodeViewModel(node, expandedPaths);
            }
            return null;
        }

        var folder = (ArchiveFolder)node;
        bool selfMatch = query != null && (Contains(query, folder.Name) || Contains(query, folder.Path));
        if (selfMatch) {
            matches++;
        }
        bool childIncludeAll = includeAll || selfMatch;
        var children = new List<ArchiveNodeViewModel>();
        foreach (ArchiveNode child in folder.Children) {
            ArchiveNodeViewModel? childNode = this.CreateNodeViewModel(
                child,
                expandedPaths,
                query,
                childIncludeAll,
                ref matches);
            if (childNode != null) {
                children.Add(childNode);
            }
        }
        bool folderMatch = includeAll || query == null || selfMatch || children.Count != 0;
        if (!folderMatch) {
            return null;
        }
        var viewModel = new ArchiveNodeViewModel(folder, expandedPaths);
        viewModel.Children.Clear();
        foreach (ArchiveNodeViewModel child in children) {
            viewModel.Children.Add(child);
        }
        if (query != null) {
            viewModel.IsExpanded = true;
        }
        return viewModel;
    }

    private static bool Contains(string value, string text) {
        return text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void ApplySearchFilter() {
        if (this._session.Info is not { } info) {
            return;
        }
        string? previousPath = this.SelectedNode?.Path;
        var expandedPaths = new HashSet<string>(StringComparer.Ordinal);
        CollectExpandedPaths(this.Nodes, expandedPaths);
        if (!string.IsNullOrEmpty(previousPath)) {
            AddAncestorPaths(previousPath!, expandedPaths);
        }
        this.BuildVisibleNodes(info, expandedPaths);
        ArchiveNodeViewModel? desiredNode = previousPath == null
            ? null
            : FindNodeByPath(this.Nodes, previousPath);
        ArchiveNodeViewModel? fallback = desiredNode ?? this.Nodes.FirstOrDefault();
        PageItemViewModel? desiredPage = fallback != null && !fallback.IsFolder
            ? this.Pages.FirstOrDefault(page => page.PageIndex == fallback.PageIndex)
            : null;
        this._syncingSelection = true;
        try {
            this.SelectedNode = fallback;
            if (desiredPage != null) {
                this.SelectedPage = desiredPage;
            }
        } finally {
            this._syncingSelection = false;
        }
    }

    private void UpdateProperties() {
        this.Properties.Clear();
        ArchiveInfo? info = this._session.Info;
        if (info == null) {
            return;
        }
        this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.DocumentSection"), "", isHeader: true));
        this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.File"), info.Path));
        try {
            if (File.Exists(info.Path)) {
                this.Properties.Add(new PropertyItemViewModel(
                    Loc.T("Properties.FileSize"),
                    FormatSize(new FileInfo(info.Path).Length)));
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
        this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.PageCount"), info.PageCount.ToString(CultureInfo.InvariantCulture)));
        this.Properties.Add(new PropertyItemViewModel(
            Loc.T("Properties.Indirect"),
            info.IsIndirect ? Loc.T("Properties.Yes") : Loc.T("Properties.No")));
        this.Properties.Add(new PropertyItemViewModel(
            Loc.T("Properties.HasManifest"),
            info.HasManifest ? Loc.T("Properties.Yes") : Loc.T("Properties.No")));
        if (info.Warnings is { Count: > 0 }) {
            this.Properties.Add(new PropertyItemViewModel(
                Loc.T("Properties.Warnings"),
                string.Join("; ", info.Warnings)));
        }
        foreach (KeyValuePair<string, string> item in info.Metadata
            .Where(pair => !string.Equals(pair.Key, ArchiveManifestSerializer.TreeMetadataKey, StringComparison.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)) {
            this.Properties.Add(new PropertyItemViewModel(MetadataLabel(item.Key), item.Value));
        }

        this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.SelectionSection"), "", isHeader: true));
        ArchiveNodeViewModel? node = this.SelectedNode;
        if (node == null) {
            this.Properties.Add(new PropertyItemViewModel("", Loc.T("Properties.None")));
        } else {
            this.Properties.Add(new PropertyItemViewModel(
                Loc.T("Properties.Kind"),
                node.IsFolder ? Loc.T("Properties.KindFolder") : Loc.T("Properties.KindPage")));
            this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.Name"), node.Name));
            this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.Path"), node.Path));
            if (node.Node is ArchivePage page) {
                this.Properties.Add(new PropertyItemViewModel(
                    Loc.T("Properties.PageNumber"),
                    (page.PageIndex + 1).ToString(CultureInfo.InvariantCulture)));
                this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.OriginalPath"), page.OriginalPath));
                if (!string.IsNullOrWhiteSpace(page.OriginalExtension)) {
                    this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.OriginalExtension"), page.OriginalExtension!));
                }
                if (page.SourceSize.HasValue) {
                    this.Properties.Add(new PropertyItemViewModel(Loc.T("Properties.SourceSize"), FormatSize(page.SourceSize.Value)));
                }
                if (page.SourceModifiedUtc.HasValue) {
                    this.Properties.Add(new PropertyItemViewModel(
                        Loc.T("Properties.SourceModified"),
                        page.SourceModifiedUtc.Value.LocalDateTime.ToString("g", CultureInfo.CurrentCulture)));
                }
            }
        }
    }

    private static string MetadataLabel(string key) {
        return key.ToLowerInvariant() switch {
            "title" => Loc.T("Properties.Title"),
            "author" => Loc.T("Properties.Author"),
            "subject" => Loc.T("Properties.Subject"),
            "keywords" => Loc.T("Properties.Keywords"),
            "creationdate" => Loc.T("Properties.CreationDate"),
            "moddate" => Loc.T("Properties.ModDate"),
            "producer" => Loc.T("Properties.Producer"),
            "creator" => Loc.T("Properties.Creator"),
            _ => key,
        };
    }

    private static string FormatSize(long bytes) {
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) {
            value /= 1024;
            unit++;
        }
        return string.Format(CultureInfo.CurrentCulture, unit == 0 ? "{0:0} {1}" : "{0:0.#} {1}", value, units[unit]);
    }

    private void UpdateOutline() {
        this.Outline.Clear();
        ArchiveInfo? info = this._session.Info;
        if (info != null) {
            try {
                IReadOnlyList<Saraff.DjVu.DjVuBookmark> bookmarks = ArchiveOutlineBuilder.Build(info.Tree, info.ExternalBookmarks);
                foreach (Saraff.DjVu.DjVuBookmark bookmark in bookmarks) {
                    this.Outline.Add(new OutlineItemViewModel(bookmark));
                }
            } catch (Exception exception) when (exception is not OutOfMemoryException) {
                this.Outline.Clear();
                if (info.OriginalBookmarks != null) {
                    foreach (Saraff.DjVu.DjVuBookmark bookmark in info.OriginalBookmarks) {
                        this.Outline.Add(new OutlineItemViewModel(bookmark));
                    }
                }
            }
        }
        this.OnPropertyChanged(nameof(this.HasOutline));
        this.OnPropertyChanged(nameof(this.IsOutlineEmpty));
    }

    private static void CollectExpandedPaths(
        IEnumerable<ArchiveNodeViewModel> nodes,
        ISet<string> expandedPaths) {

        foreach (ArchiveNodeViewModel node in nodes) {
            if (node.IsFolder && node.IsExpanded) {
                expandedPaths.Add(node.Path);
            }
            CollectExpandedPaths(node.Children, expandedPaths);
        }
    }

    private static void AddAncestorPaths(string path, ISet<string> expandedPaths) {
        int slash = path.LastIndexOf('/');
        while (slash > 0) {
            string ancestor = path.Substring(0, slash);
            expandedPaths.Add(ancestor);
            slash = ancestor.LastIndexOf('/');
        }
    }

    private void OnActiveJobChanged() {
        if (this._observedJob != null) {
            this._observedJob.PropertyChanged -= this.ActiveJobPropertyChanged;
        }
        this._observedJob = this._jobs.ActiveJob;
        if (this._observedJob != null) {
            this._observedJob.PropertyChanged += this.ActiveJobPropertyChanged;
        }
        this.SyncActiveJob();
    }

    private void ActiveJobPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) {
        this.SyncActiveJob();
    }

    private void SyncActiveJob() {
        JobItem? job = this._jobs.ActiveJob;
        this.IsBusy = job != null;
        this.CanCancel = job != null && job.State is JobState.Running or JobState.Paused;
        this.OnPropertyChanged(nameof(this.CanPauseQueue));
        if (job != null) {
            this.ProgressText = job.ProgressText;
            this.IsProgressIndeterminate = job.IsProgressIndeterminate;
            this.ProgressMaximum = job.ProgressMaximum;
            this.ProgressValue = job.ProgressValue;
        } else {
            this.ProgressText = "";
            this.IsProgressIndeterminate = true;
            this.ProgressMaximum = 1;
            this.ProgressValue = 0;
        }
    }

    private void OnQueueStateChanged() {
        this.IsQueuePaused = this._jobs.IsQueuePaused;
        this.QueuePauseLabel = this.IsQueuePaused ? Loc.T("Jobs.ResumeAll") : Loc.T("Jobs.PauseAll");
        if (this.SelectedJob == null && this.Jobs.Count != 0) {
            this.SelectedJob = this.Jobs[^1];
        }
        this.OnPropertyChanged(nameof(this.HasJobs));
        this.OnPropertyChanged(nameof(this.IsJobsEmpty));
        this.OnPropertyChanged(nameof(this.CanRetryFailed));
        this.OnPropertyChanged(nameof(this.CanPauseQueue));
        this.NotifySelectedJobState();
    }

    private void OnJournalLogged(JobLogEntry entry) {
        this.AppendJournalEntry(entry);
    }

    private void AppendJournal(string? message, string level) {
        if (string.IsNullOrWhiteSpace(message) || string.Equals(message, this._lastJournalMessage, StringComparison.Ordinal)) {
            return;
        }
        this._lastJournalMessage = message;
        this.AppendJournalEntry(new JobLogEntry(DateTimeOffset.Now, message!, level));
    }

    private void AppendJournalEntry(JobLogEntry entry) {
        this.Journal.Insert(0, entry);
        while (this.Journal.Count > 500) {
            this.Journal.RemoveAt(this.Journal.Count - 1);
        }
        this.OnPropertyChanged(nameof(this.HasJournal));
        this.OnPropertyChanged(nameof(this.IsJournalEmpty));
    }

    private void NotifySelectedJobState() {
        this.OnPropertyChanged(nameof(this.CanToggleSelectedJob));
        this.OnPropertyChanged(nameof(this.CanCancelSelectedJob));
        this.OnPropertyChanged(nameof(this.CanRetrySelectedJob));
        this.OnPropertyChanged(nameof(this.SelectedJobHasOutput));
    }

    private Task<bool> RunAsync(
        string message,
        string kind,
        Func<CancellationToken, IProgress<ArchiveProgress>, Task> operation,
        CancellationToken cancellationToken = default,
        bool bindToCurrentDocument = true) {

        return this.RunAsyncCoreAsync(message, kind, async context => {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                context.CancellationToken,
                cancellationToken);
            IProgress<ArchiveProgress> progress = context.CreateProgress(message);
            linked.Token.ThrowIfCancellationRequested();
            await operation(linked.Token, progress).ConfigureAwait(true);
        }, cancellationToken, bindToCurrentDocument);
    }

    private async Task<bool> RunAsyncCoreAsync(
        string message,
        string kind,
        Func<JobContext, Task> operation,
        CancellationToken cancellationToken = default,
        bool bindToCurrentDocument = true) {

        if (cancellationToken.IsCancellationRequested) {
            this.Status = Loc.T("Status.Canceled");
            return false;
        }
        string? boundArchivePath = bindToCurrentDocument ? this._session.ArchivePath : null;
        int boundDocumentVersion = this._documentVersion;
        JobItem job = this._jobs.Enqueue(message, kind, async context => {
            if (boundArchivePath != null
                && (!this.IsSamePath(this._session.ArchivePath, boundArchivePath)
                    || this._documentVersion != boundDocumentVersion)) {
                this.Status = Loc.T("Status.DocumentChanged");
                throw new InvalidOperationException(Loc.T("Status.DocumentChanged"));
            }
            this.HasDependencyError = false;
            this.Status = message;
            this._pendingJobOutput = null;
            try {
                await operation(context).ConfigureAwait(true);
                return new JobResult(this.Status, this._pendingJobOutput);
            } catch (OperationCanceledException) {
                this.Status = Loc.T("Status.Canceled");
                throw;
            } catch (Exception exception) {
                this.HasDependencyError = IsDependencyError(exception);
                this.Status = Loc.F("Status.Error", exception.Message);
                throw;
            }
        });
        Task<JobResult?> completion = job.Completion;
        await completion.ConfigureAwait(true);
        if (job.State == JobState.Completed && !string.IsNullOrWhiteSpace(this.Status)) {
            this.AppendJournal(this.Status, "Info");
        }
        return job.State == JobState.Completed;
    }

    private static PdfExportOptions? WithoutNodeSelection(PdfExportOptions? options) {
        if (options == null) {
            return null;
        }
        PdfExportOptions copy = options.Clone();
        copy.NodePath = null;
        copy.NodePaths = null;
        copy.PageIndices = null;
        return copy;
    }

    private bool IsSamePath(string? left, string right) {
        return string.Equals(
            left,
            right,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    private static bool IsDependencyError(Exception? exception) {
        for (; exception != null; exception = exception.InnerException) {
            if (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                || exception is System.ComponentModel.Win32Exception { NativeErrorCode: 2 }
                || (exception is DirectoryNotFoundException && exception.Message.Contains("tessdata", StringComparison.OrdinalIgnoreCase))
                || (exception is FileNotFoundException && exception.Message.Contains(".traineddata", StringComparison.OrdinalIgnoreCase))) {
                return true;
            }
        }
        return false;
    }
}
