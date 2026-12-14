using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Extraction;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class MainWindow : Window {

    private MainWindowViewModel ViewModel => (MainWindowViewModel)this.DataContext!;

    private static readonly DataFormat<string> NodePathFormat =
        DataFormat.CreateStringApplicationFormat("dvfolio-node-path");

    private readonly AppSettings _appSettings = AppSettingsService.Load();

    private ArchiveNodeViewModel? _contextNode;
    private Point _dragStart;
    private ArchiveNodeViewModel? _dragCandidate;
    private bool _dragging;
    private ArchiveNodeViewModel? _dropTarget;
    private TreeViewItem? _expandItem;
    private readonly DispatcherTimer _expandTimer = new() {
        Interval = TimeSpan.FromMilliseconds(600),
    };

    public MainWindow()
        : this(null) {
    }

    public MainWindow(string? startupArchivePath) {
        this.InitializeComponent();
        this.DataContext = new MainWindowViewModel();
        this.ViewModel.ApplySettings(this._appSettings);
        this.Closed += (_, _) => this.ViewModel.Dispose();
        this.ViewModel.Nodes.CollectionChanged += (_, _) => this._contextNode = null;
        this.ViewModel.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(MainWindowViewModel.ArchivePath)
                || e.PropertyName == nameof(MainWindowViewModel.HasArchive)) {
                this._contextNode = null;
            }
        };
        if (this.ArchiveTree.ContextMenu is { } contextMenu) {
            contextMenu.Closed += (_, _) => {
                ArchiveNodeViewModel? node = this._contextNode;
                Dispatcher.UIThread.Post(() => {
                    if (ReferenceEquals(this._contextNode, node)) {
                        this._contextNode = null;
                    }
                });
            };
        }
        DragDrop.SetAllowDrop(this.ArchiveTree, true);
        this.ArchiveTree.AddHandler(
            InputElement.PointerPressedEvent,
            this.ArchiveTree_PointerPressed,
            RoutingStrategies.Tunnel);
        this.ArchiveTree.AddHandler(
            InputElement.PointerMovedEvent,
            this.ArchiveTree_PointerMoved,
            RoutingStrategies.Tunnel);
        this.ArchiveTree.AddHandler(
            InputElement.PointerReleasedEvent,
            this.ArchiveTree_PointerReleased,
            RoutingStrategies.Tunnel);
        DragDrop.AddDragOverHandler(this.ArchiveTree, this.ArchiveTree_DragOver);
        DragDrop.AddDragLeaveHandler(this.ArchiveTree, this.ArchiveTree_DragLeave);
        DragDrop.AddDropHandler(this.ArchiveTree, this.ArchiveTree_Drop);
        this._expandTimer.Tick += (_, _) => {
            if (this._expandItem != null) {
                this._expandItem.IsExpanded = true;
            }
            this._expandTimer.Stop();
        };
        if (!string.IsNullOrWhiteSpace(startupArchivePath)) {
            this.Opened += async (_, _) => await this.ViewModel.OpenAsync(startupArchivePath!);
        }
    }

    private async void OpenArchive_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = "Открыть DjVu",
                AllowMultiple = false,
                FileTypeFilter = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu", "*.djv" } },
                    FilePickerFileTypes.All,
                },
            });
        if (files.Count == 0) {
            return;
        }
        await this.ViewModel.OpenAsync(GetLocalPath(files[0]));
    }

    private async void CreateFromFiles_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<string> sources = await this.PickFilesAsync("Выберите изображения");
        if (sources.Count != 0) {
            await this.ShowCreateWizardAsync(sources);
        }
    }

    private async void CreateFromFolder_Click(object? sender, RoutedEventArgs e) {
        string? folder = await this.PickFolderAsync("Выберите папку с изображениями");
        if (folder != null) {
            await this.ShowCreateWizardAsync(new[] { folder });
        }
    }

    private async Task ShowCreateWizardAsync(IReadOnlyList<string> initialSources) {
        CreateArchiveResult? result = await new CreateArchiveWindow(initialSources, this._appSettings)
            .ShowDialog<CreateArchiveResult?>(this);
        if (result == null) {
            return;
        }
        string? pdf = result.Sources.FirstOrDefault(IsPdf);
        if (pdf != null && result.Sources.Count != 1) {
            this.ViewModel.Status = "PDF импортируется только как единственный источник.";
            return;
        }
        bool created;
        if (pdf != null) {
            ArchiveCreationSettings pdfSettings = result.Settings with {
                Dpi = result.Settings.Dpi > 0 ? result.Settings.Dpi : 300,
            };
            created = await this.ViewModel.CreateFromPdfAsync(pdf, result.OutputPath, pdfSettings);
            if (created) {
                this._appSettings.PdfDpi = pdfSettings.Dpi;
            }
        } else {
            created = await this.ViewModel.CreateAsync(
                result.Sources,
                result.OutputPath,
                result.Settings);
        }
        if (created) {
            this._appSettings.DefaultProfile = result.Settings.ProfileName;
            this._appSettings.CreateDpi = result.Settings.Dpi;
            this._appSettings.IncludeRootFolder = result.Settings.IncludeRootFolder;
            this._appSettings.Recursive = result.Settings.Recursive;
            this._appSettings.PreserveHierarchy = result.Settings.PreserveHierarchy;
            this._appSettings.LastOutputDirectory = System.IO.Path.GetDirectoryName(result.OutputPath);
            this.ViewModel.ApplySettings(this._appSettings);
            this.SaveSettingsSafe();
        }
    }

    private async void AddFiles_Click(object? sender, RoutedEventArgs e) {
        await this.AddFilesToAsync(this.SelectedTargetFolder());
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e) {
        await this.AddFolderToAsync(this.SelectedTargetFolder());
    }

    private async void Extract_Click(object? sender, RoutedEventArgs e) {
        var dialog = new ExtractOptionsWindow();
        ExtractDialogResult? options = await dialog.ShowDialog<ExtractDialogResult?>(this);
        if (options == null) {
            return;
        }
        string? folder = await this.PickFolderAsync("Куда извлечь страницы");
        if (folder == null) {
            return;
        }
        await this.ViewModel.ExtractAsync(folder, options.Format, options.Options);
    }

    private async void Scan_Click(object? sender, RoutedEventArgs e) {
        var window = new ScanWindow(this.ViewModel, this._appSettings);
        await window.ShowDialog(this);
        window.ViewModel.SaveSettings(this._appSettings);
        this.SaveSettingsSafe();
    }

    private void CancelOperation_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.CancelOperation();
    }

    private async void Settings_Click(object? sender, RoutedEventArgs e) {
        bool saved = await new SettingsWindow(this._appSettings).ShowDialog<bool>(this);
        if (saved) {
            this.ViewModel.ApplySettings(this._appSettings);
            this.SaveSettingsSafe();
        }
    }

    private void SaveSettingsSafe() {
        try {
            AppSettingsService.Save(this._appSettings);
        } catch (Exception exception) {
            this.ViewModel.Status = "Не удалось сохранить настройки: " + exception.Message;
        }
    }

    private async void Test_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.TestAsync();
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.RefreshAsync();
    }

    private void ArchiveTree_PointerPressed(object? sender, PointerPressedEventArgs e) {
        if (!e.GetCurrentPoint(this.ArchiveTree).Properties.IsLeftButtonPressed) {
            this._dragCandidate = null;
            return;
        }
        this._dragStart = e.GetPosition(this.ArchiveTree);
        this._dragCandidate = FindNode(e.Source);
    }

    private async void ArchiveTree_PointerMoved(object? sender, PointerEventArgs e) {
        if (this._dragCandidate == null
            || this._dragging
            || !e.GetCurrentPoint(this.ArchiveTree).Properties.IsLeftButtonPressed) {
            return;
        }
        Point point = e.GetPosition(this.ArchiveTree);
        if (Math.Abs(point.X - this._dragStart.X) < 6
            && Math.Abs(point.Y - this._dragStart.Y) < 6) {
            return;
        }

        ArchiveNodeViewModel source = this._dragCandidate;
        this._dragging = true;
        try {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(NodePathFormat, source.Path));
            await DragDrop.DoDragDropAsync(
                e,
                data,
                DragDropEffects.Move | DragDropEffects.Copy);
        } finally {
            this._dragging = false;
            this._dragCandidate = null;
            this.ClearDropTarget();
        }
    }

    private void ArchiveTree_PointerReleased(object? sender, PointerReleasedEventArgs e) {
        this._dragCandidate = null;
    }

    private void ArchiveTree_DragOver(object? sender, DragEventArgs e) {
        if (this.ViewModel.IsBusy) {
            e.DragEffects = DragDropEffects.None;
            this.ClearDropTarget();
            return;
        }

        TreeViewItem? targetItem = FindTreeItem(e.Source);
        ArchiveNodeViewModel? target = targetItem?.DataContext as ArchiveNodeViewModel;
        bool internalDrag = e.DataTransfer.Contains(NodePathFormat);
        bool externalFiles = e.DataTransfer.Contains(DataFormat.File);
        DragDropEffects effects = DragDropEffects.None;
        if (internalDrag) {
            string? sourcePath = e.DataTransfer.TryGetValue(NodePathFormat);
            bool valid = !string.IsNullOrWhiteSpace(sourcePath)
                && (target == null
                    || (!string.Equals(target.Path, sourcePath, StringComparison.Ordinal)
                        && !target.Path.StartsWith(sourcePath + "/", StringComparison.Ordinal)));
            if (valid) {
                effects = DragDropEffects.Move;
            }
        } else if (externalFiles) {
            effects = DragDropEffects.Copy;
        }

        e.DragEffects = effects;
        if (effects == DragDropEffects.None) {
            this.ClearDropTarget();
            return;
        }

        this.SetDropTarget(target, targetItem);
    }

    private void ArchiveTree_DragLeave(object? sender, DragEventArgs e) {
        this.ClearDropTarget();
    }

    private void SetDropTarget(ArchiveNodeViewModel? target, TreeViewItem? item) {
        if (ReferenceEquals(this._dropTarget, target)) {
            return;
        }
        if (this._dropTarget != null) {
            this._dropTarget.IsDropTarget = false;
        }
        this._dropTarget = target;
        if (target != null) {
            target.IsDropTarget = true;
        }
        this._expandTimer.Stop();
        this._expandItem = target != null && target.IsFolder && item != null && !item.IsExpanded
            ? item
            : null;
        if (this._expandItem != null) {
            this._expandTimer.Start();
        }
    }

    private void ClearDropTarget() {
        this._expandTimer.Stop();
        this._expandItem = null;
        if (this._dropTarget != null) {
            this._dropTarget.IsDropTarget = false;
            this._dropTarget = null;
        }
    }

    private async void ArchiveTree_Drop(object? sender, DragEventArgs e) {
        this.ClearDropTarget();
        TreeViewItem? targetItem = FindTreeItem(e.Source);
        ArchiveNodeViewModel? target = targetItem?.DataContext as ArchiveNodeViewModel;
        if (e.DataTransfer.TryGetValue(NodePathFormat) is string sourcePath) {
            if (string.IsNullOrWhiteSpace(sourcePath) || this.ViewModel.IsBusy) {
                return;
            }
            if (target != null
                && (string.Equals(target.Path, sourcePath, StringComparison.Ordinal)
                    || target.Path.StartsWith(sourcePath + "/", StringComparison.Ordinal))) {
                return;
            }
            string destination;
            string? beforePath = null;
            string? afterPath = null;
            if (target == null) {
                destination = "";
            } else if (target.IsFolder) {
                destination = target.Path;
            } else {
                destination = target.Node.Parent?.Path ?? "";
                double y = e.GetPosition(targetItem!).Y;
                if (y < targetItem!.Bounds.Height / 2) {
                    beforePath = target.Path;
                } else {
                    afterPath = target.Path;
                }
            }
            if (!string.Equals(sourcePath, beforePath, StringComparison.Ordinal)
                && !string.Equals(sourcePath, afterPath, StringComparison.Ordinal)) {
                await this.ViewModel.MoveAsync(sourcePath, destination, beforePath, afterPath);
            }
            return;
        }

        IReadOnlyList<IStorageItem> files = e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>();
        if (files.Count == 0) {
            return;
        }
        string? folder = target == null
            ? null
            : target.IsFolder
                ? target.Path
                : target.Node.Parent?.Path;
        string[] sources = files
            .Select(GetLocalPath)
            .Where(IsSupportedImage)
            .ToArray();
        if (sources.Length != 0) {
            await this.ViewModel.AddToFolderAsync(sources, folder);
        }
    }

    private static ArchiveNodeViewModel? FindNode(object? source) {
        return FindTreeItem(source)?.DataContext as ArchiveNodeViewModel;
    }

    private static TreeViewItem? FindTreeItem(object? source) {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors().OfType<TreeViewItem>().FirstOrDefault()
            : null;
    }

    private static bool IsSupportedImage(string path) {
        string extension = System.IO.Path.GetExtension(path);
        return extension.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".tiff", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".webp", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pnm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pbm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".pgm", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".ppm", StringComparison.OrdinalIgnoreCase);
    }

    private void ArchiveTree_ContextRequested(object? sender, ContextRequestedEventArgs e) {
        this._contextNode = null;
        if (e.Source is Visual visual) {
            TreeViewItem? item = visual
                .GetSelfAndVisualAncestors()
                .OfType<TreeViewItem>()
                .FirstOrDefault();
            if (item?.DataContext is ArchiveNodeViewModel node
                && this.IsCurrentTreeNode(node)) {
                this._contextNode = node;
                item.IsSelected = true;
            }
        }
    }

    private void ArchiveTreeContextMenu_Opening(object? sender, CancelEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        bool hasNode = node != null;
        bool isFolder = node?.IsFolder == true;
        this.NewFolderMenuItem.IsEnabled = isFolder;
        this.AddFilesHereMenuItem.IsEnabled = isFolder;
        this.AddFolderHereMenuItem.IsEnabled = isFolder;
        this.AddPdfHereMenuItem.IsEnabled = isFolder;
        this.RenameMenuItem.IsEnabled = hasNode;
        this.DeleteMenuItem.IsEnabled = hasNode;
        this.DeleteKeepPagesMenuItem.IsEnabled = isFolder;
        this.ExtractNodeMenuItem.IsEnabled = hasNode;
        this.OcrNodeMenuItem.IsEnabled = hasNode;
        this.ExportPdfNodeMenuItem.IsEnabled = hasNode;
    }

    private async void NewFolder_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        string parent = node.IsFolder ? node.Path : node.Node.Parent?.Path ?? "";
        TextPromptResult? result = await new TextPromptWindow(
            "Новая папка",
            "Имя папки:",
            "new-folder").ShowDialog<TextPromptResult?>(this);
        if (result == null || !this.IsCurrentTreeNode(node)) {
            return;
        }
        string path = string.IsNullOrEmpty(parent) ? result.Value : parent + "/" + result.Value;
        await this.ViewModel.CreateFolderAsync(path);
    }

    private async void AddFilesHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null || !node.IsFolder) {
            return;
        }
        await this.AddFilesToAsync(node.Path, node);
    }

    private async void AddFolderHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null || !node.IsFolder) {
            return;
        }
        await this.AddFolderToAsync(node.Path, node);
    }

    private async void AddPdf_Click(object? sender, RoutedEventArgs e) {
        await this.AddPdfToAsync(this.SelectedTargetFolder());
    }

    private async void AddPdfHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null || !node.IsFolder) {
            return;
        }
        await this.AddPdfToAsync(node.Path, node);
    }

    private async void Ocr_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.ViewModel.SelectedNode;
        await this.RunOcrAsync(node?.Path, node);
    }

    private async void OcrNode_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        await this.RunOcrAsync(node.Path, node);
    }

    private async void ExportPdf_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.ViewModel.SelectedNode;
        await this.RunExportPdfAsync(node?.Path, node);
    }

    private async void ExportPdfNode_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        await this.RunExportPdfAsync(node.Path, node);
    }

    private async void Rename_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        TextPromptResult? result = await new TextPromptWindow(
            "Переименование",
            "Новое имя:",
            node.Name).ShowDialog<TextPromptResult?>(this);
        if (result != null && this.IsCurrentTreeNode(node)) {
            await this.ViewModel.RenameAsync(node.Path, result.Value);
        }
    }

    private async void Delete_Click(object? sender, RoutedEventArgs e) {
        await this.RemoveContextNodeAsync(keepPages: false);
    }

    private async void DeleteKeepPages_Click(object? sender, RoutedEventArgs e) {
        await this.RemoveContextNodeAsync(keepPages: true);
    }

    private async void ExtractNode_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        ExtractDialogResult? options = await new ExtractOptionsWindow()
            .ShowDialog<ExtractDialogResult?>(this);
        if (options == null) {
            return;
        }
        string? folder = await this.PickFolderAsync("Куда извлечь страницы");
        if (folder == null || !this.IsCurrentTreeNode(node)) {
            return;
        }
        await this.ViewModel.ExtractAsync(folder, options.Format, options.Options, node.Path);
    }

    private async Task RemoveContextNodeAsync(bool keepPages) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        string message = keepPages
            ? "Удалить папку '" + node.Name + "', сохранив страницы?"
            : "Удалить '" + node.Name + "' и связанные страницы?";
        bool confirmed = await new ConfirmWindow("Удаление", message)
            .ShowDialog<bool>(this);
        if (confirmed && this.IsCurrentTreeNode(node)) {
            await this.ViewModel.RemoveAsync(node.Path, keepPages);
        }
    }

    private string? SelectedTargetFolder() {
        ArchiveNodeViewModel? node = this.ViewModel.SelectedNode;
        return node == null ? null : node.IsFolder ? node.Path : node.Node.Parent?.Path;
    }

    private ArchiveNodeViewModel? CurrentContextNode() {
        ArchiveNodeViewModel? node = this._contextNode;
        if (node != null && this.IsCurrentTreeNode(node)) {
            return node;
        }
        if (ReferenceEquals(this._contextNode, node)) {
            this._contextNode = null;
        }
        return null;
    }

    private bool IsCurrentTreeNode(ArchiveNodeViewModel node) {
        return ContainsNode(this.ViewModel.Nodes, node);
    }

    private static bool ContainsNode(
        IEnumerable<ArchiveNodeViewModel> nodes,
        ArchiveNodeViewModel node) {

        foreach (ArchiveNodeViewModel candidate in nodes) {
            if (ReferenceEquals(candidate, node)
                || ContainsNode(candidate.Children, node)) {
                return true;
            }
        }
        return false;
    }

    private async Task AddFilesToAsync(
        string? folderPath,
        ArchiveNodeViewModel? contextNode = null) {

        if (contextNode != null && !this.IsCurrentTreeNode(contextNode)) {
            return;
        }
        IReadOnlyList<string> sources = await this.PickFilesAsync("Добавить изображения");
        if (sources.Count != 0
            && (contextNode == null || this.IsCurrentTreeNode(contextNode))) {
            await this.ViewModel.AddToFolderAsync(sources, folderPath);
        }
    }

    private async Task AddFolderToAsync(
        string? folderPath,
        ArchiveNodeViewModel? contextNode = null) {

        if (contextNode != null && !this.IsCurrentTreeNode(contextNode)) {
            return;
        }
        string? folder = await this.PickFolderAsync("Добавить папку");
        if (folder != null
            && (contextNode == null || this.IsCurrentTreeNode(contextNode))) {
            await this.ViewModel.AddToFolderAsync(new[] { folder }, folderPath);
        }
    }

    private async Task AddPdfToAsync(
        string? folderPath,
        ArchiveNodeViewModel? contextNode = null) {

        if (contextNode != null && !this.IsCurrentTreeNode(contextNode)) {
            return;
        }
        string? pdf = await this.PickPdfAsync("Добавить PDF");
        if (pdf != null
            && (contextNode == null || this.IsCurrentTreeNode(contextNode))) {
            await this.ViewModel.AddPdfAsync(pdf, folderPath);
        }
    }

    private async Task RunOcrAsync(
        string? nodePath,
        ArchiveNodeViewModel? targetNode = null) {

        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = "Сначала откройте архив.";
            return;
        }
        if (targetNode != null && !this.IsCurrentTreeNode(targetNode)) {
            return;
        }
        OcrDialogResult? result = await new OcrWindow(this._appSettings)
            .ShowDialog<OcrDialogResult?>(this);
        if (result == null
            || (targetNode != null && !this.IsCurrentTreeNode(targetNode))) {
            return;
        }
        string? effectivePath = targetNode?.Path ?? nodePath;
        var options = new OcrOptions {
            Language = result.Language,
            TessdataPath = result.TessdataPath,
            ReplaceExisting = result.ReplaceExisting,
            NodePath = result.AllPages ? null : effectivePath,
        };
        bool success = await this.ViewModel.OcrAsync(options, result.AllPages ? null : effectivePath);
        if (success) {
            this._appSettings.OcrLanguage = result.Language;
            this._appSettings.OcrTessdataPath = result.TessdataPath;
            this._appSettings.OcrReplaceExisting = result.ReplaceExisting;
            this.SaveSettingsSafe();
        }
    }

    private async Task RunExportPdfAsync(
        string? nodePath,
        ArchiveNodeViewModel? targetNode = null) {

        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = "Сначала откройте архив.";
            return;
        }
        if (targetNode != null && !this.IsCurrentTreeNode(targetNode)) {
            return;
        }
        ExportPdfDialogResult? result = await new ExportPdfWindow()
            .ShowDialog<ExportPdfDialogResult?>(this);
        if (result == null
            || (targetNode != null && !this.IsCurrentTreeNode(targetNode))) {
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = "Экспорт в PDF",
                SuggestedFileName = "export.pdf",
                DefaultExtension = "pdf",
                FileTypeChoices = new[] {
                    new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } },
                },
            });
        if (file == null
            || (targetNode != null && !this.IsCurrentTreeNode(targetNode))) {
            return;
        }
        await this.ViewModel.ExportPdfAsync(
            file.Path.LocalPath,
            result.AllPages ? null : targetNode?.Path ?? nodePath,
            result.AllPages,
            result.IncludeTextLayer);
    }

    private async Task<string?> PickPdfAsync(string title) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = title,
                AllowMultiple = false,
                FileTypeFilter = new[] {
                    new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } },
                },
            });
        return files.Count == 0 ? null : GetLocalPath(files[0]);
    }

    private static bool IsPdf(string path) {
        return string.Equals(
            System.IO.Path.GetExtension(path),
            ".pdf",
            StringComparison.OrdinalIgnoreCase);
    }

    private async Task<IReadOnlyList<string>> PickFilesAsync(string title) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = title,
                AllowMultiple = true,
                FileTypeFilter = new[] {
                    new FilePickerFileType("Изображения") { Patterns = new[] { "*.tif", "*.tiff", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif" } },
                    FilePickerFileTypes.All,
                },
            });
        return files.Select(GetLocalPath).ToArray();
    }

    private async Task<string?> PickFolderAsync(string title) {
        IReadOnlyList<IStorageFolder> folders = await this.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions {
                Title = title,
                AllowMultiple = false,
            });
        return folders.Count == 0 ? null : GetLocalPath(folders[0]);
    }

    private async Task<string?> PickSaveArchiveAsync() {
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = "Сохранить DjVu",
                SuggestedFileName = "archive.djvu",
                DefaultExtension = "djvu",
                FileTypeChoices = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu" } },
                },
            });
        return file == null ? null : GetLocalPath(file);
    }

    private static string GetLocalPath(IStorageItem item) {
        return item.Path.LocalPath;
    }
}
