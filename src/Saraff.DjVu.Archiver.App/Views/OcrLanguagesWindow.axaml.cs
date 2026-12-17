using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Ocr;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record OcrLanguageItem(
    string Code,
    string Name,
    string FilePath,
    long SizeBytes) {

    public string DisplayName => string.IsNullOrEmpty(this.Name)
        ? this.Code
        : this.Name + " (" + this.Code + ")";

    public string SizeText => this.SizeBytes >= 1024 * 1024
        ? (this.SizeBytes / (1024.0 * 1024.0)).ToString("0.0", CultureInfo.InvariantCulture) + " MB"
        : (this.SizeBytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
}

public partial class OcrLanguagesWindow : Window {

    private readonly string? _tessdata;
    private string _resolvedPath = "";

    public OcrLanguagesWindow()
        : this(null) {
    }

    public OcrLanguagesWindow(string? tessdataPath) {
        this.InitializeComponent();
        this._tessdata = tessdataPath;
        this.Opened += (_, _) => this.Reload();
    }

    private void Reload() {
        this.ErrorText.IsVisible = false;
        try {
            this._resolvedPath = OcrLanguageManager.ResolveWritableTessdata(this._tessdata);
            this.PathText.Text = this._resolvedPath;
            IReadOnlyList<OcrLanguageItem> items = Directory.Exists(this._resolvedPath)
                ? OcrLanguageManager.ListLanguagesFromDirectory(this._resolvedPath)
                    .Select(item => new OcrLanguageItem(item.Code, item.Name, item.FilePath, item.SizeBytes))
                    .ToArray()
                : Array.Empty<OcrLanguageItem>();
            this.LanguagesList.ItemsSource = items;
            this.SummaryText.Text = items.Count == 0
                ? Loc.T("OcrLanguages.None")
                : Loc.F("OcrLanguages.Summary", items.Count);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException) {
            this._resolvedPath = "";
            this.PathText.Text = "";
            this.LanguagesList.ItemsSource = Array.Empty<OcrLanguageItem>();
            this.SummaryText.Text = Loc.T("OcrLanguages.None");
            this.ShowError(exception.Message);
        }
    }

    private async void Add_Click(object? sender, RoutedEventArgs e) {
        if (string.IsNullOrEmpty(this._resolvedPath)) {
            return;
        }
        IReadOnlyList<IStorageFile> files = await this.StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions {
                Title = Loc.T("OcrLanguages.PickerTitle"),
                AllowMultiple = false,
                FileTypeFilter = new[] {
                    new FilePickerFileType("Tesseract traineddata") { Patterns = new[] { "*.traineddata" } },
                    FilePickerFileTypes.All,
                },
            });
        if (files.Count == 0) {
            return;
        }
        string file = files[0].Path.LocalPath;
        try {
            Directory.CreateDirectory(this._resolvedPath);
            string code = Path.GetFileNameWithoutExtension(file);
            bool overwrite = OcrLanguageManager.IsInstalled(code, this._resolvedPath);
            if (overwrite) {
                string destination = Path.Combine(this._resolvedPath, code + ".traineddata");
                bool sameFile = string.Equals(
                    Path.GetFullPath(file),
                    Path.GetFullPath(destination),
                    StringComparison.OrdinalIgnoreCase);
                if (!sameFile) {
                    bool confirmed = await new ConfirmWindow(
                        Loc.T("Dialogs.Overwrite.Title"),
                        Loc.F("Dialogs.Overwrite.Message", destination))
                        .ShowDialog<bool>(this);
                    if (!confirmed) {
                        return;
                    }
                }
            }
            OcrLanguageManager.AddLanguage(file, this._resolvedPath, overwrite);
            this.Reload();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException) {
            this.ShowError(exception.Message);
        }
    }

    private async void Remove_Click(object? sender, RoutedEventArgs e) {
        if (this.LanguagesList.SelectedItem is not OcrLanguageItem item) {
            return;
        }
        bool confirmed = await new ConfirmWindow(
            Loc.T("OcrLanguages.RemoveTitle"),
            Loc.F("OcrLanguages.RemoveMessage", item.DisplayName))
            .ShowDialog<bool>(this);
        if (!confirmed) {
            return;
        }
        try {
            OcrLanguageManager.RemoveLanguage(item.Code, this._resolvedPath);
            this.Reload();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException) {
            this.ShowError(exception.Message);
        }
    }

    private void ShowError(string message) {
        this.ErrorText.Text = message;
        this.ErrorText.IsVisible = true;
    }

    private void Close_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }
}
