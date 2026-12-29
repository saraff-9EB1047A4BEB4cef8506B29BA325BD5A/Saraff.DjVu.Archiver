using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.GestureRecognizers;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class MainWindow : Window {

    private MainWindowViewModel ViewModel => (MainWindowViewModel)this.DataContext!;

    private static readonly DataFormat<string> NodePathsFormat =
        DataFormat.CreateStringApplicationFormat("dvfolio-node-paths");

    private const double MinPreviewZoomPercent = 10;
    private const double MaxPreviewZoomPercent = 400;

    private readonly AppSettings _appSettings;
    private readonly AppDependencies _dependencies;
    private readonly AppWindowComposition? _defaultComposition;
    private bool? _compactLayout;
    private string? _dropDestination;
    private bool _updatingPreviewZoom;
    private ComboBoxItem? _customPreviewZoomItem;
    private bool _allowClose;
    private bool _confirmingClose;
    private bool _handlingStartupRequest;
    private SelectionScope _selectionScope = SelectionScope.Tree;
    private JobsWindow? _jobsWindow;

    private enum SelectionScope {
        Tree,
        Pages,
    }

    private ArchiveNodeViewModel? _contextNode;
    private Point _dragStart;
    private ArchiveNodeViewModel? _dragCandidate;
    private IReadOnlyList<string>? _dragTreeSelection;
    private bool _dragging;
    private Point _pageDragStart;
    private PageItemViewModel? _pageDragCandidate;
    private IReadOnlyList<string>? _pageDragSelection;
    private bool _pageDragging;
    private ArchiveNodeViewModel? _dropTarget;
    private TreeViewItem? _expandItem;
    private readonly DispatcherTimer _expandTimer = new() {
        Interval = TimeSpan.FromMilliseconds(600),
    };
    private CancellationTokenSource? _printWatcherCancellation;
    private Task? _printWatcherTask;

    public MainWindow()
        : this(AppServices.CreateDefaultMainWindow(), StartupRequest.Empty) {
    }

    private MainWindow(AppWindowComposition composition, StartupRequest startupRequest)
        : this(composition.ViewModel, composition.Dependencies, startupRequest) {
        this._defaultComposition = composition;
    }

    public MainWindow(
        MainWindowViewModel viewModel,
        AppDependencies dependencies,
        StartupRequest startupRequest) {

        this._dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        this._appSettings = dependencies.Settings;
        LocalizationManager.Initialize(this._appSettings.Language);
        App.ApplyTheme(this._appSettings.Theme);
        this.InitializeComponent();
        this.StartVersionText.Text = Loc.F("Version", ProductVersion.Current);
        this.DataContext = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        this.ViewModel.ApplySettings(this._appSettings);
        this.ViewModel.UnsavedChangesPrompt = this.PromptUnsavedChangesAsync;
        this.ArchiveTree.GotFocus += (_, _) => this._selectionScope = SelectionScope.Tree;
        this.PageList.GotFocus += (_, _) => this._selectionScope = SelectionScope.Pages;
        LocalizationManager.LanguageChanged += this.Localization_LanguageChanged;
        this.Closed += (_, _) => {
            LocalizationManager.LanguageChanged -= this.Localization_LanguageChanged;
            this.CancelPrintWatcher();
            try {
                this._dependencies.MountService.Dispose();
            } catch (Exception) {
            }
            this.ViewModel.Dispose();
            this._defaultComposition?.Dispose();
        };
        this.Closing += this.MainWindow_Closing;
        this.ViewModel.Nodes.CollectionChanged += (_, _) => this._contextNode = null;
        this.ViewModel.PropertyChanged += (_, e) => {
            if (e.PropertyName == nameof(MainWindowViewModel.ArchivePath)
                || e.PropertyName == nameof(MainWindowViewModel.HasArchive)) {
                this._contextNode = null;
            }
            if (e.PropertyName == nameof(MainWindowViewModel.ArchivePath)) {
                this.RememberArchive(this.ViewModel.ArchivePath);
                this.UpdateWindowTitle();
            }
            if (e.PropertyName is nameof(MainWindowViewModel.SelectedPage) or nameof(MainWindowViewModel.PageCount)) {
                this.UpdatePageNumber();
                this.UpdateAdjacentPageButtons();
            } else if (e.PropertyName is nameof(MainWindowViewModel.HasArchive) or nameof(MainWindowViewModel.IsBusy)) {
                this.UpdateAdjacentPageButtons();
            }
            if (e.PropertyName == nameof(MainWindowViewModel.TargetFolderPath)) {
                this.UpdateDestination();
            }
            if (e.PropertyName == nameof(MainWindowViewModel.Preview)) {
                this.PreviewScroll.Offset = default;
                this.UpdatePreviewSize();
            }
            if (e.PropertyName == nameof(MainWindowViewModel.HasArchive)) {
                this.UpdateArchiveCommands();
            }
        };
        this.UpdateArchiveCommands();
        this.UpdateRecentArchives();
        this.UpdateDestination();
        this.UpdatePageNumber();
        this.UpdateAdjacentPageButtons();
        this.UpdateWindowTitle();
        this.Workspace.SizeChanged += (_, e) => {
            if (e.WidthChanged) {
                this.UpdateWorkspaceLayout();
            }
        };
        this.PreviewScroll.AddHandler(
            InputElement.PointerWheelChangedEvent,
            this.PreviewScroll_PointerWheelChanged,
            RoutingStrategies.Tunnel);
        this.KeyDown += this.MainWindow_KeyDown;
        DragDrop.SetAllowDrop(this.StartDropZone, true);
        DragDrop.AddDragOverHandler(this.StartDropZone, this.StartZone_DragOver);
        DragDrop.AddDragLeaveHandler(this.StartDropZone, (_, _) => this.StartDropZone.Classes.Remove("dropTarget"));
        DragDrop.AddDropHandler(this.StartDropZone, this.StartZone_Drop);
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
        this.PageList.AddHandler(
            InputElement.PointerPressedEvent,
            this.PageList_PointerPressed,
            RoutingStrategies.Tunnel);
        this.PageList.AddHandler(
            InputElement.PointerMovedEvent,
            this.PageList_PointerMoved,
            RoutingStrategies.Tunnel);
        this.PageList.AddHandler(
            InputElement.PointerReleasedEvent,
            this.PageList_PointerReleased,
            RoutingStrategies.Tunnel);
        this._expandTimer.Tick += (_, _) => {
            if (this._expandItem != null) {
                this._expandItem.IsExpanded = true;
            }
            this._expandTimer.Stop();
        };
        this.StartPrintWatcher();
        if (startupRequest != null && !startupRequest.IsEmpty) {
            this.Opened += async (_, _) => await this.HandleStartupRequestAsync(startupRequest);
        }
    }

    private async Task RestartPrintWatcherAsync() {
        await this.StopPrintWatcherAsync().ConfigureAwait(true);
        this.StartPrintWatcher();
    }

    private void StartPrintWatcher() {
        try {
            PrintSettings settings = this._dependencies.PrintSettingsStore.Load();
            if (!settings.Enabled) {
                return;
            }
            PrintSettingsIssue issue = settings.GetValidationIssue(out string? issueDetail);
            if (issue != PrintSettingsIssue.None) {
                this.ViewModel.Status = Loc.F(
                    "Status.PrintFailed",
                    PrintLocalization.FormatValidationIssue(settings, issue, issueDetail));
                return;
            }
            PrintJobTarget target = settings.CreateTarget();
            PdfRenderOptions renderOptions = settings.CreateRenderOptions();
            ArchiveCreationOptions creationOptions = settings.CreateCreationOptions(
                this._appSettings.DefaultProfile,
                this._dependencies.ProfileStore);
            PrintArchiveDelivery? archiveDelivery = null;
            if (settings.Mode == PrintDeliveryMode.AddToArchive) {
                archiveDelivery = (sourcePath, cancellationToken, progress) => {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Dispatcher.UIThread.InvokeAsync(async () => {
                        cancellationToken.ThrowIfCancellationRequested();
                        return await this.ViewModel.AddPrintedPdfAsync(
                            sourcePath,
                            target,
                            renderOptions,
                            creationOptions,
                            cancellationToken).ConfigureAwait(true);
                    }).GetAwaiter().GetResult();
                };
            }
            var processor = this._dependencies.PrintJobProcessorFactory.Create(
                target,
                renderOptions,
                creationOptions,
                archiveDelivery);
            var worker = this._dependencies.PrintInboxWorkerFactory.Create(new PrintInboxWorkerOptions {
                InboxDirectory = settings.ResolveInboxDirectory(),
                Processor = processor,
                KeepProcessedSource = settings.KeepProcessedSource,
                JobCompleted = outcome => this.OnPrintJobCompleted(settings, outcome),
                ErrorOccurred = exception => Dispatcher.UIThread.Post(
                    () => this.ViewModel.Status = Loc.F("Status.PrintFailed", exception.Message)),
            });
            var cancellation = new CancellationTokenSource();
            this._printWatcherCancellation = cancellation;
            this._printWatcherTask = Task.Run(async () => {
                try {
                    await worker.RunAsync(cancellation.Token).ConfigureAwait(false);
                } catch (OperationCanceledException) {
                } catch (Exception exception) {
                    Dispatcher.UIThread.Post(
                        () => this.ViewModel.Status = Loc.F("Status.PrintFailed", exception.Message));
                }
            });
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is InvalidOperationException
            || exception is NotSupportedException) {
            this.ViewModel.Status = Loc.F("Status.PrintFailed", exception.Message);
        }
    }

    private async Task StopPrintWatcherAsync() {
        CancellationTokenSource? cancellation = this._printWatcherCancellation;
        Task? task = this._printWatcherTask;
        this._printWatcherCancellation = null;
        this._printWatcherTask = null;
        if (cancellation != null) {
            try {
                cancellation.Cancel();
            } catch (ObjectDisposedException) {
            }
        }
        if (task != null) {
            try {
                await task.ConfigureAwait(true);
            } catch (Exception) {
            }
        }
        cancellation?.Dispose();
    }

    private void CancelPrintWatcher() {
        CancellationTokenSource? cancellation = this._printWatcherCancellation;
        Task? task = this._printWatcherTask;
        this._printWatcherCancellation = null;
        this._printWatcherTask = null;
        if (cancellation == null) {
            return;
        }
        try {
            cancellation.Cancel();
        } catch (ObjectDisposedException) {
        }
        if (task != null) {
            _ = task.ContinueWith(
                _ => cancellation.Dispose(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        } else {
            cancellation.Dispose();
        }
    }

    private void OnPrintJobCompleted(PrintSettings settings, PrintJobOutcome outcome) {
        Dispatcher.UIThread.Post(async () => {
            if (!outcome.Success) {
                this.ViewModel.Status = Loc.F("Status.PrintFailed", outcome.Error ?? "");
                return;
            }
            this.ViewModel.Status = Loc.F(
                "Status.Printed",
                Path.GetFileName(outcome.OutputPath ?? ""),
                outcome.PageCount);
            if (settings.Mode == PrintDeliveryMode.AddToArchive
                && !string.IsNullOrWhiteSpace(settings.ArchivePath)
                && !string.IsNullOrWhiteSpace(this.ViewModel.ArchivePath)
                && ArchivePathSanitizer.AreSamePath(settings.ArchivePath, this.ViewModel.ArchivePath)
                && !this.ViewModel.IsDirty
                && !this.ViewModel.IsBusy) {
                await this.ViewModel.RefreshAsync();
            }
        });
    }

    public async Task HandleStartupRequestAsync(StartupRequest request) {
        if (request == null || request.IsEmpty) {
            this.BringToFront();
            return;
        }
        this.BringToFront();
        if (this._handlingStartupRequest || this.ViewModel.IsBusy) {
            this.ViewModel.Status = Loc.T("Status.Busy");
            return;
        }
        this._handlingStartupRequest = true;
        try {
            if (request.CreateSources is { Length: > 0 }) {
                if (!await this.PrepareForArchiveChangeAsync()) {
                    return;
                }
                if (request.QuickCreate) {
                    await this.QuickCreateFromShellAsync(request.CreateSources);
                } else {
                    await this.ShowCreateWizardAsync(request.CreateSources);
                }
                return;
            }
            if (!string.IsNullOrWhiteSpace(request.ArchivePath)) {
                if (!await this.PrepareForArchiveChangeAsync()) {
                    return;
                }
                bool opened = await this.ViewModel.OpenAsync(request.ArchivePath!);
                if (request.MountRequested && opened && this.ViewModel.HasArchive) {
                    await this.ShowMountDialogAsync();
                }
            }
        } finally {
            this._handlingStartupRequest = false;
        }
    }

    private async void Mount_Click(object? sender, RoutedEventArgs e) {
        await this.ShowMountDialogAsync();
    }

    private async Task ShowMountDialogAsync() {
        if (!this.ViewModel.HasArchive || string.IsNullOrWhiteSpace(this.ViewModel.ArchivePath)) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        var window = new MountWindow(this.ViewModel.ArchivePath, this._dependencies.MountService);
        await window.ShowDialog(this);
    }

    private void Localization_LanguageChanged() {
        this.StartVersionText.Text = Loc.F("Version", ProductVersion.Current);
        this.UpdateWindowTitle();
        this.UpdateDestination();
    }

    private void UpdateWindowTitle() {
        string title = Loc.T("AppTitle");
        if (this.ViewModel?.HasArchive == true && !string.IsNullOrWhiteSpace(this.ViewModel.ArchivePath)) {
            title += " — " + Path.GetFileName(this.ViewModel.ArchivePath);
        }
        this.Title = title;
    }

    private async Task<bool> PrepareForArchiveChangeAsync() {
        return await this.ViewModel.ResolveUnsavedChangesAsync(inJob: false);
    }

    private async Task<UnsavedChangesChoice> PromptUnsavedChangesAsync() {
        return await new UnsavedChangesWindow().ShowDialog<UnsavedChangesChoice>(this);
    }

    private async void MainWindow_Closing(object? sender, WindowClosingEventArgs e) {
        if (this._allowClose || !this.ViewModel.IsDirty) {
            return;
        }
        e.Cancel = true;
        if (this._confirmingClose) {
            return;
        }
        this._confirmingClose = true;
        try {
            this.ViewModel.ResumeQueueForClose();
            if (await this.PrepareForArchiveChangeAsync()) {
                this._allowClose = true;
                this.Close();
            }
        } finally {
            this._confirmingClose = false;
        }
    }

    private void BringToFront() {
        if (this.WindowState == WindowState.Minimized) {
            this.WindowState = WindowState.Normal;
        }
        this.Activate();
    }

    private async Task QuickCreateFromShellAsync(IReadOnlyList<string> sources) {
        string? source = sources.FirstOrDefault(Directory.Exists) ?? sources.FirstOrDefault(File.Exists);
        if (string.IsNullOrWhiteSpace(source)) {
            this.ViewModel.Status = Loc.T("Status.SourceNotFound");
            return;
        }
        source = Path.GetFullPath(source!);
        if (File.Exists(source) && IsDjVuFile(source)) {
            await this.ViewModel.OpenAsync(source);
            return;
        }
        string outputPath = ArchivePathSuggestions.Suggest(source);
        bool allowOverwrite = false;
        if (File.Exists(outputPath)) {
            bool overwrite = await new ConfirmWindow(
                Loc.T("Dialogs.Overwrite.Title"),
                Loc.F("Dialogs.Overwrite.Message", outputPath))
                .ShowDialog<bool>(this);
            if (!overwrite) {
                return;
            }
            allowOverwrite = true;
        }
        var settings = new ArchiveCreationSettings(
            this._appSettings.DefaultProfile,
            this._appSettings.CreateDpi,
            this._appSettings.IncludeRootFolder,
            this._appSettings.Recursive,
            this._appSettings.PreserveHierarchy);
        bool created;
        if (IsPdf(source)) {
            ArchiveCreationSettings pdfSettings = settings with {
                Dpi = settings.Dpi > 0
                    ? settings.Dpi
                    : (this._appSettings.PdfDpi > 0 ? this._appSettings.PdfDpi : 300),
            };
            created = await this.ViewModel.CreateFromPdfAsync(
                source,
                outputPath,
                pdfSettings,
                allowOverwrite,
                this.CreatePdfRenderOptions(pdfSettings.Dpi, this._appSettings.PdfImportMetadata, this._appSettings.PdfOcrOnImport));
        } else {
            created = await this.ViewModel.CreateAsync(
                new[] { source },
                outputPath,
                settings,
                confirmSkipImage: this.ConfirmSkipImage,
                allowOverwrite: allowOverwrite);
        }
        if (created) {
            this._appSettings.LastOutputDirectory = Path.GetDirectoryName(outputPath);
            this.ViewModel.ApplySettings(this._appSettings);
            this.SaveSettingsSafe();
        }
    }

    private static bool IsDjVuFile(string path) {
        string extension = Path.GetExtension(path);
        return extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".djv", StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateArchiveCommands() {
        bool hasArchive = this.ViewModel.HasArchive;
        this.OcrMenuItem.IsEnabled = hasArchive;
        this.ExportTextMenuItem.IsEnabled = hasArchive;
        this.PdfMenuItem.IsEnabled = hasArchive;
        this.TiffMenuItem.IsEnabled = hasArchive;
        this.PrintMenuItem.IsEnabled = hasArchive;
        this.TestMenuItem.IsEnabled = hasArchive;
        this.RefreshMenuItem.IsEnabled = hasArchive;
    }

    private void UpdateWorkspaceLayout() {
        const double minimumPreviewWidth = 350;
        double width = this.Workspace.Bounds.Width;
        if (width <= 0) {
            return;
        }
        bool compact = width < 1120;
        this._compactLayout = compact;
        var columns = this.Workspace.ColumnDefinitions;
        columns[0].MinWidth = 180;
        columns[0].MaxWidth = 440;
        columns[2].MinWidth = compact ? 0 : 160;
        columns[2].MaxWidth = 420;
        columns[4].MinWidth = minimumPreviewWidth;
        columns[0].Width = new GridLength(Math.Clamp(this._appSettings.TreePaneWidth, 180, 440));
        columns[1].Width = new GridLength(compact ? 0 : 6);
        columns[2].Width = new GridLength(compact ? 0 : Math.Clamp(this._appSettings.PagesPaneWidth, 160, 420));
        columns[3].Width = new GridLength(6);
        if (!compact) {
            // Keep both saved panes usable when returning to a smaller wide window.
            double maxPages = width - columns[0].Width.Value - minimumPreviewWidth - 12;
            columns[2].Width = new GridLength(Math.Min(columns[2].Width.Value, maxPages));
        }
        Grid.SetColumn(this.PagesPane, compact ? 0 : 2);
        this.TreeSplitter.IsVisible = !compact;
        this.CompactTabs.IsVisible = compact;
        this.UpdateNavigationPanes();
    }

    private void PaneSplitter_DragCompleted(object? sender, VectorEventArgs e) {
        var columns = this.Workspace.ColumnDefinitions;
        this._appSettings.TreePaneWidth = columns[0].Width.Value;
        if (this._compactLayout != true) {
            this._appSettings.PagesPaneWidth = columns[2].Width.Value;
        }
        this.SaveSettingsSafe();
    }

    private void NavigationTab_Changed(object? sender, RoutedEventArgs e) {
        if (this._compactLayout.HasValue && sender is RadioButton { IsChecked: true }) {
            this.UpdateNavigationPanes();
        }
    }

    private void UpdateNavigationPanes() {
        bool compact = this._compactLayout == true;
        bool showPages = this.PagesTab.IsChecked == true;
        this.TreePane.IsVisible = !compact || !showPages;
        this.PagesPane.IsVisible = !compact || showPages;
    }

    private void PreviewZoom_Changed(object? sender, SelectionChangedEventArgs e) {
        if (this._updatingPreviewZoom || sender is not ComboBox zoomBox) {
            return;
        }
        if (!ReferenceEquals(zoomBox.SelectedItem, this._customPreviewZoomItem)) {
            this.RemoveCustomPreviewZoomItem();
        }
        if (this.DataContext is MainWindowViewModel
            && zoomBox.SelectedItem is ComboBoxItem { Tag: "page" or "width" }) {
            this.PreviewScroll.Offset = default;
        }
        this.UpdatePreviewSize();
    }

    private void PreviewScroll_PointerWheelChanged(object? sender, PointerWheelEventArgs e) {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) {
            return;
        }
        if (this.ViewModel.Preview is not { } bitmap || this.ViewModel.IsBusy) {
            return;
        }
        e.Handled = true;
        double current = this.GetCurrentPreviewZoomPercent(bitmap);
        double factor = e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        int next = (int)Math.Clamp(
            Math.Round(current * factor),
            MinPreviewZoomPercent,
            MaxPreviewZoomPercent);
        if (next == (int)Math.Round(current)) {
            return;
        }

        Point pointer = e.GetPosition(this.PreviewScroll);
        Point imageOrigin = this.PreviewImage.TranslatePoint(default, this.PreviewScroll) ?? default;
        double oldWidth = Math.Max(1, this.PreviewImage.Bounds.Width);
        double oldHeight = Math.Max(1, this.PreviewImage.Bounds.Height);
        double relativeX = Math.Clamp((pointer.X - imageOrigin.X) / oldWidth, 0, 1);
        double relativeY = Math.Clamp((pointer.Y - imageOrigin.Y) / oldHeight, 0, 1);

        this.SetCustomPreviewZoom(next);
        this.UpdatePreviewSize();

        Dispatcher.UIThread.Post(() => {
            Point origin = this.PreviewImage.TranslatePoint(default, this.PreviewScroll) ?? default;
            double newWidth = Math.Max(1, this.PreviewImage.Bounds.Width);
            double newHeight = Math.Max(1, this.PreviewImage.Bounds.Height);
            Vector current = this.PreviewScroll.Offset;
            double desiredLeft = pointer.X - relativeX * newWidth;
            double desiredTop = pointer.Y - relativeY * newHeight;
            this.PreviewScroll.Offset = new Vector(
                Math.Max(0, current.X + origin.X - desiredLeft),
                Math.Max(0, current.Y + origin.Y - desiredTop));
        }, DispatcherPriority.Loaded);
    }

    private double GetCurrentPreviewZoomPercent(Bitmap bitmap) {
        if (this.PreviewImage.Bounds.Width > 0 && bitmap.PixelSize.Width > 0) {
            return this.PreviewImage.Bounds.Width / bitmap.PixelSize.Width * 100;
        }
        string? zoom = (this.PreviewZoom.SelectedItem as ComboBoxItem)?.Tag as string;
        return int.TryParse(zoom, out int percent) ? percent : 100;
    }

    private void SetCustomPreviewZoom(int percent) {
        string tag = percent.ToString(CultureInfo.InvariantCulture);
        ComboBoxItem? preset = null;
        foreach (object? entry in this.PreviewZoom.Items) {
            if (entry is ComboBoxItem candidate
                && !ReferenceEquals(candidate, this._customPreviewZoomItem)
                && string.Equals(candidate.Tag as string, tag, StringComparison.Ordinal)) {
                preset = candidate;
                break;
            }
        }

        this._updatingPreviewZoom = true;
        try {
            this.RemoveCustomPreviewZoomItemCore();
            if (preset != null) {
                this.PreviewZoom.SelectedItem = preset;
                return;
            }
            var item = new ComboBoxItem {
                Tag = tag,
                Content = tag + "%"
            };
            this._customPreviewZoomItem = item;
            this.PreviewZoom.Items.Add(item);
            this.PreviewZoom.SelectedItem = item;
        } finally {
            this._updatingPreviewZoom = false;
        }
    }

    private void RemoveCustomPreviewZoomItem() {
        if (this._customPreviewZoomItem == null) {
            return;
        }
        this._updatingPreviewZoom = true;
        try {
            this.RemoveCustomPreviewZoomItemCore();
        } finally {
            this._updatingPreviewZoom = false;
        }
    }

    private void RemoveCustomPreviewZoomItemCore() {
        if (this._customPreviewZoomItem is not { } item) {
            return;
        }
        this._customPreviewZoomItem = null;
        this.PreviewZoom.Items.Remove(item);
    }

    private async void PreviewScroll_DoubleTapped(object? sender, TappedEventArgs e) {
        if (this.ViewModel.Preview != null) {
            e.Handled = true;
            await this.OpenFullscreenAsync();
        }
    }

    private async void Fullscreen_Click(object? sender, RoutedEventArgs e) {
        await this.OpenFullscreenAsync();
    }

    private async void MainWindow_KeyDown(object? sender, KeyEventArgs e) {
        if (e.Handled) {
            return;
        }
        bool control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool textEditing = this.IsTextEditingControlFocused();
        if (control) {
            switch (e.Key) {
                case Key.N:
                    e.Handled = true;
                    if (await this.PrepareForArchiveChangeAsync()) {
                        await this.ShowCreateWizardAsync(Array.Empty<string>());
                    }
                    return;
                case Key.O:
                    e.Handled = true;
                    await this.OpenArchiveAsync();
                    return;
                case Key.S:
                    e.Handled = true;
                    if (shift) {
                        await this.SaveAsAsync();
                    } else {
                        await this.ViewModel.SaveAsync();
                    }
                    return;
                case Key.Z:
                    if (textEditing) {
                        return;
                    }
                    e.Handled = true;
                    if (shift) {
                        await this.RedoAsync();
                    } else {
                        await this.UndoAsync();
                    }
                    return;
                case Key.Y:
                    if (textEditing) {
                        return;
                    }
                    e.Handled = true;
                    await this.RedoAsync();
                    return;
                case Key.E:
                    if (textEditing) {
                        return;
                    }
                    e.Handled = true;
                    if (this.ViewModel.HasArchive) {
                        await this.RunExtractAsync(this.GetTreeSelection());
                    }
                    return;
                case Key.P:
                    if (textEditing) {
                        return;
                    }
                    e.Handled = true;
                    if (this.ViewModel.HasArchive) {
                        await this.RunPrintAsync(this.GetTreeSelection());
                    }
                    return;
                case Key.F:
                    e.Handled = true;
                    if (shift) {
                        await this.RunTextSearchAsync(this.ViewModel.SelectedNode);
                    } else {
                        this.FocusSearch();
                    }
                    return;
            }
        }
        if (e.Key == Key.F11
            && !e.Handled
            && this.ViewModel.HasArchive
            && this.ViewModel.Preview != null
            && !this.ViewModel.IsBusy) {
            e.Handled = true;
            _ = this.OpenFullscreenAsync();
            return;
        }
        if (this.ShouldSuppressSingleKeyShortcuts()) {
            return;
        }
        switch (e.Key) {
            case Key.Insert:
                e.Handled = true;
                if (this.ViewModel.HasArchive) {
                    await this.AddFilesToAsync(this.SelectedTargetFolder());
                }
                return;
            case Key.Delete:
                e.Handled = true;
                if (this.ViewModel.HasArchive) {
                    await this.DeleteSelectionAsync();
                }
                return;
            case Key.F5:
                e.Handled = true;
                if (this.ViewModel.HasArchive) {
                    await this.ViewModel.TestAsync();
                }
                return;
            case Key.Space:
                e.Handled = true;
                if (this.ViewModel.HasArchive
                    && this.ViewModel.Preview != null
                    && !this.ViewModel.IsBusy) {
                    await this.OpenFullscreenAsync();
                }
                return;
            case Key.PageUp:
                e.Handled = true;
                this.SelectAdjacentPage(-1);
                return;
            case Key.PageDown:
                e.Handled = true;
                this.SelectAdjacentPage(1);
                return;
            case Key.Add:
            case Key.OemPlus:
                e.Handled = true;
                this.AdjustPreviewZoom(1);
                return;
            case Key.Subtract:
            case Key.OemMinus:
                e.Handled = true;
                this.AdjustPreviewZoom(-1);
                return;
        }
    }

    private bool IsTextEditingControlFocused() {
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        return focused is TextBox or ComboBox or NumericUpDown or Slider;
    }

    private bool ShouldSuppressSingleKeyShortcuts() {
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        return focused is TextBox
            or ComboBox
            or ComboBoxItem
            or NumericUpDown
            or Slider
            or Button
            or CheckBox
            or RadioButton
            or ToggleButton
            or MenuItem;
    }

    private void FocusSearch() {
        if (!this.TreePane.IsVisible) {
            this.TreeTab.IsChecked = true;
        }
        this.SearchBox.Focus();
        this.SearchBox.SelectAll();
    }

    private void SelectAdjacentPage(int delta) {
        if (!this.ViewModel.HasArchive || this.ViewModel.PageCount <= 0) {
            return;
        }
        int current = this.ViewModel.SelectedPage?.PageIndex ?? 0;
        int next = Math.Clamp(current + delta, 0, this.ViewModel.PageCount - 1);
        if (this.ViewModel.GoToPage(next + 1)) {
            if (this.PagesPane.IsVisible && this.ViewModel.SelectedPage is { } page) {
                this.PageList.ScrollIntoView(page);
            }
            this.UpdatePageNumber();
        }
    }

    private void AdjustPreviewZoom(int direction) {
        if (this.ViewModel.Preview is not { } bitmap || this.ViewModel.IsBusy) {
            return;
        }
        double current = this.GetCurrentPreviewZoomPercent(bitmap);
        double factor = direction > 0 ? 1.1 : 1 / 1.1;
        int next = (int)Math.Clamp(
            Math.Round(current * factor),
            MinPreviewZoomPercent,
            MaxPreviewZoomPercent);
        if (next == (int)Math.Round(current)) {
            return;
        }
        this.SetCustomPreviewZoom(next);
        this.UpdatePreviewSize();
    }

    private async Task UndoAsync() {
        if (await this.ViewModel.UndoAsync()) {
            this.RevealTreeNode(this.ViewModel.SelectedNode?.Path);
        }
    }

    private async Task RedoAsync() {
        if (await this.ViewModel.RedoAsync()) {
            this.RevealTreeNode(this.ViewModel.SelectedNode?.Path);
        }
    }

    private async Task SaveAsAsync() {
        if (!this.ViewModel.HasArchive) {
            return;
        }
        string? path = await this.PickSaveAsArchiveAsync();
        if (path == null) {
            return;
        }
        string extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension)) {
            path += ".djvu";
        } else if (!extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".djv", StringComparison.OrdinalIgnoreCase)) {
            this.ViewModel.Status = Loc.T("Create.Validation.Extension");
            return;
        }
        await this.ViewModel.SaveAsAsync(path);
    }

    private async Task DeleteSelectionAsync() {
        var paths = new List<string>();
        bool pagesScope = this._selectionScope == SelectionScope.Pages && this.PagesPane.IsVisible;
        if (pagesScope) {
            if (this.PageList.SelectedItems is System.Collections.IEnumerable selectedPages) {
                foreach (object? item in selectedPages) {
                    if (item is PageItemViewModel page) {
                        paths.Add(page.Path);
                    }
                }
            }
            if (paths.Count == 0 && this.ViewModel.SelectedPage is { } selectedPage) {
                paths.Add(selectedPage.Path);
            }
        } else {
            if (this.ArchiveTree.SelectedItems is System.Collections.IEnumerable selectedNodes) {
                foreach (object? item in selectedNodes) {
                    if (item is ArchiveNodeViewModel node) {
                        paths.Add(node.Path);
                    }
                }
            }
            if (paths.Count == 0 && this.ViewModel.SelectedNode is { } selected) {
                paths.Add(selected.Path);
            }
        }
        string[] ordered = paths
            .Distinct(StringComparer.Ordinal)
            .OrderBy(path => path.Count(character => character == '/'))
            .ToArray();
        var targets = new List<string>();
        foreach (string path in ordered) {
            if (!targets.Any(parent => path.StartsWith(parent + "/", StringComparison.Ordinal))) {
                targets.Add(path);
            }
        }
        if (targets.Count == 0) {
            return;
        }
        string description = targets.Count == 1 ? targets[0] : string.Join(", ", targets);
        bool confirmed = await new ConfirmWindow(
            Loc.T("Dialogs.Delete.Title"),
            Loc.F("Dialogs.Delete.Message", description))
            .ShowDialog<bool>(this);
        if (!confirmed) {
            return;
        }
        await this.ViewModel.RemoveManyAsync(targets, keepPages: false);
    }

    private async Task OpenFullscreenAsync() {
        if (!this.ViewModel.HasArchive
            || this.ViewModel.SelectedPage == null
            || this.ViewModel.Preview == null
            || this.ViewModel.IsBusy) {
            return;
        }
        var window = new PageViewerWindow(this.ViewModel);
        await window.ShowDialog(this);
        if (this.PagesPane.IsVisible && this.ViewModel.SelectedPage is { } page) {
            this.PageList.ScrollIntoView(page);
        }
        this.UpdatePageNumber();
    }

    private void PreviewScroll_SizeChanged(object? sender, SizeChangedEventArgs e) {
        this.UpdatePreviewSize();
    }

    private void UpdatePreviewSize() {
        if (this.DataContext is not MainWindowViewModel { Preview: { } bitmap }) {
            return;
        }
        string? zoom = (this.PreviewZoom.SelectedItem as ComboBoxItem)?.Tag as string;
        if (int.TryParse(zoom, out int percent)) {
            double scale = percent / 100.0;
            this.PreviewScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            this.PreviewImage.Width = bitmap.PixelSize.Width * scale;
            this.PreviewImage.Height = bitmap.PixelSize.Height * scale;
            return;
        }

        this.PreviewScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        double width = Math.Max(0, this.PreviewScroll.Bounds.Width - 20);
        double height = Math.Max(0, this.PreviewScroll.Bounds.Height - 20);
        double ratio = (double)bitmap.PixelSize.Width / bitmap.PixelSize.Height;
        if (zoom == "width") {
            if (width / ratio > height) {
                width = Math.Max(0, width - 18); // Leave room for a vertical scrollbar.
            }
        } else {
            width = Math.Min(width, height * ratio);
        }
        this.PreviewImage.Width = width;
        this.PreviewImage.Height = width / ratio;
    }

    private void UpdatePageNumber() {
        this.PageNumber.Text = this.ViewModel.SelectedPage is { } page ? (page.PageIndex + 1).ToString() : "";
    }

    private void GoToPage_Click(object? sender, RoutedEventArgs e) => this.GoToPage();

    private void PreviousPage_Click(object? sender, RoutedEventArgs e) => this.SelectAdjacentPage(-1);

    private void NextPage_Click(object? sender, RoutedEventArgs e) => this.SelectAdjacentPage(1);

    private void UpdateAdjacentPageButtons() {
        int index = this.ViewModel.SelectedPage?.PageIndex ?? -1;
        int count = this.ViewModel.PageCount;
        bool canNavigate = this.ViewModel.HasArchive && !this.ViewModel.IsBusy && index >= 0 && index < count;
        this.PreviousPageButton.IsEnabled = canNavigate && index > 0;
        this.NextPageButton.IsEnabled = canNavigate && index < count - 1;
    }

    private void PageNumber_KeyDown(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Enter) {
            this.GoToPage();
            e.Handled = true;
        }
    }

    private void GoToPage() {
        if (this.ViewModel.IsBusy) {
            return;
        }
        if (!int.TryParse(this.PageNumber.Text, out int pageNumber) || !this.ViewModel.GoToPage(pageNumber)) {
            this.ViewModel.Status = this.ViewModel.PageCount == 0
                ? Loc.T("Pages.GoToEmpty")
                : Loc.F("Pages.GoToRange", this.ViewModel.PageCount);
            return;
        }
        if (this.PagesPane.IsVisible && this.ViewModel.SelectedPage is { } page) {
            this.PageList.ScrollIntoView(page);
        }
        this.UpdatePageNumber();
        this.ViewModel.Status = Loc.F("Pages.Status", pageNumber, this.ViewModel.PageCount);
    }

    private static StringComparer ArchivePathComparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    private void RememberArchive(string path) {
        if (string.IsNullOrWhiteSpace(path)) {
            return;
        }
        this._appSettings.RecentArchives = new[] { path }
            .Concat(this._appSettings.RecentArchives ?? Array.Empty<string>())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(ArchivePathComparer).Take(5).ToArray();
        this.UpdateRecentArchives();
        this.SaveSettingsSafe();
    }

    private void UpdateRecentArchives() {
        string[] paths = this._appSettings.RecentArchives ?? Array.Empty<string>();
        this.RecentArchives.ItemsSource = paths;
        this.RecentPanel.IsVisible = paths.Length != 0;
    }

    private async void RecentArchive_Click(object? sender, RoutedEventArgs e) {
        if (sender is Button { DataContext: string path }
            && await this.PrepareForArchiveChangeAsync()) {
            await this.ViewModel.OpenAsync(path);
        }
    }

    private async void CreateArchive_Click(object? sender, RoutedEventArgs e) {
        if (await this.PrepareForArchiveChangeAsync()) {
            await this.ShowCreateWizardAsync(Array.Empty<string>());
        }
    }

    private void StartZone_DragOver(object? sender, DragEventArgs e) {
        var files = e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>();
        bool valid = !this.ViewModel.IsBusy && !this.ViewModel.HasArchive
            && (IsSingleDjVu(files) || IsImageImport(files) || IsSinglePdf(files));
        e.DragEffects = valid ? DragDropEffects.Copy : DragDropEffects.None;
        this.StartDropZone.Classes.Set("dropTarget", valid);
        e.Handled = true;
    }

    private async void StartZone_Drop(object? sender, DragEventArgs e) {
        e.Handled = true;
        this.StartDropZone.Classes.Remove("dropTarget");
        if (this.ViewModel.IsBusy || this.ViewModel.HasArchive) {
            return;
        }
        IReadOnlyList<IStorageItem> files = e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>();
        if (IsSingleDjVu(files)) {
            await this.ViewModel.OpenAsync(GetLocalPath(files[0]));
        } else if (IsImageImport(files) || IsSinglePdf(files)) {
            await this.ShowCreateWizardAsync(files.Select(GetLocalPath).ToArray());
        } else {
            this.ViewModel.Status = Loc.T("Status.DragHint");
        }
    }

    private static bool IsSingleDjVu(IReadOnlyList<IStorageItem> files) => files.Count == 1
        && files[0] is not IStorageFolder && IsDjVu(GetLocalPath(files[0]));

    private static bool IsDjVu(string path) => Path.GetExtension(path).Equals(".djvu", StringComparison.OrdinalIgnoreCase)
        || Path.GetExtension(path).Equals(".djv", StringComparison.OrdinalIgnoreCase);

    private async void OpenArchive_Click(object? sender, RoutedEventArgs e) {
        await this.OpenArchiveAsync();
    }

    private async Task OpenArchiveAsync() {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = Loc.T("Dialogs.Picker.OpenArchive"),
                AllowMultiple = false,
                FileTypeFilter = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu", "*.djv" } },
                    FilePickerFileTypes.All,
                },
            });
        if (files.Count == 0) {
            return;
        }
        if (!await this.PrepareForArchiveChangeAsync()) {
            return;
        }
        await this.ViewModel.OpenAsync(GetLocalPath(files[0]));
    }

    private async void CreateFromFiles_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<string> sources = await this.PickFilesAsync(Loc.T("Dialogs.Picker.SelectImages"));
        if (sources.Count != 0 && await this.PrepareForArchiveChangeAsync()) {
            await this.ShowCreateWizardAsync(sources);
        }
    }

    private async void CreateFromFolder_Click(object? sender, RoutedEventArgs e) {
        string? folder = await this.PickFolderAsync(Loc.T("Dialogs.Picker.SelectFolder"));
        if (folder != null && await this.PrepareForArchiveChangeAsync()) {
            await this.ShowCreateWizardAsync(new[] { folder });
        }
    }

    private async Task ShowCreateWizardAsync(IReadOnlyList<string> initialSources) {
        CreateArchiveResult? result = await new CreateArchiveWindow(initialSources, this._appSettings, this.ViewModel, this._dependencies)
            .ShowDialog<CreateArchiveResult?>(this);
        this.SaveSettingsSafe();
        if (result == null) {
            return;
        }
        using (result) {
            string? pdf = result.Sources.FirstOrDefault(IsPdf);
            if (pdf != null && result.Sources.Count + result.LogicalSources.Count != 1) {
                this.ViewModel.Status = Loc.T("Status.PdfSingle");
                return;
            }
            bool created;
            if (pdf != null) {
                ArchiveCreationSettings pdfSettings = result.Settings with {
                    Dpi = result.Settings.Dpi > 0
                        ? result.Settings.Dpi
                        : (this._appSettings.PdfDpi > 0 ? this._appSettings.PdfDpi : 300),
                };
                created = await this.ViewModel.CreateFromPdfAsync(
                    pdf,
                    result.OutputPath,
                    pdfSettings,
                    allowOverwrite: result.AllowOverwrite || result.ApprovedOverwritePaths.Count != 0,
                    renderOptions: this.CreatePdfRenderOptions(
                        pdfSettings.Dpi,
                        result.ImportPdfMetadata,
                        result.OcrOnImport));
                if (created) {
                    this._appSettings.PdfDpi = pdfSettings.Dpi;
                    this._appSettings.PdfImportMetadata = result.ImportPdfMetadata;
                    this._appSettings.PdfOcrOnImport = result.OcrOnImport;
                }
            } else {
                created = await this.ViewModel.CreateAsync(
                    result.Sources,
                    result.OutputPath,
                    result.Settings,
                    confirmSkipImage: this.ConfirmSkipImage,
                    logicalSources: result.LogicalSources,
                    allowOverwrite: result.AllowOverwrite,
                    approvedOverwritePaths: result.ApprovedOverwritePaths);
            }
            if (created) {
                this._appSettings.DefaultProfile = result.Settings.ProfileName;
                this._appSettings.CreateDpi = result.Settings.Dpi;
                this._appSettings.IncludeRootFolder = result.Settings.IncludeRootFolder;
                this._appSettings.Recursive = result.Settings.Recursive;
                this._appSettings.PreserveHierarchy = result.Settings.PreserveHierarchy;
                this._appSettings.FolderImportMode = result.Settings.Mode;
                this._appSettings.LastOutputDirectory = result.Settings.Mode == ImportMode.OneDocument
                    ? System.IO.Path.GetDirectoryName(result.OutputPath)
                    : result.OutputPath;
                this.ViewModel.ApplySettings(this._appSettings);
                this.SaveSettingsSafe();
            }
        }
    }

    private bool ConfirmSkipImage(string path, CancellationToken cancellationToken) {
        return Dispatcher.UIThread.InvokeAsync(async () => {
            cancellationToken.ThrowIfCancellationRequested();
            var dialog = new ConfirmWindow(
                Loc.T("Dialogs.SkipImage.Title"),
                Loc.F("Dialogs.SkipImage.Message", path),
                yesText: Loc.T("Dialogs.SkipImage.Yes"),
                cancelText: Loc.T("Dialogs.SkipImage.Cancel"));
            using CancellationTokenRegistration registration = cancellationToken.Register(() =>
                Dispatcher.UIThread.Post(() => {
                    if (dialog.IsVisible) {
                        dialog.Close(false);
                    }
                }));
            return await dialog.ShowDialog<bool>(this);
        }).GetAwaiter().GetResult();
    }

    private async void AddFiles_Click(object? sender, RoutedEventArgs e) {
        await this.AddFilesToAsync(this.SelectedTargetFolder());
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e) {
        await this.AddFolderToAsync(this.SelectedTargetFolder());
    }

    private async void Extract_Click(object? sender, RoutedEventArgs e) {
        await this.RunExtractAsync(this.GetTreeSelection());
    }

    private async void Scan_Click(object? sender, RoutedEventArgs e) {
        var window = new ScanWindow(this.ViewModel, this._appSettings, this._dependencies);
        await window.ShowDialog(this);
        window.ViewModel.SaveSettings(this._appSettings);
        this.SaveSettingsSafe();
    }

    private void CancelOperation_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.CancelOperation();
    }

    private async void Settings_Click(object? sender, RoutedEventArgs e) {
        string previousLanguage = this._appSettings.Language;
        PrintSettings printSettingsBefore = this._dependencies.PrintSettingsStore.Load();
        bool saved = await new SettingsWindow(this._appSettings, this._dependencies).ShowDialog<bool>(this);
        if (saved) {
            App.ApplyTheme(this._appSettings.Theme);
            if (!string.Equals(previousLanguage, this._appSettings.Language, StringComparison.OrdinalIgnoreCase)) {
                LocalizationManager.SetLanguage(this._appSettings.Language);
            }
            this.ViewModel.ApplySettings(this._appSettings);
            this.SaveSettingsSafe();
            PrintSettings printSettingsAfter = this._dependencies.PrintSettingsStore.Load();
            if (!printSettingsBefore.ContentEquals(printSettingsAfter)) {
                await this.RestartPrintWatcherAsync();
            }
        } else {
            this._appSettings.Language = previousLanguage;
        }
    }

    private void SaveSettingsSafe() {
        try {
            this._dependencies.SettingsStore.Save(this._appSettings);
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.SettingsSaveFailed", exception.Message);
        }
    }

    private async void Test_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.TestAsync();
    }

    private async void Refresh_Click(object? sender, RoutedEventArgs e) {
        if (await this.PrepareForArchiveChangeAsync()) {
            await this.ViewModel.RefreshAsync();
        }
    }

    private async void Diagnostics_Click(object? sender, RoutedEventArgs e) {
        string text;
        try {
            EnvironmentReport report = DjVuEnvironment.Probe();
            string tessdata;
            try {
                tessdata = TesseractOcrEngine.ResolveTessdata(this._appSettings.OcrTessdataPath);
            } catch (DirectoryNotFoundException exception) {
                tessdata = exception.Message;
            }
            string tools = string.Join(Environment.NewLine,
                report.Tools.Select(tool => $"{tool.Name}: {tool.Path ?? Loc.T("Dialogs.Diagnostics.ToolMissing")}"));
            text = $"{Loc.T("AppTitle")}: {ProductVersion.Current}\n"
                + Loc.F("Dialogs.Diagnostics.Lib", report.IsDjVuLibreAvailable ? report.DjVuLibreVersion ?? Loc.T("Dialogs.Diagnostics.Available") : Loc.T("Dialogs.Diagnostics.NotFound")) + "\n"
                + Loc.F("Dialogs.Diagnostics.Shim", report.IsShimAvailable ? Loc.F("Dialogs.Diagnostics.ShimFound", report.ShimAbiVersion) : Loc.T("Dialogs.Diagnostics.ShimMissing")) + "\n"
                + Loc.F("Dialogs.Diagnostics.OcrModels", tessdata) + "\n\n" + tools + "\n\n"
                + Loc.T("Dialogs.Diagnostics.Hint");
        } catch (Exception exception) {
            text = Loc.F("Dialogs.Diagnostics.Failed", exception.Message);
        }
        var close = new Button { Content = Loc.T("Common.Close"), IsDefault = true, IsCancel = true };
        var panel = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Bottom);
        close.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(close);
        panel.Children.Add(new ScrollViewer {
            Content = new SelectableTextBlock { Text = text, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
        });
        var dialog = new Window {
            Title = Loc.T("Dialogs.Diagnostics.Title"), Width = 620, Height = 410, MinWidth = 360, MinHeight = 250,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel,
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private async void About_Click(object? sender, RoutedEventArgs e) {
        var close = new Button { Content = Loc.T("Common.Close"), IsDefault = true, IsCancel = true };
        var panel = new DockPanel { Margin = new Thickness(16), LastChildFill = true };
        DockPanel.SetDock(close, Dock.Bottom);
        close.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right;
        close.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(close);
        panel.Children.Add(new SelectableTextBlock {
            Text = Loc.T("AppTitle") + "\n" + Loc.F("Version", ProductVersion.Current),
            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
        });
        var dialog = new Window {
            Title = Loc.T("Menu.About"), Width = 380, SizeToContent = SizeToContent.Height,
            MinWidth = 300, WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel,
        };
        close.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
    }

    private async void Save_Click(object? sender, RoutedEventArgs e) {
        await this.ViewModel.SaveAsync();
    }

    private async void SaveAs_Click(object? sender, RoutedEventArgs e) {
        await this.SaveAsAsync();
    }

    private async void Undo_Click(object? sender, RoutedEventArgs e) {
        await this.UndoAsync();
    }

    private async void Redo_Click(object? sender, RoutedEventArgs e) {
        await this.RedoAsync();
    }

    private void Find_Click(object? sender, RoutedEventArgs e) {
        this.FocusSearch();
    }

    private async void FindText_Click(object? sender, RoutedEventArgs e) {
        await this.RunTextSearchAsync(this.ViewModel.SelectedNode);
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }

    private void ClearSearch_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.ClearSearch();
    }

    private void ClearJournal_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.ClearJournal();
    }

    private void ToggleQueuePause_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.ToggleQueuePause();
    }

    private void RetryFailedJobs_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.RetryFailedJobs();
    }

    private void RetrySelectedJob_Click(object? sender, RoutedEventArgs e) {
        this.ViewModel.RetryJob(this.ViewModel.SelectedJob);
    }

    private void ToggleSelectedJobPause_Click(object? sender, RoutedEventArgs e) {
        if (sender is Control { DataContext: JobItem job }) {
            this.ViewModel.ToggleJobPause(job);
        } else {
            this.ViewModel.ToggleJobPause(this.ViewModel.SelectedJob);
        }
    }

    private void CancelSelectedJob_Click(object? sender, RoutedEventArgs e) {
        if (sender is Control { DataContext: JobItem job }) {
            this.ViewModel.CancelJob(job);
        } else {
            this.ViewModel.CancelJob(this.ViewModel.SelectedJob);
        }
    }

    private async void OpenJobResult_Click(object? sender, RoutedEventArgs e) {
        string? path = this.ViewModel.SelectedJob?.OutputPath;
        if (string.IsNullOrWhiteSpace(path)) {
            return;
        }
        try {
            if (Directory.Exists(path)) {
                Process.Start(new ProcessStartInfo {
                    FileName = path,
                    UseShellExecute = true,
                });
            } else if (File.Exists(path)) {
                Process.Start(new ProcessStartInfo {
                    FileName = path,
                    UseShellExecute = true,
                });
            }
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.Error", exception.Message);
        }
        await Task.CompletedTask;
    }

    private async void ExportJobsReport_Click(object? sender, RoutedEventArgs e) {
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Jobs.ExportReport"),
                SuggestedFileName = "jobs-report.txt",
                DefaultExtension = "txt",
                FileTypeChoices = new[] {
                    new FilePickerFileType("Text") { Patterns = new[] { "*.txt" } },
                },
            });
        if (file == null) {
            return;
        }
        try {
            File.WriteAllText(file.Path.LocalPath, this.ViewModel.BuildJobsReport());
            this.ViewModel.Status = Loc.F("Status.Saved", file.Path.LocalPath);
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.Error", exception.Message);
        }
    }

    private async void CliCommand_Click(object? sender, RoutedEventArgs e) {
        await this.ShowCliCommandAsync(this.ViewModel.SelectedNode);
    }

    private async void CopyCliNode_Click(object? sender, RoutedEventArgs e) {
        await this.ShowCliCommandAsync(this.CurrentContextNode() ?? this.ViewModel.SelectedNode);
    }

    private async Task ShowCliCommandAsync(ArchiveNodeViewModel? node) {
        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Cli.Kind.None");
            return;
        }
        if (this.ViewModel.IsDirty && !await this.ViewModel.SaveAsync()) {
            return;
        }
        var window = new CliCommandWindow(
            this.ViewModel.ArchivePath,
            node?.Path,
            node?.IsFolder == true,
            this._appSettings);
        await window.ShowDialog(this);
    }

    private void OpenJobs_Click(object? sender, RoutedEventArgs e) {
        if (this._jobsWindow != null) {
            this._jobsWindow.Activate();
            return;
        }
        var window = new JobsWindow(this.ViewModel);
        this._jobsWindow = window;
        window.Closed += (_, _) => {
            if (ReferenceEquals(this._jobsWindow, window)) {
                this._jobsWindow = null;
            }
        };
        window.Show(this);
    }

    private void DeleteSelectionMenuItem_Click(object? sender, RoutedEventArgs e) {
        _ = this.DeleteSelectionAsync();
    }

    private void ArchiveTree_PointerPressed(object? sender, PointerPressedEventArgs e) {
        if (!e.GetCurrentPoint(this.ArchiveTree).Properties.IsLeftButtonPressed) {
            this._dragCandidate = null;
            this._dragTreeSelection = null;
            return;
        }
        this._dragStart = e.GetPosition(this.ArchiveTree);
        this._dragCandidate = FindNode(e.Source);
        this._dragTreeSelection = this._dragCandidate == null
            ? null
            : this.CaptureTreeNodeSelection(this._dragCandidate);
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
        IReadOnlyList<string> paths = this._dragTreeSelection
            ?? this.GetDraggedTreeNodePaths(source);
        this._dragging = true;
        try {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(NodePathsFormat, FormatNodePaths(paths)));
            await DragDrop.DoDragDropAsync(
                e,
                data,
                DragDropEffects.Move | DragDropEffects.Copy);
        } finally {
            this._dragging = false;
            this._dragCandidate = null;
            this._dragTreeSelection = null;
            this.ClearDropTarget();
        }
    }

    private void ArchiveTree_PointerReleased(object? sender, PointerReleasedEventArgs e) {
        this._dragCandidate = null;
        this._dragTreeSelection = null;
    }

    private void PageList_PointerPressed(object? sender, PointerPressedEventArgs e) {
        if (!e.GetCurrentPoint(this.PageList).Properties.IsLeftButtonPressed) {
            this._pageDragCandidate = null;
            this._pageDragSelection = null;
            return;
        }
        this._pageDragStart = e.GetPosition(this.PageList);
        this._pageDragCandidate = FindPageItem(e.Source);
        this._pageDragSelection = this._pageDragCandidate == null
            ? null
            : this.CapturePageSelection(this._pageDragCandidate);
    }

    private async void PageList_PointerMoved(object? sender, PointerEventArgs e) {
        if (this._pageDragCandidate == null
            || this._pageDragging
            || !e.GetCurrentPoint(this.PageList).Properties.IsLeftButtonPressed) {
            return;
        }
        Point point = e.GetPosition(this.PageList);
        if (Math.Abs(point.X - this._pageDragStart.X) < 6
            && Math.Abs(point.Y - this._pageDragStart.Y) < 6) {
            return;
        }

        PageItemViewModel source = this._pageDragCandidate;
        IReadOnlyList<string> paths = this._pageDragSelection
            ?? this.GetDraggedPagePaths(source);
        this._pageDragging = true;
        try {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(NodePathsFormat, FormatNodePaths(paths)));
            await DragDrop.DoDragDropAsync(
                e,
                data,
                DragDropEffects.Move | DragDropEffects.Copy);
        } finally {
            this._pageDragging = false;
            this._pageDragCandidate = null;
            this._pageDragSelection = null;
        }
    }

    private void PageList_PointerReleased(object? sender, PointerReleasedEventArgs e) {
        this._pageDragCandidate = null;
        this._pageDragSelection = null;
    }

    private IReadOnlyList<string>? CaptureTreeNodeSelection(ArchiveNodeViewModel source) {
        var paths = new List<string>();
        if (this.ArchiveTree.SelectedItems is System.Collections.IEnumerable selected) {
            foreach (object? item in selected) {
                if (item is ArchiveNodeViewModel node) {
                    paths.Add(node.Path);
                }
            }
        }
        return paths.Count > 1 && paths.Contains(source.Path, StringComparer.Ordinal)
            ? paths
            : null;
    }

    private IReadOnlyList<string>? CapturePageSelection(PageItemViewModel source) {
        var paths = new List<string>();
        if (this.PageList.SelectedItems is System.Collections.IEnumerable selected) {
            foreach (object? item in selected) {
                if (item is PageItemViewModel page) {
                    paths.Add(page.Path);
                }
            }
        }
        return paths.Count > 1 && paths.Contains(source.Path, StringComparer.Ordinal)
            ? paths
            : null;
    }

    private IReadOnlyList<string> GetDraggedTreeNodePaths(ArchiveNodeViewModel source) {
        return this.CaptureTreeNodeSelection(source) ?? new[] { source.Path };
    }

    private IReadOnlyList<string> GetDraggedPagePaths(PageItemViewModel source) {
        return this.CapturePageSelection(source) ?? new[] { source.Path };
    }

    private static string FormatNodePaths(IReadOnlyList<string> paths) => string.Join("\0", paths);

    private static IReadOnlyList<string> ParseNodePaths(string? value) {
        return string.IsNullOrEmpty(value)
            ? Array.Empty<string>()
            : value.Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static PageItemViewModel? FindPageItem(object? source) {
        return source is Visual visual
            ? visual.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault()?.DataContext as PageItemViewModel
            : null;
    }

    private void ArchiveTree_DragOver(object? sender, DragEventArgs e) {
        if (this.ViewModel.IsBusy) {
            e.DragEffects = DragDropEffects.None;
            this.ClearDropTarget();
            return;
        }

        TreeViewItem? targetItem = FindTreeItem(e.Source);
        ArchiveNodeViewModel? target = targetItem?.DataContext as ArchiveNodeViewModel;
        bool internalDrag = e.DataTransfer.Contains(NodePathsFormat);
        var files = e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>();
        bool externalFiles = IsImageImport(files) || IsSinglePdf(files);
        DragDropEffects effects = DragDropEffects.None;
        if (internalDrag) {
            IReadOnlyList<string> sourcePaths = ParseNodePaths(e.DataTransfer.TryGetValue(NodePathsFormat));
            bool valid = sourcePaths.Count != 0
                && (target == null
                    || !sourcePaths.Any(sourcePath =>
                        string.Equals(target.Path, sourcePath, StringComparison.Ordinal)
                        || target.Path.StartsWith(sourcePath + "/", StringComparison.Ordinal)));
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

        this._dropDestination = externalFiles ? FormatDestination(TargetFolder(target)) : null;
        this.UpdateDestination();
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
        this._dropDestination = null;
        this.UpdateDestination();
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
        if (e.DataTransfer.TryGetValue(NodePathsFormat) is string nodeData) {
            IReadOnlyList<string> sourcePaths = ParseNodePaths(nodeData);
            if (sourcePaths.Count == 0 || this.ViewModel.IsBusy) {
                return;
            }
            if (target != null
                && sourcePaths.Any(sourcePath =>
                    string.Equals(target.Path, sourcePath, StringComparison.Ordinal)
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
            if ((beforePath == null || !sourcePaths.Contains(beforePath, StringComparer.Ordinal))
                && (afterPath == null || !sourcePaths.Contains(afterPath, StringComparer.Ordinal))) {
                if (await this.ViewModel.MoveManyAsync(sourcePaths, destination, beforePath, afterPath)) {
                    this.RevealTreeNode(this.ViewModel.SelectedNode?.Path);
                }
            }
            return;
        }

        IReadOnlyList<IStorageItem> files = e.DataTransfer.TryGetFiles() ?? Array.Empty<IStorageItem>();
        if (this.ViewModel.IsBusy || !this.ViewModel.HasArchive) {
            return;
        }
        string? folder = TargetFolder(target);
        if (IsSinglePdf(files)) {
            await this.ViewModel.AddPdfAsync(
                GetLocalPath(files[0]),
                folder,
                this.CreatePdfRenderOptions(
                    this._appSettings.PdfDpi,
                    this._appSettings.PdfImportMetadata,
                    this._appSettings.PdfOcrOnImport));
        } else if (IsImageImport(files)) {
            await this.ViewModel.AddToFolderAsync(files.Select(GetLocalPath).ToArray(), folder);
        }
    }

    private static bool IsImageImport(IReadOnlyList<IStorageItem> files) => files.Count != 0
        && files.All(item => item is IStorageFolder || IsSupportedImage(GetLocalPath(item)));

    private static bool IsSinglePdf(IReadOnlyList<IStorageItem> files) => files.Count == 1
        && files[0] is not IStorageFolder && IsPdf(GetLocalPath(files[0]));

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
                if (!this.IsTreeNodeSelected(node)) {
                    this.ArchiveTree.UnselectAll();
                    this.ArchiveTree.SelectedItem = node;
                }
                item.IsSelected = true;
            }
        }
    }

    private bool IsTreeNodeSelected(ArchiveNodeViewModel node) {
        if (ReferenceEquals(this.ArchiveTree.SelectedItem, node)) {
            return true;
        }
        if (this.ArchiveTree.SelectedItems is System.Collections.IEnumerable selected) {
            foreach (object? item in selected) {
                if (ReferenceEquals(item, node)) {
                    return true;
                }
            }
        }
        return false;
    }

    private IReadOnlyList<ArchiveNodeViewModel> GetTreeSelection(ArchiveNodeViewModel? fallback = null) {
        var selected = new List<ArchiveNodeViewModel>();
        HashSet<ArchiveNodeViewModel>? currentNodes = null;
        if (this.ArchiveTree.SelectedItems is System.Collections.IEnumerable items) {
            foreach (object? item in items) {
                if (item is ArchiveNodeViewModel node
                    && (currentNodes ??= this.GetCurrentTreeNodes()).Contains(node)) {
                    selected.Add(node);
                }
            }
        }
        if (selected.Count == 0) {
            ArchiveNodeViewModel? node = fallback ?? this.ViewModel.SelectedNode;
            if (node != null && (currentNodes ??= this.GetCurrentTreeNodes()).Contains(node)) {
                selected.Add(node);
            }
        }
        return selected
            .GroupBy(node => node.Path, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToArray();
    }

    private IReadOnlyList<ArchiveNodeViewModel> GetContextSelection() {
        ArchiveNodeViewModel? context = this.CurrentContextNode();
        if (context == null) {
            return Array.Empty<ArchiveNodeViewModel>();
        }
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetTreeSelection(context);
        return selection.Any(node => ReferenceEquals(node, context))
            ? selection
            : new[] { context };
    }

    private bool AreCurrentTreeNodes(IReadOnlyList<ArchiveNodeViewModel> nodes) {
        if (nodes.Count == 0) {
            return false;
        }
        HashSet<ArchiveNodeViewModel> currentNodes = this.GetCurrentTreeNodes();
        return nodes.All(currentNodes.Contains);
    }

    private void ArchiveTreeContextMenu_Opening(object? sender, CancelEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        bool hasArchive = this.ViewModel.HasArchive;
        bool hasNode = node != null;
        bool isFolder = node?.IsFolder == true;
        this.NewFolderMenuItem.IsEnabled = hasArchive;
        this.NewRootFolderMenuItem.IsEnabled = hasArchive;
        this.AddFilesHereMenuItem.IsEnabled = hasArchive && (!hasNode || isFolder);
        this.AddFolderHereMenuItem.IsEnabled = hasArchive && (!hasNode || isFolder);
        this.AddPdfHereMenuItem.IsEnabled = hasArchive && (!hasNode || isFolder);
        this.RenameMenuItem.IsEnabled = hasNode;
        this.DeleteMenuItem.IsEnabled = hasNode;
        this.DeleteKeepPagesMenuItem.IsEnabled = isFolder;
        this.ExtractNodeMenuItem.IsEnabled = hasNode;
        this.OcrNodeMenuItem.IsEnabled = hasNode;
        this.ExportTextNodeMenuItem.IsEnabled = hasNode;
        this.ExportPdfNodeMenuItem.IsEnabled = hasNode;
        this.ExportTiffNodeMenuItem.IsEnabled = hasNode;
        this.PrintNodeMenuItem.IsEnabled = hasNode && hasArchive;
        this.CopyCliNodeMenuItem.IsEnabled = hasNode;
    }

    private async void NewFolder_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        string parent = node == null
            ? ""
            : node.IsFolder
                ? node.Path
                : node.Node.Parent?.Path ?? "";
        await this.CreateFolderAsync(parent, node);
    }

    private async void NewRootFolder_Click(object? sender, RoutedEventArgs e) {
        await this.CreateFolderAsync("", null);
    }

    private async Task CreateFolderAsync(string parent, ArchiveNodeViewModel? contextNode) {
        if (!this.ViewModel.HasArchive) {
            return;
        }
        string archivePath = this.ViewModel.ArchivePath;
        TextPromptResult? result = await new TextPromptWindow(
            Loc.T("Dialogs.NewFolder.Title"),
            Loc.T("Dialogs.NewFolder.Prompt"),
            Loc.T("Dialogs.NewFolder.Default")).ShowDialog<TextPromptResult?>(this);
        if (result == null) {
            return;
        }
        if (contextNode != null && !this.IsCurrentTreeNode(contextNode)) {
            return;
        }
        if (!string.Equals(this.ViewModel.ArchivePath, archivePath, StringComparison.Ordinal)) {
            return;
        }
        string path = string.IsNullOrEmpty(parent) ? result.Value : parent + "/" + result.Value;
        if (await this.ViewModel.CreateFolderAsync(path)) {
            this.RevealTreeNode(path);
        }
    }

    private void RevealTreeNode(string? path, int attempt = 0) {
        if (string.IsNullOrEmpty(path)) {
            return;
        }
        Dispatcher.UIThread.Post(() => {
            ArchiveNodeViewModel? node = this.ViewModel.FindNode(path);
            if (node == null) {
                return;
            }
            this.ArchiveTree.UnselectAll();
            this.ArchiveTree.SelectedItem = node;
            TreeViewItem? container = this.ArchiveTree.GetVisualDescendants()
                .OfType<TreeViewItem>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, node));
            if (container != null) {
                container.BringIntoView();
            } else if (attempt < 3) {
                this.RevealTreeNode(path, attempt + 1);
            }
        }, attempt == 0 ? DispatcherPriority.Loaded : DispatcherPriority.Background);
    }

    private async void AddFilesHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            if (this.ViewModel.HasArchive) {
                await this.AddFilesToAsync("");
            }
            return;
        }
        if (!node.IsFolder) {
            return;
        }
        await this.AddFilesToAsync(node.Path, node);
    }

    private async void AddFolderHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            if (this.ViewModel.HasArchive) {
                await this.AddFolderToAsync("");
            }
            return;
        }
        if (!node.IsFolder) {
            return;
        }
        await this.AddFolderToAsync(node.Path, node);
    }

    private async void AddPdf_Click(object? sender, RoutedEventArgs e) {
        await this.AddPdfToAsync(this.SelectedTargetFolder());
    }

    private async void AddPdfHere_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            if (this.ViewModel.HasArchive) {
                await this.AddPdfToAsync("");
            }
            return;
        }
        if (!node.IsFolder) {
            return;
        }
        await this.AddPdfToAsync(node.Path, node);
    }

    private async void Ocr_Click(object? sender, RoutedEventArgs e) {
        await this.RunOcrAsync(this.ViewModel.SelectedNode);
    }

    private async void OcrNode_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        await this.RunOcrAsync(node);
    }

    private async void ExportText_Click(object? sender, RoutedEventArgs e) {
        await this.RunExportTextAsync(this.GetTreeSelection());
    }

    private async void ExportTextNode_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetContextSelection();
        if (selection.Count != 0) {
            await this.RunExportTextAsync(selection);
        }
    }

    private async void ExportPdf_Click(object? sender, RoutedEventArgs e) {
        await this.RunExportPdfAsync(this.GetTreeSelection());
    }

    private async void ExportPdfNode_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetContextSelection();
        if (selection.Count != 0) {
            await this.RunExportPdfAsync(selection);
        }
    }

    private async void ExportTiff_Click(object? sender, RoutedEventArgs e) {
        await this.RunExportTiffAsync(this.GetTreeSelection());
    }

    private async void ExportTiffNode_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetContextSelection();
        if (selection.Count != 0) {
            await this.RunExportTiffAsync(selection);
        }
    }

    private async void Rename_Click(object? sender, RoutedEventArgs e) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        TextPromptResult? result = await new TextPromptWindow(
            Loc.T("Dialogs.Rename.Title"),
            Loc.T("Dialogs.Rename.Prompt"),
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
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetContextSelection();
        if (selection.Count != 0) {
            await this.RunExtractAsync(selection);
        }
    }

    private async Task RunExtractAsync(IReadOnlyList<ArchiveNodeViewModel> targetNodes) {
        try {
            if (!this.ViewModel.HasArchive) {
                this.ViewModel.Status = Loc.T("Status.OpenFirst");
                return;
            }
            if (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes)) {
                return;
            }
            string[] targetPaths = targetNodes.Select(node => node.Path).ToArray();
            ExtractDialogResult? options = await new ExtractOptionsWindow(DescribeScope(targetNodes))
                .ShowDialog<ExtractDialogResult?>(this);
            if (options == null) {
                return;
            }
            string? folder = await this.PickFolderAsync(Loc.T("Dialogs.Picker.ExtractFolder"));
            if (folder == null || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
                return;
            }
            string archivePath = this.ViewModel.ArchivePath;
            bool overwrite = options.Options.Overwrite;
            bool allPages = options.Options.AllPages;
            await this.ViewModel.ExtractAsync(
                folder,
                options.Format,
                options.Options,
                allPages || targetPaths.Length != 1 ? null : targetPaths[0],
                (conflict, cancellationToken) => this.ResolveExtractionConflict(
                    conflict,
                    cancellationToken,
                    archivePath,
                    overwrite),
                allPages || targetPaths.Length <= 1 ? null : targetPaths);
        } catch (Exception exception) {
            this.ViewModel.Status = Loc.F("Status.Error", exception.Message);
        }
    }

    private ExtractionConflictResolution ResolveExtractionConflict(
        ExtractionConflict conflict,
        CancellationToken cancellationToken,
        string archivePath,
        bool overwrite) {

        return Dispatcher.UIThread.InvokeAsync(async () => {
            cancellationToken.ThrowIfCancellationRequested();
            string directory = Path.GetDirectoryName(conflict.RelativeOutputPath)?
                .Replace('\\', '/') ?? "";
            string initial = Path.GetFileName(conflict.RelativeOutputPath);
            string originalExtension = Path.GetExtension(initial);
            string fullDirectory = Path.GetDirectoryName(conflict.FullOutputPath) ?? "";
            string message = conflict.IsSourceArchive
                ? Loc.F("Dialogs.Conflict.SourceMessage", conflict.FullOutputPath)
                : Loc.F("Dialogs.Conflict.ExistsMessage", conflict.FullOutputPath);
            var dialog = new ExtractionConflictWindow(
                conflict.IsSourceArchive ? Loc.T("Dialogs.Conflict.SourceArchive") : Loc.T("Dialogs.Conflict.Exists"),
                message,
                initial,
                allowOverwrite: !conflict.IsSourceArchive,
                value => ValidateExtractionFileName(
                    value,
                    originalExtension,
                    fullDirectory,
                    archivePath,
                    overwrite));
            using CancellationTokenRegistration registration = cancellationToken.Register(() =>
                Dispatcher.UIThread.Post(() => {
                    if (dialog.IsVisible) {
                        dialog.Close(new ExtractionConflictDialogResult(
                            ExtractionConflictAction.Cancel));
                    }
                }));
            ExtractionConflictDialogResult? result =
                await dialog.ShowDialog<ExtractionConflictDialogResult?>(this);
            if (result == null) {
                return new ExtractionConflictResolution(ExtractionConflictAction.Cancel);
            }
            if (result.Action != ExtractionConflictAction.Rename) {
                return new ExtractionConflictResolution(result.Action);
            }
            string name = NormalizeExtractionFileName(
                result.FileName ?? initial,
                originalExtension);
            string relative = string.IsNullOrEmpty(directory)
                ? name
                : directory + "/" + name;
            return new ExtractionConflictResolution(
                ExtractionConflictAction.Rename,
                relative);
        }).GetAwaiter().GetResult();
    }

    private static string NormalizeExtractionFileName(string value, string originalExtension) {
        return string.IsNullOrEmpty(Path.GetExtension(value))
            && !string.IsNullOrEmpty(originalExtension)
                ? value + originalExtension
                : value;
    }

    private static string? ValidateExtractionFileName(
        string value,
        string originalExtension,
        string directory,
        string archivePath,
        bool overwrite) {

        if (value.IndexOf('/') >= 0 || value.IndexOf('\\') >= 0) {
            return Loc.T("Dialogs.Conflict.OnlyName");
        }
        string candidate = NormalizeExtractionFileName(value, originalExtension);
        string sanitized = ArchivePathSanitizer.SanitizeSegment(candidate);
        if (!string.Equals(sanitized, candidate, StringComparison.Ordinal)) {
            return Loc.T("Dialogs.Conflict.InvalidName");
        }
        string fullPath = Path.GetFullPath(Path.Combine(directory, candidate));
        if (!string.IsNullOrEmpty(archivePath)
            && ArchivePathSanitizer.AreSamePath(fullPath, archivePath)) {
            return Loc.T("Dialogs.Conflict.MatchesArchive");
        }
        if (!overwrite && File.Exists(fullPath)) {
            return Loc.T("Dialogs.Conflict.FileExists");
        }
        return null;
    }

    private async Task RemoveContextNodeAsync(bool keepPages) {
        ArchiveNodeViewModel? node = this.CurrentContextNode();
        if (node == null) {
            return;
        }
        string message = keepPages
            ? Loc.F("Dialogs.DeleteKeep.Message", node.Name)
            : Loc.F("Dialogs.Delete.Message", node.Name);
        bool confirmed = await new ConfirmWindow(Loc.T("Dialogs.Delete.Title"), message)
            .ShowDialog<bool>(this);
        if (confirmed && this.IsCurrentTreeNode(node)) {
            await this.ViewModel.RemoveAsync(node.Path, keepPages);
        }
    }

    private string? SelectedTargetFolder() => TargetFolder(this.ViewModel.SelectedNode);

    private static string? TargetFolder(ArchiveNodeViewModel? node) => node?.IsFolder == true ? node.Path : node?.Node.Parent?.Path;

    private static string FormatDestination(string? path) => string.IsNullOrEmpty(path)
        ? Loc.T("Dialogs.Destination.Root") : Loc.F("Dialogs.Destination.Path", path.Replace("/", " / "));

    private void UpdateDestination() {
        string label = this._dropDestination ?? FormatDestination(this.SelectedTargetFolder());
        this.DestinationText.Text = label;
        ToolTip.SetTip(this.DestinationText, label);
    }

    private static string? DescribeScope(ArchiveNodeViewModel? node) => node switch {
        null => null,
        { IsFolder: true } => Loc.F("Dialogs.Scope.Folder", node.Path, CountPages(node)),
        _ => Loc.F("Dialogs.Scope.Page", node.PageIndex + 1, node.Name),
    };

    private static string? DescribeScope(IReadOnlyList<ArchiveNodeViewModel> nodes) {
        if (nodes.Count == 0) {
            return null;
        }
        if (nodes.Count == 1) {
            return DescribeScope(nodes[0]);
        }
        return Loc.F("Dialogs.Scope.Selection", nodes.Count, CountSelectedPages(nodes));
    }

    private static int CountSelectedPages(IReadOnlyList<ArchiveNodeViewModel> nodes) {
        var pageIndices = new HashSet<int>();
        foreach (ArchiveNodeViewModel node in nodes) {
            CollectPageIndices(node.Node, pageIndices);
        }
        return pageIndices.Count;
    }

    private static void CollectPageIndices(ArchiveNode node, ISet<int> pageIndices) {
        switch (node) {
            case ArchivePage page:
                pageIndices.Add(page.PageIndex);
                break;
            case ArchiveFolder folder:
                foreach (ArchiveNode child in folder.Children) {
                    CollectPageIndices(child, pageIndices);
                }
                break;
        }
    }

    private static int CountPages(ArchiveNodeViewModel node) => node.Node switch {
        ArchiveFolder folder => CountFolderPages(folder),
        _ => 1,
    };

    private static int CountFolderPages(ArchiveFolder folder) => folder.Children.Sum(
        child => child is ArchiveFolder nested ? CountFolderPages(nested) : 1);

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

    private HashSet<ArchiveNodeViewModel> GetCurrentTreeNodes() {
        var result = new HashSet<ArchiveNodeViewModel>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<ArchiveNodeViewModel>(this.ViewModel.Nodes);
        while (pending.Count != 0) {
            ArchiveNodeViewModel node = pending.Pop();
            if (!result.Add(node)) {
                continue;
            }
            foreach (ArchiveNodeViewModel child in node.Children) {
                pending.Push(child);
            }
        }
        return result;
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
        IReadOnlyList<string> sources = await this.PickFilesAsync(Loc.F("Dialogs.Picker.AddImagesTitle", FormatDestination(folderPath)));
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
        string? folder = await this.PickFolderAsync(Loc.F("Dialogs.Picker.AddFolderTitle", FormatDestination(folderPath)));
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
        string? pdf = await this.PickPdfAsync(Loc.F("Dialogs.Picker.AddPdfTitle", FormatDestination(folderPath)));
        if (pdf != null
            && (contextNode == null || this.IsCurrentTreeNode(contextNode))) {
            await this.ViewModel.AddPdfAsync(
                pdf,
                folderPath,
                this.CreatePdfRenderOptions(
                    this._appSettings.PdfDpi,
                    this._appSettings.PdfImportMetadata,
                    this._appSettings.PdfOcrOnImport));
        }
    }

    private static string? MetadataOverride(string value, string? current) {
        return string.Equals(value, current?.Trim() ?? "", StringComparison.Ordinal)
            ? null
            : value;
    }

    private PdfRenderOptions CreatePdfRenderOptions(int dpi, bool importMetadata, bool runOcr) {
        return new PdfRenderOptions {
            Dpi = dpi > 0 ? dpi : (this._appSettings.PdfDpi > 0 ? this._appSettings.PdfDpi : 300),
            ImportMetadata = importMetadata,
            Ocr = runOcr,
            OcrLanguage = string.IsNullOrWhiteSpace(this._appSettings.OcrLanguage)
                ? "rus+eng"
                : this._appSettings.OcrLanguage,
            OcrTessdataPath = this._appSettings.OcrTessdataPath,
            OcrMinConfidence = this._appSettings.OcrMinConfidence,
            OcrReplaceExisting = false,
        };
    }

    private async Task RunOcrAsync(ArchiveNodeViewModel? targetNode) {

        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNode != null && !this.IsCurrentTreeNode(targetNode)) {
            return;
        }
        OcrDialogResult? result = await new OcrWindow(this._appSettings, DescribeScope(targetNode))
            .ShowDialog<OcrDialogResult?>(this);
        if (result == null
            || (targetNode != null && !this.IsCurrentTreeNode(targetNode))) {
            return;
        }
        string? effectivePath = result.AllPages ? null : targetNode?.Path;
        var options = new OcrOptions {
            Language = result.Language,
            TessdataPath = result.TessdataPath,
            ReplaceExisting = result.ReplaceExisting,
            MinConfidence = result.MinConfidence,
            NodePath = effectivePath,
        };
        bool success = await this.ViewModel.OcrAsync(options, effectivePath);
        if (success) {
            this._appSettings.OcrLanguage = result.Language;
            this._appSettings.OcrTessdataPath = result.TessdataPath;
            this._appSettings.OcrReplaceExisting = result.ReplaceExisting;
            this._appSettings.OcrMinConfidence = result.MinConfidence;
            this.SaveSettingsSafe();
        }
    }

    private async Task RunTextSearchAsync(ArchiveNodeViewModel? targetNode) {
        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNode != null && !this.IsCurrentTreeNode(targetNode)) {
            return;
        }
        string archivePath = this.ViewModel.ArchivePath;
        TextSearchMatch? match = await new TextSearchWindow(
            archivePath,
            targetNode?.Path,
            DescribeScope(targetNode),
            (query, options, cancellationToken) => this.ViewModel.SearchTextAsync(
                query,
                options,
                cancellationToken,
                archivePath)).ShowDialog<TextSearchMatch?>(this);
        if (match == null
            || !string.Equals(this.ViewModel.ArchivePath, archivePath, StringComparison.Ordinal)) {
            return;
        }
        this.ViewModel.GoToPage(match.PageIndex + 1);
        if (!string.IsNullOrEmpty(match.PagePath)) {
            this.RevealTreeNode(match.PagePath);
        }
    }

    private async Task RunExportTextAsync(IReadOnlyList<ArchiveNodeViewModel> targetNodes) {
        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes)) {
            return;
        }
        string[] targetPaths = targetNodes.Select(node => node.Path).ToArray();
        ExportTextDialogResult? result = await new ExportTextWindow(DescribeScope(targetNodes))
            .ShowDialog<ExportTextDialogResult?>(this);
        if (result == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.ExportText"),
                SuggestedFileName = "export.txt",
                DefaultExtension = "txt",
                FileTypeChoices = new[] {
                    new FilePickerFileType("Text") { Patterns = new[] { "*.txt" } },
                },
            });
        if (file == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        await this.ViewModel.ExportTextAsync(
            file.Path.LocalPath,
            result.AllPages || targetPaths.Length != 1 ? null : targetPaths[0],
            result.IncludePageHeaders,
            result.AllPages || targetPaths.Length <= 1 ? null : targetPaths);
    }

    private async void Print_Click(object? sender, RoutedEventArgs e) {
        if (this._selectionScope == SelectionScope.Pages
            && this.PageList.SelectedItems is System.Collections.IEnumerable selectedPages) {
            var indices = new HashSet<int>();
            foreach (object? item in selectedPages) {
                if (item is PageItemViewModel page) {
                    indices.Add(page.PageIndex);
                }
            }
            if (indices.Count != 0) {
                await this.ShowPrintDialogAsync(
                    indices.OrderBy(index => index).ToArray(),
                    PrintInitialScope.SelectedPages);
                return;
            }
        }
        await this.RunPrintAsync(this.GetTreeSelection());
    }

    private async void PrintNode_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<ArchiveNodeViewModel> selection = this.GetContextSelection();
        if (selection.Count != 0) {
            await this.RunPrintAsync(selection);
        }
    }

    private async void PrintSelectedPages_Click(object? sender, RoutedEventArgs e) {
        var indices = new HashSet<int>();
        if (this.PageList.SelectedItems is System.Collections.IEnumerable selectedPages) {
            foreach (object? item in selectedPages) {
                if (item is PageItemViewModel page) {
                    indices.Add(page.PageIndex);
                }
            }
        }
        if (indices.Count == 0 && this.ViewModel.SelectedPage is { } current) {
            indices.Add(current.PageIndex);
        }
        if (indices.Count == 0 || !this.ViewModel.HasArchive) {
            return;
        }
        await this.ShowPrintDialogAsync(
            indices.OrderBy(index => index).ToArray(),
            PrintInitialScope.SelectedPages);
    }

    private async Task RunPrintAsync(IReadOnlyList<ArchiveNodeViewModel> targetNodes) {
        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes)) {
            return;
        }
        var indices = new HashSet<int>();
        foreach (ArchiveNodeViewModel node in targetNodes) {
            CollectPageIndices(node.Node, indices);
        }
        if (indices.Count != 0) {
            await this.ShowPrintDialogAsync(
                indices.OrderBy(index => index).ToArray(),
                PrintInitialScope.SelectedPages);
            return;
        }
        await this.ShowPrintDialogAsync(null, PrintInitialScope.All);
    }

    private async Task ShowPrintDialogAsync(
        IReadOnlyList<int>? selectedPageIndices,
        PrintInitialScope initialScope) {

        if (!this.ViewModel.HasArchive) {
            return;
        }
        if (!await this.ViewModel.SavePendingForPrintAsync()) {
            return;
        }
        if (!this.ViewModel.HasArchive) {
            return;
        }
        string archivePath = this.ViewModel.ArchivePath;
        int? currentPageIndex = this.ViewModel.SelectedPage?.PageIndex;
        var request = new PrintDialogRequest(
            archivePath,
            this.ViewModel.PageCount,
            currentPageIndex,
            selectedPageIndices,
            initialScope);
        PrintDialogResult? result = await new PrintWindow(this.ViewModel, request)
            .ShowDialog<PrintDialogResult?>(this);
        if (result == null || !this.ViewModel.HasArchive) {
            return;
        }
        if (!string.Equals(this.ViewModel.ArchivePath, archivePath, StringComparison.OrdinalIgnoreCase)) {
            return;
        }
        await this.ViewModel.PrintAsync(new ArchivePrintRequest {
            ArchivePath = archivePath,
            PageIndices = result.PageIndices,
            PrinterName = result.PrinterName,
            Paper = result.Paper,
            Orientation = result.Orientation,
            PagesPerSheet = result.PagesPerSheet,
            Copies = result.Copies,
        });
    }

    private async Task RunExportPdfAsync(IReadOnlyList<ArchiveNodeViewModel> targetNodes) {

        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes)) {
            return;
        }
        string[] targetPaths = targetNodes.Select(node => node.Path).ToArray();
        ExportPdfDialogResult? result = await new ExportPdfWindow(
            DescribeScope(targetNodes),
            this._appSettings,
            this.ViewModel.ArchiveMetadata)
            .ShowDialog<ExportPdfDialogResult?>(this);
        if (result == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        this._appSettings.PdfExportCompression = result.Compression == PdfImageCompression.Jpeg
            ? "jpeg"
            : "lossless";
        this._appSettings.PdfExportJpegQuality = result.JpegQuality;
        this._appSettings.PdfExportRotation = (int)result.Rotation;
        this._appSettings.PdfExportApplyPageRotation = result.ApplyPageRotation;
        this._appSettings.PdfExportOcr = result.Ocr;
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.ExportPdf"),
                SuggestedFileName = "export.pdf",
                DefaultExtension = "pdf",
                FileTypeChoices = new[] {
                    new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } },
                },
            });
        if (file == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        PdfMetadata currentMetadata = PdfMetadata.FromArchiveMetadata(this.ViewModel.ArchiveMetadata);
        string? titleOverride = MetadataOverride(result.Title, currentMetadata.Title);
        string? authorOverride = MetadataOverride(result.Author, currentMetadata.Author);
        string? subjectOverride = MetadataOverride(result.Subject, currentMetadata.Subject);
        string? keywordsOverride = MetadataOverride(result.Keywords, currentMetadata.Keywords);
        bool hasMetadataOverride = titleOverride != null
            || authorOverride != null
            || subjectOverride != null
            || keywordsOverride != null;
        bool allPages = result.AllPages;
        string? nodePath = allPages || targetPaths.Length != 1 ? null : targetPaths[0];
        IReadOnlyList<string>? nodePaths = allPages || targetPaths.Length <= 1 ? null : targetPaths;
        var exportOptions = new PdfExportOptions {
            NodePath = nodePath,
            NodePaths = nodePaths,
            IncludeTextLayer = result.IncludeTextLayer,
            IncludeOutline = result.IncludeOutline,
            ImageCompression = result.Compression,
            JpegQuality = result.JpegQuality,
            Rotation = result.Rotation,
            ApplyPageRotation = result.ApplyPageRotation,
            Metadata = hasMetadataOverride
                ? new PdfMetadata {
                    Title = titleOverride,
                    Author = authorOverride,
                    Subject = subjectOverride,
                    Keywords = keywordsOverride,
                }
                : null,
            Ocr = result.Ocr && result.IncludeTextLayer,
            OcrLanguage = string.IsNullOrWhiteSpace(this._appSettings.OcrLanguage)
                ? "rus+eng"
                : this._appSettings.OcrLanguage,
            OcrTessdataPath = this._appSettings.OcrTessdataPath,
            OcrMinConfidence = this._appSettings.OcrMinConfidence,
            OcrReplaceExisting = false,
        };
        if (await this.ViewModel.ExportPdfAsync(
            file.Path.LocalPath,
            nodePath,
            allPages,
            result.IncludeTextLayer,
            result.IncludeOutline,
            exportOptions,
            nodePaths)) {
            this.SaveSettingsSafe();
        }
    }

    private async Task RunExportTiffAsync(IReadOnlyList<ArchiveNodeViewModel> targetNodes) {

        if (!this.ViewModel.HasArchive) {
            this.ViewModel.Status = Loc.T("Status.OpenFirst");
            return;
        }
        if (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes)) {
            return;
        }
        string[] targetPaths = targetNodes.Select(node => node.Path).ToArray();
        ExportTiffDialogResult? result = await new ExportTiffWindow(DescribeScope(targetNodes))
            .ShowDialog<ExportTiffDialogResult?>(this);
        if (result == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.ExportTiff"),
                SuggestedFileName = "export.tif",
                DefaultExtension = "tif",
                FileTypeChoices = new[] {
                    new FilePickerFileType("TIFF") { Patterns = new[] { "*.tif", "*.tiff" } },
                },
            });
        if (file == null
            || (targetNodes.Count != 0 && !this.AreCurrentTreeNodes(targetNodes))) {
            return;
        }
        await this.ViewModel.ExportTiffAsync(
            file.Path.LocalPath,
            result.AllPages || targetPaths.Length != 1 ? null : targetPaths[0],
            result.AllPages,
            result.AllPages || targetPaths.Length <= 1 ? null : targetPaths);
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
        return !Directory.Exists(path) && string.Equals(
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
                    new FilePickerFileType(Loc.T("Dialogs.Picker.ImageFilter")) { Patterns = new[] { "*.tif", "*.tiff", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif" } },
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
                Title = Loc.T("Dialogs.Picker.SaveDjVu"),
                SuggestedFileName = "archive.djvu",
                DefaultExtension = "djvu",
                FileTypeChoices = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu" } },
                },
            });
        return file == null ? null : GetLocalPath(file);
    }

    private async Task<string?> PickSaveAsArchiveAsync() {
        string suggested = string.IsNullOrWhiteSpace(this.ViewModel.ArchivePath)
            ? "archive.djvu"
            : Path.GetFileName(this.ViewModel.ArchivePath);
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.SaveAsDjVu"),
                SuggestedFileName = suggested,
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
