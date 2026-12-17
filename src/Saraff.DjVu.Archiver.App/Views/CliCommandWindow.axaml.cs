using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record CliCommandOption(string Label, string Command);

public partial class CliCommandWindow : Window {

    private readonly IReadOnlyList<CliCommandOption> _options;

    public CliCommandWindow()
        : this("", null, false, new AppSettings()) {
    }

    public CliCommandWindow(string archivePath, string? nodePath, bool nodeIsFolder, AppSettings settings) {
        this.InitializeComponent();
        var options = new List<CliCommandOption>();
        string? addFolderPath = null;
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            if (nodeIsFolder) {
                addFolderPath = nodePath;
            } else {
                int slash = nodePath!.LastIndexOf('/');
                addFolderPath = slash < 0 ? null : nodePath.Substring(0, slash);
            }
        }
        if (!string.IsNullOrWhiteSpace(archivePath)) {
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.Tree"),
                CliCommandBuilder.TreeCommand(archivePath)));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.Extract"),
                CliCommandBuilder.ExtractCommand(
                    archivePath,
                    nodePath,
                    ArchiveExtractionFormat.TiffImage,
                    restorePaths: true,
                    stripRoot: false,
                    flat: false,
                    overwrite: false)));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.ExportPdf"),
                CliCommandBuilder.ExportPdfCommand(
                    archivePath,
                    nodePath,
                    includeTextLayer: true,
                    includeOutline: true,
                    "output.pdf")));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.ExportTiff"),
                CliCommandBuilder.ExportTiffCommand(archivePath, nodePath, "output.tif")));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.ExportText"),
                CliCommandBuilder.ExportTextCommand(archivePath, nodePath, "output.txt")));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.SearchText"),
                CliCommandBuilder.SearchTextCommand(archivePath, nodePath, "")));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.Ocr"),
                CliCommandBuilder.OcrCommand(
                    archivePath,
                    nodePath,
                    settings.OcrLanguage,
                    settings.OcrTessdataPath,
                    settings.OcrReplaceExisting,
                    settings.OcrMinConfidence)));
            options.Add(new CliCommandOption(
                Loc.T("Cli.Kind.Add"),
                CliCommandBuilder.AddCommand(
                    archivePath,
                    addFolderPath,
                    new[] { Loc.T("Cli.Placeholder.Source") },
                    settings.DefaultProfile,
                    settings.CreateDpi)));
            if (!string.IsNullOrWhiteSpace(nodePath)) {
                options.Add(new CliCommandOption(
                    Loc.T("Cli.Kind.Rename"),
                    CliCommandBuilder.RenameCommand(archivePath, nodePath!)));
                options.Add(new CliCommandOption(
                    Loc.T("Cli.Kind.Rm"),
                    CliCommandBuilder.RemoveCommand(archivePath, nodePath!)));
                options.Add(new CliCommandOption(
                    Loc.T("Cli.Kind.Move"),
                    CliCommandBuilder.MoveCommand(archivePath, nodePath)));
            } else {
                options.Add(new CliCommandOption(
                    Loc.T("Cli.Kind.Mkdir"),
                    CliCommandBuilder.MkdirCommand(archivePath, Loc.T("Cli.Placeholder.Folder"))));
            }
        }
        this._options = options;
        this.CommandBox.ItemsSource = this._options;
        this.CommandBox.SelectedIndex = options.Count == 0 ? -1 : 0;
        this.CopyButton.IsEnabled = options.Count != 0;
        this.UpdateCommand();
    }

    private void CommandBox_SelectionChanged(object? sender, SelectionChangedEventArgs e) {
        this.UpdateCommand();
    }

    private void UpdateCommand() {
        if (this.CommandBox.SelectedItem is CliCommandOption option) {
            this.CommandText.Text = option.Command;
        } else {
            this.CommandText.Text = Loc.T("Cli.Kind.None");
        }
        this.CopyStatusText.Text = "";
    }

    private async void Copy_Click(object? sender, RoutedEventArgs e) {
        if (string.IsNullOrWhiteSpace(this.CommandText.Text)) {
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null) {
            await clipboard.SetTextAsync(this.CommandText.Text);
            this.CopyStatusText.Text = Loc.T("Cli.Copied");
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }
}
