using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Compression;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class SettingsWindow : Window {

    private readonly AppSettings _settings;

    public SettingsWindow()
        : this(new AppSettings()) {
    }

    public SettingsWindow(AppSettings settings) {
        this.InitializeComponent();
        this._settings = settings;
        this.ThemeBox.SelectedItem = this.ThemeBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, settings.Theme)) ?? this.ThemeBox.Items[0];
        this.ProfileBox.ItemsSource = CompressionProfileStore.Shared.All;
        this.ProfileBox.SelectedItem = CompressionProfileStore.Shared.All.FirstOrDefault(
            profile => string.Equals(profile.Name, settings.DefaultProfile, StringComparison.OrdinalIgnoreCase))
            ?? CompressionProfileStore.Shared.Get("auto");
        this.CreateDpiBox.Value = settings.CreateDpi;
        this.IncludeRootFolder.IsChecked = settings.IncludeRootFolder;
        this.Recursive.IsChecked = settings.Recursive;
        this.PreserveHierarchy.IsChecked = settings.PreserveHierarchy;
        this.ScanDpiBox.Value = settings.ScanDpi;
        this.ScanPixelTypeBox.SelectedIndex = settings.ScanPixelType switch {
            "gray" => 1,
            "bilevel" => 2,
            _ => 0,
        };
        this.ScanMaxPagesBox.Value = settings.ScanMaxPages;
        this.ScanShowUi.IsChecked = settings.ScanShowUi;
        this.ScanDuplex.IsChecked = settings.ScanDuplex;
        this.ScanUseAdf.IsChecked = settings.ScanUseAdf;
        this.PdfDpiBox.Value = settings.PdfDpi;
        this.OcrLanguageBox.Text = settings.OcrLanguage;
        this.OcrTessdataBox.Text = settings.OcrTessdataPath ?? "";
        this.OcrReplaceBox.IsChecked = settings.OcrReplaceExisting;
        this.SettingsPathBox.Text = AppSettingsService.FilePath;
    }

    private async void EditProfiles_Click(object? sender, RoutedEventArgs e) {
        var window = new ProfilesWindow();
        await window.ShowDialog(this);
        CompressionProfileStore.Shared.Reload();
        string? selectedName = (this.ProfileBox.SelectedItem as CompressionProfile)?.Name;
        this.ProfileBox.ItemsSource = CompressionProfileStore.Shared.All;
        this.ProfileBox.SelectedItem = CompressionProfileStore.Shared.All.FirstOrDefault(
            profile => string.Equals(profile.Name, selectedName, StringComparison.OrdinalIgnoreCase))
            ?? CompressionProfileStore.Shared.Get("auto");
    }

    private void Save_Click(object? sender, RoutedEventArgs e) {
        this._settings.Theme = (this.ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";
        CompressionProfile profile = this.ProfileBox.SelectedItem as CompressionProfile
            ?? CompressionProfileStore.Shared.Get("auto");
        this._settings.DefaultProfile = profile.Name;
        this._settings.CreateDpi = (int)(this.CreateDpiBox.Value ?? 0);
        this._settings.IncludeRootFolder = this.IncludeRootFolder.IsChecked == true;
        this._settings.Recursive = this.Recursive.IsChecked == true;
        this._settings.PreserveHierarchy = this.PreserveHierarchy.IsChecked == true;
        this._settings.ScanDpi = (int)(this.ScanDpiBox.Value ?? 300);
        this._settings.ScanPixelType = this.ScanPixelTypeBox.SelectedIndex switch {
            1 => "gray",
            2 => "bilevel",
            _ => "color",
        };
        this._settings.ScanMaxPages = (int)(this.ScanMaxPagesBox.Value ?? 0);
        this._settings.ScanShowUi = this.ScanShowUi.IsChecked == true;
        this._settings.ScanDuplex = this.ScanDuplex.IsChecked == true;
        this._settings.ScanUseAdf = this.ScanUseAdf.IsChecked == true;
        this._settings.PdfDpi = (int)(this.PdfDpiBox.Value ?? 300);
        this._settings.OcrLanguage = string.IsNullOrWhiteSpace(this.OcrLanguageBox.Text)
            ? "rus+eng"
            : this.OcrLanguageBox.Text!.Trim();
        this._settings.OcrTessdataPath = string.IsNullOrWhiteSpace(this.OcrTessdataBox.Text)
            ? null
            : this.OcrTessdataBox.Text!.Trim();
        this._settings.OcrReplaceExisting = this.OcrReplaceBox.IsChecked == true;
        this.Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(false);
    }
}
