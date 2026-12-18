using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Integration;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class SettingsWindow : Window {

    private readonly AppSettings _settings;
    private readonly ShellIntegration _integration;
    private readonly ShellIntegrationOptions _integrationOptions;
    private readonly bool _integrationSupported;
    private bool _contextMenuInstalled;
    private bool _fileAssociationInstalled;
    private bool _integrationNeedsUpdate;

    public SettingsWindow()
        : this(new AppSettings()) {
    }

    public SettingsWindow(AppSettings settings) {
        this.InitializeComponent();
        this._settings = settings;
        this.LanguageBox.SelectedItem = this.LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, settings.Language)) ?? this.LanguageBox.Items[0];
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
        this.ScanPageSizeBox.Text = settings.ScanPageSize;
        this.ScanBrightnessBox.Value = settings.ScanBrightness.HasValue
            ? (decimal)settings.ScanBrightness.Value
            : null;
        this.ScanContrastBox.Value = settings.ScanContrast.HasValue
            ? (decimal)settings.ScanContrast.Value
            : null;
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
        this.OcrMinConfidenceBox.Value = (decimal)Math.Clamp(settings.OcrMinConfidence, 0, 100);
        this.OcrReplaceBox.IsChecked = settings.OcrReplaceExisting;
        this.SettingsPathBox.Text = AppSettingsService.FilePath;

        try {
            this._integration = AppShellIntegration.Create(out this._integrationOptions);
            this._integrationSupported = this._integration.IsSupported;
        } catch (Exception) {
            this._integration = ShellIntegration.CreateDefault();
            this._integrationOptions = new ShellIntegrationOptions();
            this._integrationSupported = false;
        }
        this.InitializeIntegrationSection();
    }

    private void InitializeIntegrationSection() {
        if (!this._integrationSupported) {
            this.ContextMenuCheck.IsChecked = false;
            this.FileAssociationCheck.IsChecked = false;
            this.ContextMenuCheck.IsEnabled = false;
            this.FileAssociationCheck.IsEnabled = false;
            this.DefaultAppButton.IsVisible = false;
            this.IntegrationStatusText.Text = Loc.T("Settings.IntegrationUnsupported");
            return;
        }
        ShellIntegrationStatus status = this._integration.GetStatus(this._integrationOptions);
        this._contextMenuInstalled = status.ContextMenuInstalled;
        this._fileAssociationInstalled = status.FileAssociationInstalled;
        this._integrationNeedsUpdate = !status.MatchesCurrentExecutable;
        this.ContextMenuCheck.IsChecked = status.ContextMenuInstalled;
        this.FileAssociationCheck.IsChecked = status.FileAssociationInstalled;
        this.DefaultAppButton.IsVisible = this._integration.CanOpenDefaultAppsSettings;
        this.UpdateIntegrationStatusText(status);
    }

    private void UpdateIntegrationStatusText(ShellIntegrationStatus status) {
        string menu = status.ContextMenuInstalled ? Loc.T("Settings.Installed") : Loc.T("Settings.NotInstalled");
        string association = status.FileAssociationInstalled ? Loc.T("Settings.AssocInstalled") : Loc.T("Settings.AssocNotInstalled");
        string text = Loc.F("Settings.IntegrationStatus", menu, association);
        if (status.FileAssociationInstalled && !status.MatchesCurrentExecutable) {
            text += " " + Loc.T("Settings.OtherPath");
        }
        this.IntegrationStatusText.Text = text;
    }

    private void ShowIntegrationError(string message) {
        this.IntegrationErrorText.Text = message;
        this.IntegrationErrorText.IsVisible = true;
    }

    private void DefaultApp_Click(object? sender, RoutedEventArgs e) {
        if (!this._integrationSupported) {
            return;
        }
        if (!this._integration.OpenDefaultAppsSettings()) {
            this.ShowIntegrationError(Loc.T("Settings.DefaultAppFailed"));
        } else {
            this.IntegrationErrorText.IsVisible = false;
        }
    }

    private bool ApplyIntegration() {
        if (!this._integrationSupported) {
            return true;
        }
        bool wantContextMenu = this.ContextMenuCheck.IsChecked == true;
        bool wantAssociation = this.FileAssociationCheck.IsChecked == true;
        try {
            bool contextMenuChanged = wantContextMenu != this._contextMenuInstalled
                || (wantContextMenu && this._integrationNeedsUpdate);
            if (contextMenuChanged) {
                this._integration.SetContextMenu(this._integrationOptions, wantContextMenu);
                this._contextMenuInstalled = wantContextMenu;
            }
            bool associationChanged = wantAssociation != this._fileAssociationInstalled
                || (wantAssociation && this._integrationNeedsUpdate);
            if (associationChanged) {
                this._integration.SetFileAssociation(this._integrationOptions, wantAssociation);
                this._fileAssociationInstalled = wantAssociation;
            }
            if (contextMenuChanged || associationChanged) {
                ShellIntegrationStatus status = this._integration.GetStatus(this._integrationOptions);
                this._contextMenuInstalled = status.ContextMenuInstalled;
                this._fileAssociationInstalled = status.FileAssociationInstalled;
                this._integrationNeedsUpdate = !status.MatchesCurrentExecutable;
                this.UpdateIntegrationStatusText(status);
            }
            this.IntegrationErrorText.IsVisible = false;
            return true;
        } catch (Exception exception) when (
            exception is UnauthorizedAccessException
            || exception is IOException
            || exception is InvalidOperationException
            || exception is NotSupportedException) {
            this.ShowIntegrationError(Loc.F("Settings.IntegrationFailed", exception.Message));
            return false;
        }
    }

    private async void ManageLanguages_Click(object? sender, RoutedEventArgs e) {
        string? tessdata = this.OcrTessdataBox.Text?.Trim();
        await new OcrLanguagesWindow(string.IsNullOrWhiteSpace(tessdata) ? null : tessdata)
            .ShowDialog(this);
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
        if (!this.ApplyIntegration()) {
            return;
        }
        this._settings.Language = (this.LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ru";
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
        this._settings.ScanPageSize = string.IsNullOrWhiteSpace(this.ScanPageSizeBox.Text)
            ? "auto"
            : this.ScanPageSizeBox.Text!.Trim();
        this._settings.ScanBrightness = this.ScanBrightnessBox.Value.HasValue
            ? (double)this.ScanBrightnessBox.Value!.Value
            : null;
        this._settings.ScanContrast = this.ScanContrastBox.Value.HasValue
            ? (double)this.ScanContrastBox.Value!.Value
            : null;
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
        this._settings.OcrMinConfidence = (double)(this.OcrMinConfidenceBox.Value ?? 0);
        this._settings.OcrReplaceExisting = this.OcrReplaceBox.IsChecked == true;
        this.Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(false);
    }
}
