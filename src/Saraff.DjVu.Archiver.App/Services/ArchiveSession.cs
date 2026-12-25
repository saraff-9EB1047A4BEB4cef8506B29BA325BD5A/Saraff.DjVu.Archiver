using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.App.Services;

internal sealed class ArchiveSession {

    private readonly IArchiveInspector _inspector;
    private readonly IArchiveCreator _creator;
    private readonly IArchiveEditSessionFactory _editSessionFactory;
    private readonly IArchiveExtractor _extractor;
    private readonly IArchiveTextService _textService;
    private readonly IArchiveOcrService _ocrService;
    private readonly IPdfArchiveService _pdfService;
    private readonly IPdfExporter _pdfExporter;
    private readonly IMultiPageTiffExporter _tiffExporter;
    private readonly CompressionProfileStore _profileStore;
    private ArchiveEditSession? editSession;

    public ArchiveSession(
        IArchiveInspector inspector,
        IArchiveCreator creator,
        IArchiveEditSessionFactory editSessionFactory,
        IArchiveExtractor extractor,
        IArchiveTextService textService,
        IArchiveOcrService ocrService,
        IPdfArchiveService pdfService,
        IPdfExporter pdfExporter,
        IMultiPageTiffExporter tiffExporter,
        CompressionProfileStore profileStore) {

        this._inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        this._creator = creator ?? throw new ArgumentNullException(nameof(creator));
        this._editSessionFactory = editSessionFactory ?? throw new ArgumentNullException(nameof(editSessionFactory));
        this._extractor = extractor ?? throw new ArgumentNullException(nameof(extractor));
        this._textService = textService ?? throw new ArgumentNullException(nameof(textService));
        this._ocrService = ocrService ?? throw new ArgumentNullException(nameof(ocrService));
        this._pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
        this._pdfExporter = pdfExporter ?? throw new ArgumentNullException(nameof(pdfExporter));
        this._tiffExporter = tiffExporter ?? throw new ArgumentNullException(nameof(tiffExporter));
        this._profileStore = profileStore ?? throw new ArgumentNullException(nameof(profileStore));
    }

    public ArchiveInfo? Info { get; private set; }

    public ArchiveCreationSettings CreationSettings { get; set; } = ArchiveCreationSettings.Default;

    public string? ArchivePath => this.Info?.Path;

    public bool HasArchive => this.Info != null;

    public bool HasUnsavedChanges => this.editSession?.HasUnsavedChanges == true;

    public bool CanUndo => this.editSession?.CanUndo == true;

    public bool CanRedo => this.editSession?.CanRedo == true;

    public void Load(string path) {
        ArchiveInfo info = this._inspector.Read(path);
        this.editSession = null;
        this.Info = info;
    }

    public void DiscardChanges() {
        if (this.editSession != null) {
            this.editSession.DiscardChanges();
            this.Info = this.editSession.Info;
            this.editSession = null;
            return;
        }
        if (this.Info != null) {
            this.Info = this._inspector.Read(this.Info.Path);
        }
    }

    private ArchiveEditSession GetEditSession(CancellationToken cancellationToken) {
        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException(Loc.T("Status.OpenFirst"));
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (this.editSession == null
            || !string.Equals(this.editSession.ArchivePath, info.Path, comparison)) {
            this.editSession = this._editSessionFactory.Open(
                info.Path,
                CreateOptions(this.CreationSettings, cancellationToken),
                cancellationToken);
        }
        return this.editSession;
    }

