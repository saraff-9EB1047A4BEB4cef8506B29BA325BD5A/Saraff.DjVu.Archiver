using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
using Saraff.DjVu.Archiver.Pdf;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable {

    private readonly ArchiveSession _session = new();
    private CancellationTokenSource? _previewCancellation;
    private CancellationTokenSource? _thumbnailCancellation;
    private CancellationTokenSource? _operationCancellation;
    private int _generation;
    private int _operationGeneration;
    private bool _syncingSelection;

    public MainWindowViewModel() {
        this.Status = "Откройте архив или создайте новый.";
    }

    public ObservableCollection<ArchiveNodeViewModel> Nodes { get; } = new();

    public ObservableCollection<PageItemViewModel> Pages { get; } = new();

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

    public bool HasArchive => this._session.HasArchive;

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
        return await this.RunAsync("Открытие архива...", async (cancellationToken, _) => {
            await Task.Run(() => this._session.Load(path), cancellationToken);
            this.Rebuild();
            this.Status = "Открыт: " + path;
        });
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
            "Создание архива...",
            async (operationToken, progress) => {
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
                    this.Rebuild();
                    this.Status = result.SkippedSourceCount == 0
                        ? "Создан: " + outputPath
                        : $"Создан: {outputPath}. Пропущено файлов: {result.SkippedSourceCount}.";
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
                this.Rebuild();
                this.Status = batch.SkippedSourceCount == 0
                    ? $"Создано документов: {batch.Documents.Count}; страниц: {batch.PageCount}: {outputPath}"
                    : $"Создано документов: {batch.Documents.Count}; страниц: {batch.PageCount}: {outputPath}. "
                        + $"Пропущено файлов: {batch.SkippedSourceCount}.";
            },
            cancellationToken);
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
        bool allowOverwrite = false) {

        return await this.RunAsync("Импорт PDF...", async (cancellationToken, progress) => {
            var render = new PdfRenderOptions {
                Dpi = settings.Dpi > 0 ? settings.Dpi : 300,
            };
            await this._session.CreateFromPdfAsync(
                pdfPath,
                outputPath,
                render,
                settings,
                cancellationToken,
                progress,
                allowOverwrite);
            this.Rebuild();
            this.Status = "Создан из PDF: " + outputPath;
        });
    }

    public async Task<bool> AddPdfAsync(string pdfPath, string? folderPath) {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        ArchiveCreationSettings settings = this._session.CreationSettings;
        return await this.RunAsync("Добавление PDF...", async (cancellationToken, progress) => {
            string archive = this._session.ArchivePath!;
            await this._session.AddPdfAsync(
                archive,
                pdfPath,
                folderPath,
                new PdfRenderOptions { Dpi = settings.Dpi > 0 ? settings.Dpi : 300 },
                settings,
                cancellationToken,
                progress);
            this.Rebuild(folderPath ?? "");
            this.Status = "PDF добавлен. Страниц: "
                + this.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> OcrAsync(OcrOptions options, string? nodePath = null) {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        options.NodePath ??= nodePath;
        string archive = this._session.ArchivePath!;
        return await this.RunAsync("OCR...", async (cancellationToken, progress) => {
            int count = await this._session.OcrAsync(
                archive,
                options,
                cancellationToken,
                progress);
            this.Status = "Распознано страниц: "
                + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> ExportPdfAsync(
        string outputPath,
        string? nodePath,
        bool allPages,
        bool includeTextLayer,
        bool includeOutline = true) {

        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        string archive = this._session.ArchivePath!;
        return await this.RunAsync("Экспорт в PDF...", async (cancellationToken, progress) => {
            int count = await this._session.ExportPdfAsync(
                archive,
                outputPath,
                allPages ? null : nodePath,
                null,
                includeTextLayer,
                includeOutline,
                cancellationToken,
                progress);
            this.Status = "Экспортировано в PDF страниц: "
                + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> ExportTiffAsync(
        string outputPath,
        string? nodePath,
        bool allPages) {

        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        string archive = this._session.ArchivePath!;
        return await this.RunAsync("Экспорт в TIFF...", async (cancellationToken, progress) => {
            int count = await this._session.ExportTiffAsync(
                archive,
                outputPath,
                allPages ? null : nodePath,
                null,
                cancellationToken,
                progress);
            this.Status = "Экспортировано в TIFF страниц: "
                + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> AddToFolderAsync(
        IReadOnlyList<string> sources,
        string? folderPath,
        CancellationToken cancellationToken = default) {

        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        return await this.RunAsync(
            "Добавление страниц...",
            async (operationToken, progress) => {
                await this._session.AddAsync(sources, folderPath, operationToken, progress);
                string select = folderPath ?? "";
                this.Rebuild(select);
                this.Status = "Добавлено страниц. Всего: "
                    + this.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            },
            cancellationToken);
    }

    public async Task<bool> CreateFolderAsync(string folderPath) {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        return await this.RunAsync("Создание папки...", async (cancellationToken, _) => {
            await this._session.CreateFolderAsync(folderPath, cancellationToken);
            this.Rebuild(folderPath);
            this.Status = "Создана папка: " + folderPath;
        });
    }

    public async Task<bool> RenameAsync(string path, string newName) {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        int slash = path.LastIndexOf('/');
        string newPath = slash < 0 ? newName : path.Substring(0, slash + 1) + newName;
        return await this.RunAsync("Переименование...", async (cancellationToken, _) => {
            await this._session.RenameAsync(path, newName, cancellationToken);
            this.Rebuild(newPath);
            this.Status = "Переименовано: " + newPath;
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
            this.Status = "Сначала откройте архив.";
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
        return await this.RunAsync("Перемещение...", async (cancellationToken, _) => {
            await this._session.MoveManyAsync(
                paths,
                destinationFolder,
                beforePath,
                afterPath,
                cancellationToken);
            this.Rebuild(newPath);
            this.Status = paths.Count == 1
                ? "Перемещено: " + newPath
                : "Перемещено узлов: " + paths.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> RemoveAsync(string path, bool keepPages) {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        int slash = path.LastIndexOf('/');
        string parentPath = slash < 0 ? "" : path.Substring(0, slash);
        return await this.RunAsync("Удаление...", async (cancellationToken, _) => {
            await this._session.RemoveAsync(path, keepPages, cancellationToken);
            this.Rebuild(parentPath);
            this.Status = "Удалено: " + path;
        });
    }

    public async Task<bool> ExtractAsync(
        string destinationRoot,
        ArchiveExtractionFormat format,
        ExtractionOptions options,
        string? nodePath = null,
        Func<ExtractionConflict, CancellationToken, ExtractionConflictResolution>? resolveConflict = null) {

        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        string? node = options.AllPages ? null : (nodePath ?? this.SelectedNode?.Path);
        return await this.RunAsync("Извлечение...", async (cancellationToken, progress) => {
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
                progress);
            this.Status = "Извлечено файлов: "
                + count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        });
    }

    public async Task<bool> TestAsync() {
        if (!this._session.HasArchive) {
            this.Status = "Сначала откройте архив.";
            return false;
        }
        return await this.RunAsync("Проверка архива...", async (cancellationToken, _) => {
            ArchiveInfo info = await this._session.TestAsync(cancellationToken);
            this.Status = "Архив корректен. Страниц: "
                + info.PageCount.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + "; манифест: " + (info.HasManifest ? "да" : "нет");
        });
    }

    public async Task<bool> RefreshAsync() {
        if (!this._session.HasArchive) {
            return false;
        }
        return await this.OpenAsync(this._session.ArchivePath!);
    }

    public void CancelOperation() {
        this._operationCancellation?.Cancel();
        if (this.IsBusy) {
            this.CanCancel = false;
            this.ProgressText = "Отмена операции…";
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
        this._operationCancellation?.Cancel();
        this._operationCancellation?.Dispose();
        this._operationCancellation = null;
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
        _ = this.UpdatePreviewAsync(value);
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
        this.PageInfo = "Загрузка страницы " + (page.PageIndex + 1) + "…";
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

    private void Rebuild(string? selectPath = null) {
        ArchiveInfo info = this._session.Info
            ?? throw new InvalidOperationException("Архив не открыт.");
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

        this.Nodes.Clear();
        foreach (ArchiveNode child in info.Tree.Root.Children) {
            this.Nodes.Add(new ArchiveNodeViewModel(child, expandedPaths));
        }
        this.Pages.Clear();
        foreach (ArchivePage page in info.Tree.EnumeratePages()) {
            this.Pages.Add(new PageItemViewModel(page));
        }
        this.ArchivePath = info.Path;
        this.PageCount = info.PageCount;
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

    private Task<bool> RunAsync(
        string message,
        Func<Task> operation,
        CancellationToken cancellationToken = default) {

        return this.RunAsync(message, (_, _) => operation(), cancellationToken);
    }

    private async Task<bool> RunAsync(
        string message,
        Func<CancellationToken, IProgress<ArchiveProgress>, Task> operation,
        CancellationToken cancellationToken = default) {

        if (this.IsBusy) {
            this.Status = "Дождитесь завершения текущей операции.";
            return false;
        }
        if (cancellationToken.IsCancellationRequested) {
            this.Status = "Отменено.";
            return false;
        }
        this.IsBusy = true;
        this.HasDependencyError = false;
        this.CanCancel = true;
        this.IsProgressIndeterminate = true;
        this.ProgressValue = 0;
        this.ProgressMaximum = 1;
        this.ProgressText = message;
        this.Status = message;

        var cancellation = cancellationToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)
            : new CancellationTokenSource();
        this._operationCancellation = cancellation;
        int generation = ++this._operationGeneration;
        var progress = new Progress<ArchiveProgress>(report => {
            if (generation != this._operationGeneration || !this.IsBusy || cancellation.IsCancellationRequested) {
                return;
            }
            string stage = report.Stage switch {
                "encode" => "Кодирование файлов",
                "pages" => "Подготовка страниц",
                "read" => "Чтение страниц",
                "write" => "Запись страниц",
                "text" => "Запись текстового слоя",
                "ocr" => "Распознавание",
                "extract" => "Извлечение файлов",
                _ => message.TrimEnd('.'),
            };
            this.ProgressText = report.Total > 0 ? $"{stage} · {report.Current} из {report.Total}" : stage;
            if (!string.IsNullOrWhiteSpace(report.Message)) {
                this.ProgressText += " · " + report.Message;
            }
            if (report.Total > 0) {
                this.IsProgressIndeterminate = false;
                this.ProgressMaximum = Math.Max(1, report.Total);
                this.ProgressValue = Math.Min(report.Current, report.Total);
            } else {
                this.IsProgressIndeterminate = true;
            }
        });

        try {
            await operation(cancellation.Token, progress);
            cancellation.Token.ThrowIfCancellationRequested();
            return true;
        } catch (OperationCanceledException) {
            this.Status = "Отменено.";
            return false;
        } catch (Exception exception) {
            this.HasDependencyError = IsDependencyError(exception);
            this.Status = "Ошибка: " + exception.Message;
            return false;
        } finally {
            if (generation == this._operationGeneration) {
                this.IsBusy = false;
                this.CanCancel = false;
                this.IsProgressIndeterminate = true;
                this.ProgressText = "";
                this._operationCancellation = null;
            }
            cancellation.Dispose();
        }
    }

    private static bool IsDependencyError(Exception? exception) {
        for (; exception != null; exception = exception.InnerException) {
            if (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException
                || exception is System.ComponentModel.Win32Exception { NativeErrorCode: 2 }
                || (exception is System.IO.DirectoryNotFoundException && exception.Message.Contains("tessdata", StringComparison.OrdinalIgnoreCase))
                || (exception is System.IO.FileNotFoundException && exception.Message.Contains(".traineddata", StringComparison.OrdinalIgnoreCase))) {
                return true;
            }
        }
        return false;
    }
}
