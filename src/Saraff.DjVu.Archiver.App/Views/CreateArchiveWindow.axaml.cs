using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed class CreateArchiveResult : IDisposable {

    private readonly ScanSourceStager? _scanStager;

    public CreateArchiveResult(
        IReadOnlyList<string> sources,
        string outputPath,
        ArchiveCreationSettings settings,
        ScanSourceStager? scanStager = null,
        IReadOnlyList<ImportSource>? logicalSources = null,
        bool allowOverwrite = false,
        IReadOnlyCollection<string>? approvedOverwritePaths = null,
        bool importPdfMetadata = true,
        bool ocrOnImport = false) {

        this.Sources = sources;
        this.OutputPath = outputPath;
        this.Settings = settings;
        this._scanStager = scanStager;
        this.LogicalSources = logicalSources ?? Array.Empty<ImportSource>();
        this.AllowOverwrite = allowOverwrite;
        this.ApprovedOverwritePaths = approvedOverwritePaths ?? Array.Empty<string>();
        this.ImportPdfMetadata = importPdfMetadata;
        this.OcrOnImport = ocrOnImport;
    }

    public bool AllowOverwrite { get; }

    public IReadOnlyCollection<string> ApprovedOverwritePaths { get; }

    public bool ImportPdfMetadata { get; }

    public bool OcrOnImport { get; }

    public IReadOnlyList<string> Sources { get; }

    public IReadOnlyList<ImportSource> LogicalSources { get; }

    public string OutputPath { get; }

    public ArchiveCreationSettings Settings { get; }

    public void Dispose() {
        this._scanStager?.Dispose();
    }
}

public partial class CreateArchiveWindow : Window {

    private readonly ObservableCollection<CreateArchiveSource> _sources = new();
    private readonly AppSettings _appSettings;
    private readonly MainWindowViewModel _mainViewModel;
    private readonly AppDependencies _dependencies;
    private readonly AppWindowComposition? _defaultComposition;
    private readonly ScanSourceStager _scanStager = new();
    private bool _stagerTransferred;
    private bool _initializing = true;
    private string? _lastSuggestedOutput;

    public CreateArchiveWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private CreateArchiveWindow(AppWindowComposition composition)
        : this(
            null,
            composition.Dependencies.Settings,
            composition.ViewModel,
            composition.Dependencies) {
        this._defaultComposition = composition;
        this.Closed += (_, _) => this._defaultComposition?.Dispose();
    }

    public CreateArchiveWindow(
        IReadOnlyList<string>? initialSources,
        AppSettings appSettings,
        MainWindowViewModel mainViewModel,
        AppDependencies dependencies) {

        this.InitializeComponent();
        this._appSettings = appSettings;
        this._mainViewModel = mainViewModel;
        this._dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        this.SourcesList.ItemsSource = this._sources;
        this.ProfileBox.ItemsSource = this._dependencies.ProfileStore.All;
        this.ProfileBox.SelectedItem = this._dependencies.ProfileStore.All.FirstOrDefault(
            profile => string.Equals(profile.Name, appSettings.DefaultProfile, StringComparison.OrdinalIgnoreCase))
            ?? this._dependencies.ProfileStore.Get("auto");
        this.AutoDpi.IsChecked = appSettings.CreateDpi <= 0;
        this.DpiBox.Text = (appSettings.CreateDpi > 0 ? appSettings.CreateDpi : 300).ToString();
        this.IncludeRootFolder.IsChecked = appSettings.IncludeRootFolder;
        this.Recursive.IsChecked = appSettings.Recursive;
        this.PreserveHierarchy.IsChecked = appSettings.PreserveHierarchy;
        this.ImportPdfMetadataBox.IsChecked = appSettings.PdfImportMetadata;
        this.OcrOnImportBox.IsChecked = appSettings.PdfOcrOnImport;
        this.SelectImportMode(appSettings.FolderImportMode);
        if (initialSources != null) {
            foreach (string source in initialSources) {
                this.AddSource(source);
            }
        }
        string? firstSource = initialSources?.FirstOrDefault(source =>
            File.Exists(source) || Directory.Exists(source));
        if (firstSource != null) {
            this.OutputBox.Text = appSettings.FolderImportMode == ImportMode.OneDocument
                ? ArchivePathSuggestions.Suggest(firstSource)
                : ArchivePathSuggestions.SuggestDirectory(firstSource);
            this._lastSuggestedOutput = this.OutputBox.Text;
        } else if (!string.IsNullOrWhiteSpace(appSettings.LastOutputDirectory)
            && Directory.Exists(appSettings.LastOutputDirectory)) {
            this.OutputBox.Text = appSettings.FolderImportMode == ImportMode.OneDocument
                ? Path.Combine(appSettings.LastOutputDirectory!, "archive.djvu")
                : appSettings.LastOutputDirectory!;
            this._lastSuggestedOutput = this.OutputBox.Text;
        }
        this.Closed += (_, _) => {
            if (!this._stagerTransferred) {
                this._scanStager.Dispose();
            }
        };
        this._initializing = false;
        this.UpdateImportModeUi();
        this.UpdateSourceState();
        this.UpdateProfileDescription();
    }