    private async Task<ArchiveEditResult> RunEditAsync(
        Func<ArchiveEditSession, ArchiveCreationOptions, CancellationToken, ArchiveEditResult> operation,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException(Loc.T("Status.OpenFirst"));
        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveEditSession session = this.GetEditSession(cancellationToken);
            ArchiveCreationOptions options = CreateOptions(this.CreationSettings, cancellationToken);
            ArchiveEditResult result = operation(session, options, cancellationToken);
            this.Info = session.Info;
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<ArchiveEditResult> SaveAsync(
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("The archive is not open.");
        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveEditSession session = this.GetEditSession(cancellationToken);
            ArchiveEditResult result = session.Save(
                CreateOptions(this.CreationSettings, cancellationToken),
                cancellationToken,
                progress);
            this.Info = session.Info;
            return result;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task SaveIfDirtyAsync(
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (this.HasUnsavedChanges) {
            await this.SaveAsync(cancellationToken, progress).ConfigureAwait(false);
        }
    }

    public bool Undo() {
        if (this.editSession == null || !this.editSession.Undo()) {
            return false;
        }
        this.Info = this.editSession.Info;
        return true;
    }

    public bool Redo() {
        if (this.editSession == null || !this.editSession.Redo()) {
            return false;
        }
        this.Info = this.editSession.Info;
        return true;
    }

    public async Task SaveAsAsync(
        string targetPath,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("The archive is not open.");
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        string fullTarget = Path.GetFullPath(targetPath);
        if (string.Equals(info.Path, fullTarget, comparison)) {
            await this.SaveAsync(cancellationToken, progress).ConfigureAwait(false);
            return;
        }
        await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveEditSession session = this.GetEditSession(cancellationToken);
            session.SaveCopyTo(
                fullTarget,
                CreateOptions(this.CreationSettings, cancellationToken, allowOverwrite: true),
                cancellationToken,
                progress);
        }, cancellationToken).ConfigureAwait(false);
        this.Load(fullTarget);
    }

    public Task CreateAsync(
        IReadOnlyList<string> sources,
        string outputPath,
        bool includeRootFolder,
        CancellationToken cancellationToken = default) {

        return this.CreateAsync(
            sources,
            outputPath,
            ArchiveCreationSettings.Default with {
                IncludeRootFolder = includeRootFolder,
            },
            cancellationToken);
    }

