using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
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
        IReadOnlyCollection<string>? approvedOverwritePaths = null) {

        this.Sources = sources;
        this.OutputPath = outputPath;
        this.Settings = settings;
        this._scanStager = scanStager;
        this.LogicalSources = logicalSources ?? Array.Empty<ImportSource>();
        this.AllowOverwrite = allowOverwrite;
        this.ApprovedOverwritePaths = approvedOverwritePaths ?? Array.Empty<string>();
    }

    public bool AllowOverwrite { get; }

    public IReadOnlyCollection<string> ApprovedOverwritePaths { get; }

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
    private readonly ScanSourceStager _scanStager = new();
    private bool _stagerTransferred;
    private bool _initializing = true;
    private string? _lastSuggestedOutput;

    public CreateArchiveWindow()
        : this(null, new AppSettings()) {
    }

    public CreateArchiveWindow(IReadOnlyList<string>? initialSources, AppSettings appSettings) {
        this.InitializeComponent();
        this._appSettings = appSettings;
        this.SourcesList.ItemsSource = this._sources;
        this.ProfileBox.ItemsSource = CompressionProfileStore.Shared.All;
        this.ProfileBox.SelectedItem = CompressionProfileStore.Shared.All.FirstOrDefault(
            profile => string.Equals(profile.Name, appSettings.DefaultProfile, StringComparison.OrdinalIgnoreCase))
            ?? CompressionProfileStore.Shared.Get("auto");
        this.AutoDpi.IsChecked = appSettings.CreateDpi <= 0;
        this.DpiBox.Text = (appSettings.CreateDpi > 0 ? appSettings.CreateDpi : 300).ToString();
        this.IncludeRootFolder.IsChecked = appSettings.IncludeRootFolder;
        this.Recursive.IsChecked = appSettings.Recursive;
        this.PreserveHierarchy.IsChecked = appSettings.PreserveHierarchy;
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

    private async void AddFiles_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = "Добавить изображения",
                AllowMultiple = true,
                FileTypeFilter = new[] {
                    new FilePickerFileType("Изображения") {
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
                Title = "Добавить PDF",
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
            new FolderPickerOpenOptions { Title = "Добавить папку", AllowMultiple = false });
        if (folders.Count != 0) {
            this.AddSource(folders[0].Path.LocalPath);
            this.UpdateSourceState();
        }
    }

    private async void AddScanner_Click(object? sender, RoutedEventArgs e) {
        var window = new ScanWindow(this._appSettings, captureOnly: true);
        ScanCapture? capture = await window.ShowDialog<ScanCapture?>(this);
        window.ViewModel.SaveSettings(this._appSettings);
        if (capture == null) {
            return;
        }
        try {
            IReadOnlyList<string> staged = this._scanStager.StageFiles(
                capture.Files.Select(file => file.Path));
            string deviceName = window.ViewModel.SelectedDevice?.Name ?? "Сканер";
            this._sources.Add(new CreateArchiveSource(
                CreateArchiveSourceKind.Scanner,
                $"Сканер: {deviceName} — {staged.Count} стр.",
                scannedFiles: staged));
            if (string.IsNullOrWhiteSpace(this.OutputBox.Text)) {
                this.OutputBox.Text = this.SuggestScanOutput();
            }
            this.UpdateSourceState();
        } catch (Exception exception) {
            this.ValidationText.Text = "Не удалось добавить сканер: " + exception.Message;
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
                    Title = "Выберите выходную папку",
                    AllowMultiple = false,
                });
            if (folders.Count != 0) {
                this.OutputBox.Text = folders[0].Path.LocalPath;
            }
            return;
        }
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = "Сохранить DjVu",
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
        this.OutputLabel.Text = batch ? "3. Выходная папка" : "3. Выходной файл DjVu";
        this.OutputBox.Watermark = batch ? "папка для .djvu документов" : "путь к .djvu";
        this.ImportModeDescription.Text = mode switch {
            ImportMode.PerFile => "Каждый исходный файл станет отдельным .djvu в выходной папке.",
            ImportMode.Mirror => "Каждый файл станет отдельным .djvu; структура папок повторяется в выходной папке.",
            ImportMode.PerFolder => "Изображения одной папки войдут в отдельный .djvu; документы сохраняются в выходной папке.",
            _ => "Все изображения папки войдут в один .djvu; структура папок сохраняется в оглавлении.",
        };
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
            this.ValidationText.Text = "Добавьте хотя бы один источник.";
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
            this.ValidationText.Text = "Режимы импорта папки недоступны при импорте PDF.";
            return;
        }
        string output = this.OutputBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(output)) {
            this.ValidationText.Text = batch ? "Укажите путь к выходной папке." : "Укажите путь к архиву.";
            return;
        }
        if (!batch) {
            string extension = Path.GetExtension(output);
            if (string.IsNullOrEmpty(extension)) {
                output += ".djvu";
            } else if (!extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
                && !extension.Equals(".djv", StringComparison.OrdinalIgnoreCase)) {
                this.ValidationText.Text = "Файл архива должен иметь расширение .djvu или .djv.";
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
                this.ValidationText.Text = "Некорректный путь к выходной папке.";
                return;
            }
            if (File.Exists(fullOutput)) {
                this.ValidationText.Text = "Выходной путь должен быть папкой, а не файлом.";
                return;
            }
            output = fullOutput;
        }
        int dpi = 0;
        if (this.AutoDpi.IsChecked != true
            && (!int.TryParse(this.DpiBox.Text, out dpi) || dpi < 1 || dpi > 1200)) {
            this.ValidationText.Text = "Введите целое значение DPI от 1 до 1200 или выберите «Авто».";
            this.DpiBox.Focus();
            return;
        }
        CompressionProfile profile = this.ProfileBox.SelectedItem as CompressionProfile
            ?? CompressionProfileStore.Shared.Get("auto");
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
                this.ValidationText.Text = "Не удалось спланировать импорт: " + exception.Message;
                return;
            }
            if (existingPaths.Count != 0 && !allowOverwrite) {
                bool overwrite = await new ConfirmWindow(
                    "Перезапись",
                    "Файл уже существует. Перезаписать?\n" + existingPaths[0])
                    .ShowDialog<bool>(this);
                if (!overwrite) {
                    return;
                }
                approvedOverwritePaths = existingPaths;
            }
        } else if (File.Exists(output) && !allowOverwrite) {
            bool overwrite = await new ConfirmWindow(
                "Перезапись",
                "Файл уже существует. Перезаписать?\n" + output)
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
            approvedOverwritePaths);
        this._stagerTransferred = true;
        this.Close(result);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }

    private void UpdateSourceState() {
        bool hasPdfConflict = this.HasPdfConflict();
        bool hasFolder = this._sources.Any(source =>
            source.Kind == CreateArchiveSourceKind.Folder
            || (!string.IsNullOrWhiteSpace(source.Path) && Directory.Exists(source.Path)));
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
