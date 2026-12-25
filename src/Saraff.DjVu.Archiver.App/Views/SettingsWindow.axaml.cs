using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Printing;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class SettingsWindow : Window {

    private readonly AppSettings _settings;
    private readonly AppDependencies _dependencies;
    private readonly AppWindowComposition? _defaultComposition;
    private readonly PrintSettings _printSettings;
    private readonly VirtualPrinterManager _printerManager;
    private readonly ShellIntegration _integration;
    private readonly ShellIntegrationOptions _integrationOptions;
    private readonly bool _integrationSupported;
    private bool _contextMenuInstalled;
    private bool _contextMenuPresent;
    private bool _fileAssociationInstalled;
    private bool _integrationNeedsUpdate;
    private bool _printInitializing;
    private int _printStatusGeneration;

    public SettingsWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private SettingsWindow(AppWindowComposition composition)
        : this(composition.Dependencies.Settings, composition.Dependencies) {
        this._defaultComposition = composition;
        this.Closed += (_, _) => this._defaultComposition?.Dispose();
    }

    public SettingsWindow(AppSettings settings, AppDependencies dependencies) {
        this.InitializeComponent();
        this._settings = settings;
        this._dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
        this.LanguageBox.SelectedItem = this.LanguageBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, settings.Language)) ?? this.LanguageBox.Items[0];
        this.ThemeBox.SelectedItem = this.ThemeBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => Equals(item.Tag, settings.Theme)) ?? this.ThemeBox.Items[0];
        this.ProfileBox.ItemsSource = this._dependencies.ProfileStore.All;
        this.ProfileBox.SelectedItem = this._dependencies.ProfileStore.All.FirstOrDefault(
            profile => string.Equals(profile.Name, settings.DefaultProfile, StringComparison.OrdinalIgnoreCase))
            ?? this._dependencies.ProfileStore.Get("auto");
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
        this.SettingsPathBox.Text = this._dependencies.SettingsStore.FilePath;
        this._printSettings = this._dependencies.PrintSettingsStore.Load();
        this._printerManager = this._dependencies.PrinterManager;
        this.InitializePrintSection();
        this.Opened += async (_, _) => await this.RefreshPrinterStatusAsync();

        this._integration = this._dependencies.ShellIntegration;
        this._integrationOptions = this._dependencies.IntegrationOptions;
        this._integrationSupported = this._integration.IsSupported
            && !string.IsNullOrWhiteSpace(this._integrationOptions.ExecutablePath);
        this.InitializeIntegrationSection();
    }

    private void InitializePrintSection() {
        this._printInitializing = true;
        try {
            this.PrintEnabledCheck.IsChecked = this._printSettings.Enabled;
            this.PrintModeBox.SelectedIndex =
                this._printSettings.Mode == PrintDeliveryMode.AddToArchive ? 1 : 0;
            this.PrintOutputBox.Text = this._printSettings.OutputDirectory ?? "";
            this.PrintArchiveBox.Text = this._printSettings.ArchivePath ?? "";
            this.PrintFolderBox.Text = this._printSettings.FolderPath ?? "";
            this.PrintDpiBox.Value = this._printSettings.Dpi > 0 ? this._printSettings.Dpi : 300;
            this.PrintOcrCheck.IsChecked = this._printSettings.Ocr;
            this.PrintInboxBox.Text = PrintPaths.TryResolveInboxDirectory(
                this._printSettings.InboxDirectory,
                out string resolvedInbox,
                out _)
                ? resolvedInbox
                : (string.IsNullOrWhiteSpace(this._printSettings.InboxDirectory)
                    ? PrintPaths.DefaultInboxDirectory
                    : this._printSettings.InboxDirectory!);
        } finally {
            this._printInitializing = false;
        }
        this.UpdatePrintModeUi();
        if (OperatingSystem.IsWindows()) {
            this.PrintPlatformHintText.Text = Loc.T("Settings.PrintWindowsHint");
            this.PrintPlatformHintText.IsVisible = true;
        }
        if (!this._printerManager.IsSupported) {
            this.PrintPrinterStatusText.Text = Loc.T("Settings.PrintUnsupported");
            this.PrintInstallButton.IsEnabled = false;
            this.PrintUninstallButton.IsEnabled = false;
        }
    }

    private PrintDeliveryMode SelectedPrintMode {
        get {
            if (this.PrintModeBox.SelectedItem is ComboBoxItem { Tag: "add" }) {
                return PrintDeliveryMode.AddToArchive;
            }
            return PrintDeliveryMode.CreateArchive;
        }
    }

    private void PrintModeBox_SelectionChanged(object? sender, SelectionChangedEventArgs e) {
        if (!this._printInitializing) {
            this.UpdatePrintModeUi();
        }
    }

    private void UpdatePrintModeUi() {
        bool add = this.SelectedPrintMode == PrintDeliveryMode.AddToArchive;
        this.PrintOutputBox.IsEnabled = !add;
        this.PrintOutputBrowseButton.IsEnabled = !add;
        this.PrintArchiveBox.IsEnabled = add;
        this.PrintArchiveBrowseButton.IsEnabled = add;
        this.PrintFolderBox.IsEnabled = add;
    }

    private string GetPrintInbox() {
        return PrintPaths.ResolveInboxDirectory(this.PrintInboxBox.Text);
    }

    private string GetPrinterName() {
        return string.IsNullOrWhiteSpace(this._printSettings.PrinterName)
            ? PrintPaths.DefaultPrinterName
            : this._printSettings.PrinterName;
    }

    private async Task RefreshPrinterStatusAsync() {
        if (!this._printerManager.IsSupported) {
            this.PrintPrinterStatusText.Text = Loc.T("Settings.PrintUnsupported");
            this.PrintInstallButton.IsEnabled = false;
            this.PrintUninstallButton.IsEnabled = false;
            return;
        }
        int generation = ++this._printStatusGeneration;
        this.PrintInstallButton.IsEnabled = true;
        this.PrintUninstallButton.IsEnabled = true;
        this.PrintPrinterStatusText.Text = Loc.T("Settings.PrintChecking");
        try {
            string inbox = this.GetPrintInbox();
            string printerName = this.GetPrinterName();
            string text = await Task.Run(() => this.BuildPrinterStatusText(printerName, inbox))
                .ConfigureAwait(true);
            if (generation == this._printStatusGeneration) {
                this.PrintPrinterStatusText.Text = text;
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            if (generation == this._printStatusGeneration) {
                this.PrintPrinterStatusText.Text = exception.Message;
            }
        }
    }

    private string BuildPrinterStatusText(string printerName, string inbox) {
        VirtualPrinterStatus status = this._printerManager.GetStatus(printerName, inbox);
        if (!status.IsInstalled) {
            return string.IsNullOrWhiteSpace(status.Message)
                ? Loc.T("Settings.PrintNotInstalled")
                : Loc.T("Settings.PrintNotInstalled") + " " + status.Message;
        }
        string expected = this._printerManager.GetPortName(inbox);
        bool matches = PrintPaths.TryGetFullPath(status.PortName, out string actualPort)
            && PrintPaths.TryGetFullPath(expected, out string expectedPort)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(actualPort),
                Path.TrimEndingDirectorySeparator(expectedPort),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        return matches
            ? Loc.F("Settings.PrintInstalled", status.PrinterName)
            : (!string.IsNullOrWhiteSpace(status.Message)
                ? status.Message!
                : Loc.F("Settings.PrintPortMismatch", status.PortName ?? ""));
    }

    private void ShowPrintError(string message) {
        this.PrintErrorText.Text = message;
        this.PrintErrorText.IsVisible = true;
    }

    private PrintSettings ReadPrintSettingsFromControls() {
        string ocrLanguage = string.IsNullOrWhiteSpace(this.OcrLanguageBox.Text)
            ? "rus+eng"
            : this.OcrLanguageBox.Text!.Trim();
        string? ocrTessdataPath = string.IsNullOrWhiteSpace(this.OcrTessdataBox.Text)
            ? null
            : this.OcrTessdataBox.Text!.Trim();
        double ocrMinConfidence = (double)(this.OcrMinConfidenceBox.Value ?? 0);
        bool ocrReplaceExisting = this.OcrReplaceBox.IsChecked == true;
        return new PrintSettings {
            Enabled = this.PrintEnabledCheck.IsChecked == true,
            InboxDirectory = string.IsNullOrWhiteSpace(this.PrintInboxBox.Text)
                ? null
                : this.PrintInboxBox.Text!.Trim(),
            Mode = this.SelectedPrintMode,
            OutputDirectory = string.IsNullOrWhiteSpace(this.PrintOutputBox.Text)
                ? null
                : this.PrintOutputBox.Text!.Trim(),
            ArchivePath = string.IsNullOrWhiteSpace(this.PrintArchiveBox.Text)
                ? null
                : this.PrintArchiveBox.Text!.Trim(),
            FolderPath = string.IsNullOrWhiteSpace(this.PrintFolderBox.Text)
                ? null
                : this.PrintFolderBox.Text!.Trim(),
            Dpi = (int)(this.PrintDpiBox.Value ?? 300),
            ImportMetadata = this._printSettings.ImportMetadata,
            Ocr = this.PrintOcrCheck.IsChecked == true,
            OcrLanguage = ocrLanguage,
            OcrTessdataPath = ocrTessdataPath,
            OcrMinConfidence = ocrMinConfidence,
            OcrReplaceExisting = ocrReplaceExisting,
            KeepProcessedSource = this._printSettings.KeepProcessedSource,
            PrinterName = this.GetPrinterName(),
        };
    }

    private async void PrintOutputBrowse_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFolder> folders = await this.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions {
                Title = Loc.T("Settings.PrintOutputFolder"),
                AllowMultiple = false,
            });
        if (folders.Count != 0) {
            this.PrintOutputBox.Text = folders[0].Path.LocalPath;
        }
    }

    private async void PrintArchiveBrowse_Click(object? sender, RoutedEventArgs e) {
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Settings.PrintArchive"),
                SuggestedFileName = "printed.djvu",
                DefaultExtension = "djvu",
                FileTypeChoices = new[] {
                    new FilePickerFileType("DjVu") { Patterns = new[] { "*.djvu" } },
                },
            });
        if (file != null) {
            this.PrintArchiveBox.Text = file.Path.LocalPath;
        }
    }

    private async void PrintInboxBrowse_Click(object? sender, RoutedEventArgs e) {
        IReadOnlyList<IStorageFolder> folders = await this.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions {
                Title = Loc.T("Settings.PrintInbox"),
                AllowMultiple = false,
            });
        if (folders.Count != 0) {
            this.PrintInboxBox.Text = folders[0].Path.LocalPath;
            await this.RefreshPrinterStatusAsync();
        }
    }

    private async void PrintInstall_Click(object? sender, RoutedEventArgs e) {
        if (!this._printerManager.IsSupported) {
            return;
        }
        this.PrintErrorText.IsVisible = false;
        try {
            string inbox = this.GetPrintInbox();
            Directory.CreateDirectory(inbox);
            string printerName = this.GetPrinterName();
            await Task.Run(() => this._printerManager.Install(printerName, inbox));
            await this.RefreshPrinterStatusAsync();
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            this.ShowPrintError(Loc.F("Settings.PrintInstallFailed", exception.Message));
        }
    }

    private async void PrintUninstall_Click(object? sender, RoutedEventArgs e) {
        if (!this._printerManager.IsSupported) {
            return;
        }
        this.PrintErrorText.IsVisible = false;
        try {
            string inbox = this.GetPrintInbox();
            string printerName = this.GetPrinterName();
            await Task.Run(() => this._printerManager.Uninstall(printerName, inbox));
            await this.RefreshPrinterStatusAsync();
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException
            || exception is System.ComponentModel.Win32Exception
            || exception is TimeoutException) {
            this.ShowPrintError(Loc.F("Settings.PrintUninstallFailed", exception.Message));
        }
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
        this._contextMenuPresent = status.ContextMenuPresent;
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
                || (wantContextMenu && this._integrationNeedsUpdate)
                || (!wantContextMenu && this._contextMenuPresent);
            if (contextMenuChanged) {
                this._integration.SetContextMenu(this._integrationOptions, wantContextMenu);
                this._contextMenuInstalled = wantContextMenu;
                this._contextMenuPresent = wantContextMenu;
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
                this._contextMenuPresent = status.ContextMenuPresent;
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
        var window = new ProfilesWindow(this._dependencies.ProfileStore);
        await window.ShowDialog(this);
        this._dependencies.ProfileStore.Reload();
        string? selectedName = (this.ProfileBox.SelectedItem as CompressionProfile)?.Name;
        this.ProfileBox.ItemsSource = this._dependencies.ProfileStore.All;
        this.ProfileBox.SelectedItem = this._dependencies.ProfileStore.All.FirstOrDefault(
            profile => string.Equals(profile.Name, selectedName, StringComparison.OrdinalIgnoreCase))
            ?? this._dependencies.ProfileStore.Get("auto");
    }

    private void Save_Click(object? sender, RoutedEventArgs e) {
        PrintSettings printSettings = this.ReadPrintSettingsFromControls();
        PrintSettingsIssue issue = printSettings.GetValidationIssue(out string? issueDetail);
        if (printSettings.Enabled && issue != PrintSettingsIssue.None) {
            this.ShowPrintError(
                Loc.T("Settings.PrintValidation") + " "
                + PrintLocalization.FormatValidationIssue(printSettings, issue, issueDetail));
            return;
        }
        if (!printSettings.Enabled && issue == PrintSettingsIssue.InboxPathInvalid) {
            this.ShowPrintError(
                Loc.T("Settings.PrintValidation") + " "
                + PrintLocalization.FormatValidationIssue(printSettings, issue, issueDetail));
            return;
        }
        try {
            this._dependencies.PrintSettingsStore.Save(printSettings);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException) {
            this.ShowPrintError(exception.Message);
            return;
        }
        if (!this.ApplyIntegration()) {
            try {
                this._dependencies.PrintSettingsStore.Save(this._printSettings);
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException
                || exception is ArgumentException
                || exception is NotSupportedException) {
            }
            return;
        }
        this._settings.Language = (this.LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "ru";
        this._settings.Theme = (this.ThemeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "system";
        CompressionProfile profile = this.ProfileBox.SelectedItem as CompressionProfile
            ?? this._dependencies.ProfileStore.Get("auto");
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