    protected override void OnOpened(EventArgs e) {
        var screen = this.Screens.ScreenFromWindow(this.Owner as Window ?? this) ?? this.Screens.Primary;
        if (screen != null && screen.WorkingArea.Width > 0 && screen.WorkingArea.Height > 0) {
            var area = screen.WorkingArea;
            double scale = screen.Scaling;
            // WorkingArea includes the frame; Width and Height describe only the client area.
            double borderWidth = Math.Max(0, (this.FrameSize?.Width ?? this.ClientSize.Width) - this.ClientSize.Width);
            double borderHeight = Math.Max(0, (this.FrameSize?.Height ?? this.ClientSize.Height) - this.ClientSize.Height);
            this.Width = Math.Min(this.Width, Math.Max(1, Math.Floor(area.Width / scale - borderWidth)));
            this.Height = Math.Min(this.Height, Math.Max(1, Math.Floor(area.Height / scale - borderHeight)));
            this.MinWidth = Math.Min(420, this.Width);
            this.MinHeight = Math.Min(240, this.Height);

            int rightmost = area.Right - (int)Math.Ceiling((this.Width + borderWidth) * scale);
            int bottommost = area.Bottom - (int)Math.Ceiling((this.Height + borderHeight) * scale);
            this.Position = new PixelPoint(
                Math.Max(area.X, Math.Min(this.Position.X, rightmost)),
                Math.Max(area.Y, Math.Min(this.Position.Y, bottommost)));
        }
        base.OnOpened(e);
    }

