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

    private ArchiveEditSession? editSession;

    public ArchiveInfo? Info { get; private set; }

    public ArchiveCreationSettings CreationSettings { get; set; } = ArchiveCreationSettings.Default;

    public string? ArchivePath => this.Info?.Path;

    public bool HasArchive => this.Info != null;

    public void Load(string path) {
        this.editSession = null;
        this.Info = ArchiveInspector.Read(path);
    }

    private ArchiveEditSession GetEditSession(CancellationToken cancellationToken) {
        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (this.editSession == null
            || !string.Equals(this.editSession.ArchivePath, info.Path, comparison)) {
            this.editSession = ArchiveEditSession.Open(
                info.Path,
                CreateOptions(this.CreationSettings, cancellationToken),
                cancellationToken);
        }
        return this.editSession;
    }

    private async Task<ArchiveEditResult> RunEditAsync(
        Func<ArchiveEditSession, ArchiveCreationOptions, CancellationToken, ArchiveEditResult> operation,
        CancellationToken cancellationToken) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
        return await Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            ArchiveEditSession session = this.GetEditSession(cancellationToken);
            try {
                ArchiveCreationOptions options = CreateOptions(this.CreationSettings, cancellationToken);
                ArchiveEditResult result = operation(session, options, cancellationToken);
                this.Info = session.Info;
                return result;
            } catch {
                this.editSession = null;
                try {
                    this.Info = ArchiveInspector.Read(info.Path);
                } catch (Exception exception) when (exception is not OutOfMemoryException) {
                }
                throw;
            }
        }, cancellationToken).ConfigureAwait(false);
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
                    "Для многодокументного режима используйте CreateBatchAsync.");
            }
            ImportRequest request = CreateImportRequest(sources, settings, logicalSources);
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationOptions options = CreateOptions(settings, cancellationToken, allowOverwrite);
            options.ConfirmSkipImage = confirmSkipImage;
            return ArchiveCreator.Create(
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
            return ArchiveCreator.CreateBatch(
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
            PdfArchiveService.CreateArchive(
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
            PdfArchiveService.AddToArchive(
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
            () => ArchiveOcrService.Recognize(archivePath, options, cancellationToken, progress),
            cancellationToken).ConfigureAwait(false);
        this.Load(archivePath);
        return count;
    }

    public async Task<int> ExportPdfAsync(
        string archivePath,
        string outputPath,
        string? nodePath,
        IReadOnlyList<int>? pageIndices,
        bool includeTextLayer,
        bool includeOutline = true,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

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
                    count = SkiaPdfExporter.Export(
                        archivePath,
                        stream,
                        nodePath,
                        pageIndices,
                        includeTextLayer,
                        cancellationToken,
                        progress,
                        includeOutline);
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
        IProgress<ArchiveProgress>? progress = null) {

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
                    count = MultiPageTiffExporter.Export(
                        archivePath,
                        stream,
                        nodePath,
                        pageIndices,
                        cancellationToken: cancellationToken,
                        progress: progress);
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
                cancellationToken: token);
            return session.Save(options, token, progress);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateFolderAsync(string folderPath, CancellationToken cancellationToken = default) {
        await this.RunEditAsync((session, options, token) => {
            session.CreateFolder(folderPath);
            return session.Save(options, token);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameAsync(string path, string newName, CancellationToken cancellationToken = default) {
        await this.RunEditAsync((session, options, token) => {
            session.Rename(path, newName);
            return session.Save(options, token);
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
            return session.Save(options, token);
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveAsync(
        string path,
        bool keepPages,
        CancellationToken cancellationToken = default) {

        await this.RunEditAsync((session, options, token) => {
            session.Remove(path, keepPages);
            return session.Save(options, token);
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
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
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
            plan = ExtractionConflictResolver.ResolveExistingFiles(
                plan,
                overwrite,
                request.ResolveConflict,
                cancellationToken);
            string[] preexisting = plan.Items
                .Select(item => item.FullOutputPath)
                .Where(File.Exists)
                .ToArray();
            try {
                ArchiveExtractionResult result = ArchiveExtractor.Extract(
                    info,
                    plan,
                    format,
                    DjVuEnvironment.CreateEncoderOptions(),
                    cancellationToken: cancellationToken,
                    progress: progress);
                return result.FileCount;
            } catch {
                foreach (ExtractionItem item in plan.Items) {
                    if (!ArchivePathSanitizer.AreSamePath(item.FullOutputPath, info.Path)
                        && !preexisting.Contains(item.FullOutputPath, StringComparer.OrdinalIgnoreCase)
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
            ?? throw new InvalidOperationException("Архив не открыт.");
        return Task.Run(() => {
            cancellationToken.ThrowIfCancellationRequested();
            return ArchiveInspector.Read(info.Path);
        }, cancellationToken);
    }

    public Task<Bitmap> RenderPageAsync(
        int pageIndex,
        CancellationToken cancellationToken = default) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
        return Task.Run<Bitmap>(() => {
            cancellationToken.ThrowIfCancellationRequested();
            using DjVuDocument document = DocumentAccess.Open(info.Path);
            DjVuBitmap bitmap = document.RenderPage(pageIndex, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                Timeout = TimeSpan.FromSeconds(30),
                CancellationToken = cancellationToken,
            });
            cancellationToken.ThrowIfCancellationRequested();
            return BitmapAdapter.ToBitmap(bitmap);
        }, cancellationToken);
    }

    public Task<Bitmap?> RenderThumbnailAsync(
        int pageIndex,
        int maxSize,
        CancellationToken cancellationToken = default) {

        ArchiveInfo info = this.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
        return Task.Run<Bitmap?>(() => {
            cancellationToken.ThrowIfCancellationRequested();
            using DjVuDocument document = DocumentAccess.Open(info.Path);
            var options = new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                ThumbnailSize = maxSize,
                Timeout = TimeSpan.FromSeconds(30),
                CancellationToken = cancellationToken,
            };
            DjVuBitmap? bitmap = document.RenderThumbnail(pageIndex, options);
            return bitmap == null ? null : BitmapAdapter.ToBitmap(bitmap);
        }, cancellationToken);
    }

    private static ArchiveCreationOptions CreateOptions() {
        return CreateOptions(ArchiveCreationSettings.Default, CancellationToken.None);
    }

    private static ArchiveCreationOptions CreateOptions(
        ArchiveCreationSettings settings,
        CancellationToken cancellationToken,
        bool allowOverwrite = false) {

        CompressionProfile profile = CompressionProfileStore.Shared.Get(settings.ProfileName);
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