    public async Task<ArchiveCreationResult> CreateAsync(
        IReadOnlyList<string> sources,
        string outputPath,
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        Func<string, CancellationToken, bool>? confirmSkipImage = null,
        IReadOnlyList<ImportSource>? logicalSources = null,
        bool allowOverwrite = false) {

        ArchiveCreationResult result = await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            if (settings.Mode != ImportMode.OneDocument) {
                throw new InvalidOperationException(
                    Loc.T("Status.UseBatch"));
            }
            ImportRequest request = CreateImportRequest(sources, settings, logicalSources);
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationOptions options = CreateOptions(settings, cancellationToken, allowOverwrite);
            options.ConfirmSkipImage = confirmSkipImage;
            return this._creator.Create(
                plan,
                outputPath,
                options,
                cancellationToken,
                progress);
        }, cancellationToken).ConfigureAwait(false);
        this.CreationSettings = settings;
        this.Load(outputPath);
        return result;
    }

    public async Task<ArchiveBatchCreationResult> CreateBatchAsync(
        IReadOnlyList<string> sources,
        string outputDirectory,
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        Func<string, CancellationToken, bool>? confirmSkipImage = null,
        IReadOnlyList<ImportSource>? logicalSources = null,
        bool allowOverwrite = false,
        IReadOnlyCollection<string>? approvedOverwritePaths = null) {

        ArchiveBatchCreationResult result = await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            ImportRequest request = CreateImportRequest(sources, settings, logicalSources);
            ImportBatchPlan batch = ImportPlanner.CreateBatch(request);
            ArchiveCreationOptions options = CreateOptions(settings, cancellationToken, allowOverwrite);
            options.ConfirmSkipImage = confirmSkipImage;
            return this._creator.CreateBatch(
                batch,
                outputDirectory,
                options,
                cancellationToken,
                progress,
                approvedOverwritePaths);
        }, cancellationToken).ConfigureAwait(false);
        this.CreationSettings = settings;
        if (result.Documents.Count != 0) {
            this.Load(result.Documents[0].Result.OutputPath);
        }
        return result;
    }

    private static ImportRequest CreateImportRequest(
        IReadOnlyList<string> sources,
        ArchiveCreationSettings settings,
        IReadOnlyList<ImportSource>? logicalSources) {

        var request = new ImportRequest {
            Mode = settings.Mode,
            IncludeRootFolder = settings.IncludeRootFolder,
            Recursive = settings.Recursive,
            PreserveHierarchy = settings.PreserveHierarchy,
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }
        if (logicalSources != null) {
            foreach (ImportSource source in logicalSources) {
                request.LogicalSources.Add(source);
            }
        }
        return request;
    }

    public async Task CreateFromPdfAsync(
        string pdfPath,
        string outputPath,
        PdfRenderOptions renderOptions,
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        bool allowOverwrite = false) {

        await Task.Run(() => {
            this._pdfService.CreateArchive(
                pdfPath,
                outputPath,
                renderOptions,
                CreateOptions(settings, cancellationToken, allowOverwrite),
                cancellationToken,
                progress);
        }, cancellationToken).ConfigureAwait(false);
        this.CreationSettings = settings;
        this.Load(outputPath);
    }

    public async Task AddPdfAsync(
        string archivePath,
        string pdfPath,
        string? folderPath,
        PdfRenderOptions renderOptions,
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        await Task.Run(() => {
            this._pdfService.AddToArchive(
                archivePath,
                pdfPath,
                folderPath,
                renderOptions,
                CreateOptions(settings, cancellationToken),
                cancellationToken,
                progress);
        }, cancellationToken).ConfigureAwait(false);
        this.Load(archivePath);
    }

    public async Task<int> OcrAsync(
        string archivePath,
        OcrOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        int count = await Task.Run(
            () => this._ocrService.Recognize(archivePath, options, cancellationToken, progress),
            cancellationToken).ConfigureAwait(false);
        this.Load(archivePath);
        return count;
    }

    public async Task<IReadOnlyList<TextSearchMatch>> SearchTextAsync(
        string archivePath,
        string query,
        TextSearchOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        return await Task.Run(
            () => this._textService.Search(archivePath, query, options, cancellationToken, progress),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TextExportResult> ExportTextAsync(
        string archivePath,
        string outputPath,
        TextExportOptions options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            string fullOutput = Path.GetFullPath(outputPath);
            if (DocumentAccess.GetProtectedPaths(archivePath)
                .Any(path => ArchivePathSanitizer.AreSamePath(fullOutput, path))) {
                throw new InvalidOperationException(
                    "The text export path matches the source archive or one of its components: " + fullOutput);
            }
            string? directory = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
            string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                TextExportResult result;
                using (var writer = new StreamWriter(
                    temporary,
                    append: false,
                    new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true))) {
                    result = this._textService.Export(
                        archivePath,
                        writer,
                        options,
                        cancellationToken,
                        progress);
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(fullOutput)) {
                    File.Replace(temporary, fullOutput, null);
                } else {
                    File.Move(temporary, fullOutput);
                }
                return result;
            } catch {
                try {
                    File.Delete(temporary);
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ExportPdfAsync(
        string archivePath,
        string outputPath,
        string? nodePath,
        IReadOnlyList<int>? pageIndices,
        bool includeTextLayer,
        bool includeOutline = true,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        PdfExportOptions? exportOptions = null,
        IReadOnlyList<string>? nodePaths = null) {

        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            string fullOutput = Path.GetFullPath(outputPath);
            string? directory = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
            string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                int count;
                using (FileStream stream = File.Create(temporary)) {
                    if (exportOptions == null && nodePaths == null) {
                        count = this._pdfExporter.Export(
                            archivePath,
                            stream,
                            nodePath,
                            pageIndices,
                            includeTextLayer,
                            cancellationToken,
                            progress,
                            includeOutline);
                    } else {
                        PdfExportOptions options = exportOptions?.Clone() ?? new PdfExportOptions {
                            IncludeTextLayer = includeTextLayer,
                            IncludeOutline = includeOutline,
                        };
                        options.NodePath ??= nodePath;
                        if (options.NodePaths is not { Count: > 0 }) {
                            options.NodePaths = nodePaths is { Count: > 0 } ? nodePaths : null;
                        }
                        options.PageIndices ??= pageIndices;
                        count = this._pdfExporter.Export(
                            archivePath,
                            stream,
                            options,
                            cancellationToken,
                            progress);
                    }
                }
                cancellationToken.ThrowIfCancellationRequested();
                if (File.Exists(fullOutput)) {
                    File.Replace(temporary, fullOutput, null);
                } else {
                    File.Move(temporary, fullOutput);
                }
                return count;
            } catch {
                try {
                    File.Delete(temporary);
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ExportTiffAsync(
        string archivePath,
        string outputPath,
        string? nodePath,
        IReadOnlyList<int>? pageIndices,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyList<string>? nodePaths = null) {

        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            string fullOutput = Path.GetFullPath(outputPath);
            string? directory = Path.GetDirectoryName(fullOutput);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
            string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                int count;
                using (FileStream stream = File.Create(temporary)) {
                    count = this._tiffExporter.Export(
                        archivePath,
                        stream,
                        nodePath,
                        pageIndices,
                        cancellationToken: cancellationToken,
                        progress: progress,
                        nodePaths: nodePaths);
                }
                if (File.Exists(fullOutput)) {
                    File.Replace(temporary, fullOutput, null);
                } else {
                    File.Move(temporary, fullOutput);
                }
                return count;
            } catch {
                try {
                    File.Delete(temporary);
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task AddAsync(
        IReadOnlyList<string> sources,
        string? folderPath,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        await this.RunEditAsync((session, options, token) => {
            session.AddPages(
                sources,
                folderPath,
                options: options,
                cancellationToken: token,
                progress: progress);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken, progress).ConfigureAwait(false);
    }

    public async Task CreateFolderAsync(string folderPath, CancellationToken cancellationToken = default) {
        await this.RunEditAsync((session, options, token) => {
            session.CreateFolder(folderPath);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default) {
        await this.RunEditAsync((session, options, token) => {
            session.Rename(path, newName);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task MoveAsync(
        string path,
        string destinationFolder,
        string? beforePath,
        string? afterPath,
        CancellationToken cancellationToken = default) {

        await this.MoveManyAsync(
            new[] { path },
            destinationFolder,
            beforePath,
            afterPath,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task MoveManyAsync(
        IReadOnlyList<string> paths,
        string destinationFolder,
        string? beforePath,
        string? afterPath,
        CancellationToken cancellationToken = default) {

        await this.RunEditAsync((session, options, token) => {
            session.MoveMany(paths, destinationFolder, beforePath, afterPath);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(
        string path,
        bool keepPages,
        CancellationToken cancellationToken = default) {

        await this.RunEditAsync((session, options, token) => {
            session.Remove(path, keepPages);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveManyAsync(
        IReadOnlyList<string> paths,
        bool keepPages,
        CancellationToken cancellationToken = default) {

        await this.RunEditAsync((session, options, token) => {
            session.RemoveMany(paths, keepPages);
            return new ArchiveEditResult(session.ArchivePath, session.Info.PageCount, Array.Empty<string>());
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> ExtractAsync(
        string destinationRoot,
        string? nodePath,
        ArchiveExtractionFormat format,
        bool restoreOriginalPaths,
        bool stripRoot,
        bool flat,
        bool overwrite,
        Func<ExtractionConflict, CancellationToken, ExtractionConflictResolution>? resolveConflict = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyList<string>? nodePaths = null) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException(Loc.T("Status.OpenFirst"));
        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            bool skipAll = false;
            bool overwriteAll = false;
            Func<ExtractionConflict, ExtractionConflictResolution>? resolver = null;
            if (resolveConflict != null) {
                resolver = conflict => {
                    if (skipAll) {
                        return new ExtractionConflictResolution(ExtractionConflictAction.Skip);
                    }
                    if (overwriteAll && !conflict.IsSourceArchive) {
                        return new ExtractionConflictResolution(ExtractionConflictAction.Overwrite);
                    }
                    ExtractionConflictResolution resolution =
                        resolveConflict(conflict, cancellationToken);
                    if (resolution.Action == ExtractionConflictAction.SkipAll) {
                        skipAll = true;
                    } else if (resolution.Action == ExtractionConflictAction.OverwriteAll) {
                        overwriteAll = true;
                    }
                    return resolution;
                };
            }
            var request = new ExtractionRequest {
                Tree = info.Tree,
                DestinationRoot = destinationRoot,
                SourceArchivePath = info.Path,
                NodePath = nodePath,
                NodePaths = nodePaths,
                RestoreOriginalPaths = restoreOriginalPaths,
                StripRoot = stripRoot,
                Flat = flat,
                OutputExtension = format switch {
                    ArchiveExtractionFormat.DjVuPage => ".djvu",
                    ArchiveExtractionFormat.TiffImage => ".tif",
                    ArchiveExtractionFormat.PngImage => ".png",
                    ArchiveExtractionFormat.JpegImage => ".jpg",
                    ArchiveExtractionFormat.BmpImage => ".bmp",
                    ArchiveExtractionFormat.WebPImage => ".webp",
                    _ => ".tif",
                },
                ResolveConflict = resolver,
            };
            ExtractionPlan plan = ExtractionPlanner.Create(request);
            IReadOnlyList<string> protectedPaths = DocumentAccess.GetProtectedPaths(info.Path);
            foreach (ExtractionItem item in plan.Items) {
                if (protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(item.FullOutputPath, path))) {
                    throw new InvalidOperationException(
                        "The extraction output path matches the source archive or one of its components: "
                        + item.FullOutputPath);
                }
            }
            plan = ExtractionConflictResolver.ResolveExistingFiles(
                plan,
                overwrite,
                request.ResolveConflict,
                cancellationToken);
            StringComparer pathComparer = OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal;
            string[] preexisting = plan.Items
                .Select(item => item.FullOutputPath)
                .Where(File.Exists)
                .ToArray();
            try {
                ArchiveExtractionResult result = this._extractor.Extract(
                    info,
                    plan,
                    format,
                    DjVuEnvironment.CreateEncoderOptions(),
                    cancellationToken: cancellationToken,
                    progress: progress);
                return result.FileCount;
            } catch {
                foreach (ExtractionItem item in plan.Items) {
                    if (!protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(item.FullOutputPath, path))
                        && !preexisting.Contains(item.FullOutputPath, pathComparer)
                        && File.Exists(item.FullOutputPath)) {
                        try {
                            File.Delete(item.FullOutputPath);
                        } catch (IOException) {
                        } catch (UnauthorizedAccessException) {
                        }
                    }
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    public Task<ArchiveInfo> TestAsync(CancellationToken cancellationToken = default) {
        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException(Loc.T("Status.OpenFirst"));
        return Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            return this._inspector.Read(info.Path);
        }, cancellationToken);
    }

    public Task<Bitmap> RenderPageAsync(
        int pageIndex,
        CancellationToken cancellationToken = default) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("The archive is not open.");
        ArchiveEditSession? pending = this.GetPendingSession(info);
        return Task.Run<Bitmap>(() => {
            cancellationToken.ThrowIfCancellationRequested();
            var options = new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                Timeout = TimeSpan.FromSeconds(30),
                CancellationToken = cancellationToken,
            };
            DjVuBitmap bitmap = pending != null
                ? pending.RenderPage(pageIndex, options)
                : RenderFromDisk(info.Path, pageIndex, options);
            cancellationToken.ThrowIfCancellationRequested();
            return BitmapAdapter.ToBitmap(bitmap);
        }, cancellationToken);
    }

    public Task<Bitmap?> RenderThumbnailAsync(
        int pageIndex,
        int maxSize,
        CancellationToken cancellationToken = default) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("The archive is not open.");
        ArchiveEditSession? pending = this.GetPendingSession(info);
        return Task.Run<Bitmap?>(() => {
            cancellationToken.ThrowIfCancellationRequested();
            var options = new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                ThumbnailSize = maxSize,
                Timeout = TimeSpan.FromSeconds(30),
                CancellationToken = cancellationToken,
            };
            DjVuBitmap? bitmap = pending != null
                ? pending.RenderThumbnail(pageIndex, options)
                : RenderThumbnailFromDisk(info.Path, pageIndex, options);
            return bitmap == null ? null : BitmapAdapter.ToBitmap(bitmap);
        }, cancellationToken);
    }

    private ArchiveEditSession? GetPendingSession(ArchiveInfo info) {
        ArchiveEditSession? session = this.editSession;
        if (session == null || !session.HasUnsavedChanges) {
            return null;
        }
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(session.ArchivePath, info.Path, comparison) ? session : null;
    }

    private static DjVuBitmap RenderFromDisk(
        string path,
        int pageIndex,
        DjVuRenderOptions options) {

        using DjVuDocument document = DocumentAccess.Open(path);
        return document.RenderPage(pageIndex, options);
    }

    private static DjVuBitmap? RenderThumbnailFromDisk(
        string path,
        int pageIndex,
        DjVuRenderOptions options) {

        using DjVuDocument document = DocumentAccess.Open(path);
        return document.RenderThumbnail(pageIndex, options);
    }

    private ArchiveCreationOptions CreateOptions() {
        return CreateOptions(ArchiveCreationSettings.Default, CancellationToken.None);
    }

    private ArchiveCreationOptions CreateOptions(
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken,
        bool allowOverwrite = false) {

        CompressionProfile profile = this._profileStore.Get(settings.ProfileName);
        return new ArchiveCreationOptions {
            AllowOverwrite = allowOverwrite,
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions {
                Dpi = settings.Dpi,
                Lossless = profile.Lossless,
                Quality = profile.Quality,
                LossLevel = profile.LossLevel,
                Clean = profile.Clean,
                PaletteColors = profile.PaletteColors,
                CancellationToken = cancellationToken,
            },
            RequireOutline = true,
        };
    }
}
