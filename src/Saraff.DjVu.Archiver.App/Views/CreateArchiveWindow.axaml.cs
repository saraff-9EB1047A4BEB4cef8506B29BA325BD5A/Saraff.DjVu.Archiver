using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Compression;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record CreateArchiveResult(
    IReadOnlyList<string> Sources,
    string OutputPath,
    ArchiveCreationSettings Settings);

public partial class CreateArchiveWindow : Window {

    private readonly ObservableCollection<string> _sources = new();

    public CreateArchiveWindow()
        : this(null, new AppSettings()) {
    }

    public CreateArchiveWindow(IReadOnlyList<string>? initialSources, AppSettings appSettings) {
        this.InitializeComponent();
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
        if (initialSources != null) {
            foreach (string source in initialSources) {
                this.AddSource(source);
            }
        }
        string? firstSource = initialSources?.FirstOrDefault(source =>
            File.Exists(source) || Directory.Exists(source));
        if (firstSource != null) {
            this.OutputBox.Text = ArchivePathSuggestions.Suggest(firstSource);
        } else if (!string.IsNullOrWhiteSpace(appSettings.LastOutputDirectory)
            && Directory.Exists(appSettings.LastOutputDirectory)) {
            this.OutputBox.Text = Path.Combine(appSettings.LastOutputDirectory!, "archive.djvu");
        }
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

    private void RemoveSource_Click(object? sender, RoutedEventArgs e) {
        if (this.SourcesList.SelectedItem is string source) {
            this._sources.Remove(source);
            this.UpdateSourceState();
        }
    }

    private async void BrowseOutput_Click(object? sender, RoutedEventArgs e) {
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
        string output = this.OutputBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(output)) {
            this.ValidationText.Text = "Укажите путь к архиву.";
            return;
        }
        string extension = Path.GetExtension(output);
        if (string.IsNullOrEmpty(extension)) {
            output += ".djvu";
        } else if (!extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".djv", StringComparison.OrdinalIgnoreCase)) {
            this.ValidationText.Text = "Файл архива должен иметь расширение .djvu или .djv.";
            return;
        }
        int dpi = 0;
        if (this.AutoDpi.IsChecked != true
            && (!int.TryParse(this.DpiBox.Text, out dpi) || dpi < 1 || dpi > 1200)) {
            this.ValidationText.Text = "Введите целое значение DPI от 1 до 1200 или выберите «Авто».";
            this.DpiBox.Focus();
            return;
        }
        if (File.Exists(output) && this.Overwrite.IsChecked != true) {
            bool overwrite = await new ConfirmWindow(
                "Перезапись",
                "Файл уже существует. Перезаписать?\n" + output)
                .ShowDialog<bool>(this);
            if (!overwrite) {
                return;
            }
        }
        CompressionProfile profile = this.ProfileBox.SelectedItem as CompressionProfile
            ?? CompressionProfileStore.Shared.Get("auto");
        var settings = new ArchiveCreationSettings(
            profile.Name,
            dpi,
            this.IncludeRootFolder.IsChecked == true,
            this.Recursive.IsChecked == true,
            this.PreserveHierarchy.IsChecked == true);
        this.Close(new CreateArchiveResult(
            this._sources.ToArray(),
            output,
            settings));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }

    private void UpdateSourceState() {
        bool hasPdfConflict = this.HasPdfConflict();
        this.FolderOptions.IsVisible = this._sources.Any(Directory.Exists);
        this.SourceHint.IsVisible = !hasPdfConflict;
        this.SourceConflict.IsVisible = hasPdfConflict;
        this.CreateButton.IsEnabled = !hasPdfConflict;
        this.ValidationText.Text = "";
    }

    private bool HasPdfConflict() => this._sources.Count > 1 && this._sources.Any(IsPdf);

    private static bool IsPdf(string path) {
        return !Directory.Exists(path) && string.Equals(
            Path.GetExtension(path),
            ".pdf",
            StringComparison.OrdinalIgnoreCase);
    }

    private void AddSource(string path) {
        if (!this._sources.Any(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase))) {
            this._sources.Add(path);
        }
    }
}