    private async void AddFiles_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = Loc.T("Dialogs.Picker.AddFiles"),
                AllowMultiple = true,
                FileTypeFilter = new[] {
                    new FilePickerFileType(Loc.T("Dialogs.Picker.ImageFilter")) {
                        Patterns = new[] { "*.tif", "*.tiff", "*.png", "*.jpg", "*.jpeg", "*.bmp", "*.webp", "*.gif" },
                    },
                    FilePickerFileTypes.All,
                },
            });
        foreach (IStorageFile file in files) {
            this.AddSource(file.Path.LocalPath);
        }
        if (files.Count != 0) {
            this.UpdateSourceState();
        }
    }

    private async void AddPdf_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = Loc.T("Dialogs.Picker.AddPdf"),
                AllowMultiple = false,
                FileTypeFilter = new[] {
                    new FilePickerFileType("PDF") { Patterns = new[] { "*.pdf" } },
                },
            });
        if (files.Count != 0) {
            this.AddSource(files[0].Path.LocalPath);
            this.UpdateSourceState();
        }
    }

    private async void AddFolder_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFolder> folders = await this.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions { Title = Loc.T("Dialogs.Picker.AddFolder"), AllowMultiple = false });
        if (folders.Count != 0) {
            this.AddSource(folders[0].Path.LocalPath);
            this.UpdateSourceState();
        }
    }

    private async void AddScanner_Click(object? sender, RoutedEventArgs e) {
        var window = new ScanWindow(this._mainViewModel, this._appSettings, this._dependencies, captureOnly: true);
        ScanCapture? capture = await window.ShowDialog<ScanCapture?>(this);
        window.ViewModel.SaveSettings(this._appSettings);
        if (capture == null) {
            return;
        }
        try {
            IReadOnlyList<string> staged = this._scanStager.StageFiles(
                capture.Files.Select(file => file.Path));
            string deviceName = window.ViewModel.SelectedDevice?.Name ?? Loc.T("Create.ScannerName");
            this._sources.Add(new CreateArchiveSource(
                CreateArchiveSourceKind.Scanner,
                Loc.F("Create.ScannerSource", deviceName, staged.Count),
                scannedFiles: staged));
            if (string.IsNullOrWhiteSpace(this.OutputBox.Text)) {
                this.OutputBox.Text = this.SuggestScanOutput();
            }
            this.UpdateSourceState();
        } catch (Exception exception) {
            this.ValidationText.Text = Loc.F("Create.ScannerAddedFailed", exception.Message);
        } finally {
            capture.Dispose();
        }
    }

    private string SuggestScanOutput() {
        string? directory = this._appSettings.LastOutputDirectory;
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory)) {
            directory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }
        if (string.IsNullOrWhiteSpace(directory)) {
            directory = Path.GetTempPath();
        }
        return Path.Combine(directory!, "scan.djvu");
    }

    private void RemoveSource_Click(object? sender, RoutedEventArgs e) {
        if (this.SourcesList.SelectedItem is CreateArchiveSource source) {
            this._sources.Remove(source);
            if (source.IsScanner) {
                this._scanStager.RemoveFiles(source.ScannedFiles);
            }
            this.UpdateSourceState();
        }
    }

    private async void BrowseOutput_Click(object? sender, RoutedEventArgs e) {
        if (this.SelectedImportMode != ImportMode.OneDocument) {
            IReadOnlyList<IStorageFolder> folders = await this.StorageProvider.OpenFolderPickerAsync(
                new FolderPickerOpenOptions {
                    Title = Loc.T("Dialogs.Picker.OutputFolder"),
                    AllowMultiple = false,
                });
            if (folders.Count != 0) {
                this.OutputBox.Text = folders[0].Path.LocalPath;
            }
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Dialogs.Picker.SaveDjVu"),
                SuggestedFileName = "archive.djvu",
                DefaultExtension = "djvu",
                FileTypeChoices = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu" } },
                },
            });
        if (file != null) {
            this.OutputBox.Text = file.Path.LocalPath;
        }
    }

    private ImportMode SelectedImportMode {
        get {
            if (this.ImportModeBox.SelectedItem is ComboBoxItem item
                && item.Tag is string tag
                && Enum.TryParse(tag, ignoreCase: true, out ImportMode mode)) {
                return mode;
            }
            return ImportMode.OneDocument;
        }
    }

    private void SelectImportMode(ImportMode mode) {
        this.ImportModeBox.SelectedItem = this.ImportModeBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(
                item.Tag as string,
                mode.ToString(),
                StringComparison.OrdinalIgnoreCase));
        if (this.ImportModeBox.SelectedItem == null) {
            this.ImportModeBox.SelectedIndex = 0;
        }
    }

    private void ImportMode_Changed(object? sender, SelectionChangedEventArgs e) {
        if (this._initializing) {
            return;
        }
        ImportMode mode = this.SelectedImportMode;
        this.UpdateImportModeUi();
        string? folder = this.FindFirstFolderSource();
        if (folder != null) {
            string suggestion = mode == ImportMode.OneDocument
                ? ArchivePathSuggestions.Suggest(folder)
                : ArchivePathSuggestions.SuggestDirectory(folder);
            if (string.IsNullOrWhiteSpace(this.OutputBox.Text)
                || string.Equals(this.OutputBox.Text, this._lastSuggestedOutput, StringComparison.OrdinalIgnoreCase)) {
                this.OutputBox.Text = suggestion;
            }
            this._lastSuggestedOutput = suggestion;
        }
    }

    private void UpdateImportModeUi() {
        ImportMode mode = this.SelectedImportMode;
        bool batch = mode != ImportMode.OneDocument;
        this.OutputLabel.Text = Loc.T(batch ? "Create.OutputFolderHeader" : "Create.OutputFileHeader");
        this.OutputBox.Watermark = Loc.T(batch ? "Create.OutputWatermarkFolder" : "Create.OutputWatermarkFile");
        this.ImportModeDescription.Text = Loc.T(mode switch {
            ImportMode.PerFile => "Create.Description.PerFile",
            ImportMode.Mirror => "Create.Description.Mirror",
            ImportMode.PerFolder => "Create.Description.PerFolder",
            _ => "Create.Description.One",
        });
    }

    private string? FindFirstFolderSource() {
        foreach (CreateArchiveSource source in this._sources) {
            if (source.Kind == CreateArchiveSourceKind.Folder
                && !string.IsNullOrWhiteSpace(source.Path)) {
                return source.Path;
            }
        }
        return this._sources
            .Select(source => source.Path)
            .FirstOrDefault(path => !string.IsNullOrWhiteSpace(path) && Directory.Exists(path));
    }

    private void Profile_Changed(object? sender, SelectionChangedEventArgs e) {
        this.UpdateProfileDescription();
    }

    private void UpdateProfileDescription() {
        if (this.ProfileBox.SelectedItem is CompressionProfile profile) {
            this.ProfileDescription.Text = profile.Description;
        }
    }

    private async void Create_Click(object? sender, RoutedEventArgs e) {
        this.ValidationText.Text = "";
        if (this._sources.Count == 0) {
            this.ValidationText.Text = Loc.T("Create.Validation.NoSources");
            return;
        }
        if (this.HasPdfConflict()) {
            return;
        }
        ImportMode mode = this.SelectedImportMode;
        bool batch = mode != ImportMode.OneDocument;
        if (batch && this._sources.Any(source =>
            source.Kind == CreateArchiveSourceKind.Pdf
            || (!string.IsNullOrWhiteSpace(source.Path) && IsPdf(source.Path!)))) {
            this.ValidationText.Text = Loc.T("Create.Validation.BatchPdf");
            return;
        }
        string output = this.OutputBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(output)) {
            this.ValidationText.Text = Loc.T(batch ? "Create.Validation.OutputFolderRequired" : "Create.Validation.OutputFileRequired");
            return;
        }
        if (!batch) {
            string extension = Path.GetExtension(output);
            if (string.IsNullOrEmpty(extension)) {
                output += ".djvu";
            } else if (!extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".djv", StringComparison.OrdinalIgnoreCase)) {
                this.ValidationText.Text = Loc.T("Create.Validation.Extension");
                return;
            }
        } else {
            string fullOutput;
            try {
                fullOutput = Path.GetFullPath(output);
            } catch (Exception exception) when (
                exception is ArgumentException
                || exception is NotSupportedException
                || exception is PathTooLongException) {
                this.ValidationText.Text = Loc.T("Create.Validation.BadOutputFolder");
                return;
            }
            if (File.Exists(fullOutput)) {
                this.ValidationText.Text = Loc.T("Create.Validation.OutputIsFile");
                return;
            }
            output = fullOutput;
        }
        int dpi = 0;
        if (this.AutoDpi.IsChecked != true
            && (!int.TryParse(this.DpiBox.Text, out dpi) || dpi < 1 || dpi > 1200)) {
            this.ValidationText.Text = Loc.T("Create.Validation.Dpi");
            this.AdvancedOptions.IsExpanded = true;
            this.DpiBox.Focus();
            return;
        }
        CompressionProfile profile = this.ProfileBox.SelectedItem as CompressionProfile
            ?? this._dependencies.ProfileStore.Get("auto");
        var settings = new ArchiveCreationSettings(
            profile.Name,
            dpi,
            this.IncludeRootFolder.IsChecked == true,
            this.Recursive.IsChecked == true,
            this.PreserveHierarchy.IsChecked == true) {
            Mode = mode,
        };
        var sources = new List<string>();
        var logicalSources = new List<ImportSource>();
        foreach (CreateArchiveSource source in this._sources) {
            if (source.IsScanner) {
                foreach (string file in source.ScannedFiles) {
                    logicalSources.Add(new ImportSource(
                        file,
                        ScanSourceStager.LogicalFolderName + "/" + Path.GetFileName(file)));
                }
            } else if (!string.IsNullOrWhiteSpace(source.Path)) {
                sources.Add(source.Path!);
            }
        }
        bool allowOverwrite = this.Overwrite.IsChecked == true;
        IReadOnlyCollection<string> approvedOverwritePaths = Array.Empty<string>();
        if (batch) {
            var request = new ImportRequest {
                Mode = mode,
                IncludeRootFolder = settings.IncludeRootFolder,
                Recursive = settings.Recursive,
                PreserveHierarchy = settings.PreserveHierarchy,
            };
            foreach (string source in sources) {
                request.Sources.Add(source);
            }
            foreach (ImportSource source in logicalSources) {
                request.LogicalSources.Add(source);
            }
            ImportBatchPlan plan;
            List<string> existingPaths;
            try {
                plan = ImportPlanner.CreateBatch(request);
                existingPaths = plan.Documents
                    .Select(document => plan.ResolveOutputPath(output, document))
                    .Where(File.Exists)
                    .ToList();
            } catch (Exception exception) when (
                exception is ImportPlanException
                || exception is ArgumentException
                || exception is IOException
                || exception is UnauthorizedAccessException) {
                this.ValidationText.Text = Loc.F("Create.Validation.PlanFailed", exception.Message);
                return;
            }
            if (existingPaths.Count != 0 && !allowOverwrite) {
                bool overwrite = await new ConfirmWindow(
                    Loc.T("Dialogs.Overwrite.Title"),
                    Loc.F("Dialogs.Overwrite.Message", existingPaths[0]))
                    .ShowDialog<bool>(this);
                if (!overwrite) {
                    return;
                }
                approvedOverwritePaths = existingPaths;
            }
        } else if (File.Exists(output) && !allowOverwrite) {
            bool overwrite = await new ConfirmWindow(
                Loc.T("Dialogs.Overwrite.Title"),
                Loc.F("Dialogs.Overwrite.Message", output))
                .ShowDialog<bool>(this);
            if (!overwrite) {
                return;
            }
            allowOverwrite = true;
        }
        var result = new CreateArchiveResult(
            sources,
            output,
            settings,
            this._scanStager,
            logicalSources,
            allowOverwrite,
            approvedOverwritePaths,
            this.ImportPdfMetadataBox.IsChecked == true,
            this.OcrOnImportBox.IsChecked == true);
        this._stagerTransferred = true;
        this.Close(result);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }

    private void UpdateSourceState() {
        bool hasPdfConflict = this.HasPdfConflict();
        bool hasPdf = this._sources.Any(source =>
            source.Kind == CreateArchiveSourceKind.Pdf
            || (!string.IsNullOrWhiteSpace(source.Path) && IsPdf(source.Path!)));
        bool hasFolder = this._sources.Any(source =>
            source.Kind == CreateArchiveSourceKind.Folder
            || (!string.IsNullOrWhiteSpace(source.Path) && Directory.Exists(source.Path)));
        this.PdfOptionsPanel.IsVisible = hasPdf;
        this.FolderOptions.IsVisible = hasFolder;
        if (!hasFolder && this.SelectedImportMode != ImportMode.OneDocument) {
            this.SelectImportMode(ImportMode.OneDocument);
            this.UpdateImportModeUi();
            string? path = this._sources
                .Select(source => source.Path)
                .FirstOrDefault(item => !string.IsNullOrWhiteSpace(item));
            if (path != null && (string.IsNullOrWhiteSpace(this.OutputBox.Text)
                || string.Equals(this.OutputBox.Text, this._lastSuggestedOutput, StringComparison.OrdinalIgnoreCase))) {
                string suggestion = ArchivePathSuggestions.Suggest(path);
                this.OutputBox.Text = suggestion;
                this._lastSuggestedOutput = suggestion;
            }
        }
        this.SourceHint.IsVisible = !hasPdfConflict;
        this.SourceConflict.IsVisible = hasPdfConflict;
        this.CreateButton.IsEnabled = !hasPdfConflict;
        this.ValidationText.Text = "";
    }

    private bool HasPdfConflict() => this._sources.Count > 1
        && this._sources.Any(source =>
            source.Kind == CreateArchiveSourceKind.Pdf
            || (!string.IsNullOrWhiteSpace(source.Path) && IsPdf(source.Path!)));

    private static bool IsPdf(string path) {
        return !Directory.Exists(path) && string.Equals(
            Path.GetExtension(path),
            ".pdf",
            StringComparison.OrdinalIgnoreCase);
    }

    private void AddSource(string path) {
        if (this._sources.Any(item => !string.IsNullOrWhiteSpace(item.Path)
            && string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase))) {
            return;
        }
        CreateArchiveSourceKind kind;
        if (Directory.Exists(path)) {
            kind = CreateArchiveSourceKind.Folder;
        } else if (IsPdf(path)) {
            kind = CreateArchiveSourceKind.Pdf;
        } else {
            kind = CreateArchiveSourceKind.File;
        }
        this._sources.Add(new CreateArchiveSource(kind, path, path));
    }
}
