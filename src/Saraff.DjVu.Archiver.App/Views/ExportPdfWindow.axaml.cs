using System;
using System.Collections.Generic;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Pdf;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExportPdfDialogResult(
    bool AllPages,
    bool IncludeTextLayer,
    bool IncludeOutline,
    PdfImageCompression Compression,
    int JpegQuality,
    PdfRotation Rotation,
    bool ApplyPageRotation,
    bool Ocr,
    string Title,
    string Author,
    string Subject,
    string Keywords);

public partial class ExportPdfWindow : Window {

    private bool _initializing = true;

    public ExportPdfWindow() : this(null, new AppSettings(), null) {
    }

    public ExportPdfWindow(string? scopeLabel) : this(scopeLabel, new AppSettings(), null) {
    }

    public ExportPdfWindow(
        string? scopeLabel,
        AppSettings settings,
        IReadOnlyDictionary<string, string>? metadata) {

        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
        PdfMetadata? archiveMetadata = metadata == null
            ? null
            : PdfMetadata.FromArchiveMetadata(metadata);
        this.TitleBox.Text = archiveMetadata?.Title ?? "";
        this.AuthorBox.Text = archiveMetadata?.Author ?? "";
        this.SubjectBox.Text = archiveMetadata?.Subject ?? "";
        this.KeywordsBox.Text = archiveMetadata?.Keywords ?? "";
        this.CompressionBox.SelectedIndex = string.Equals(
            settings.PdfExportCompression,
            "jpeg",
            StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
        this.QualityBox.Value = Math.Clamp(settings.PdfExportJpegQuality, 1, 100);
        int rotation = settings.PdfExportRotation is 90 or 180 or 270
            ? settings.PdfExportRotation
            : 0;
        this.RotationBox.SelectedIndex = rotation switch {
            90 => 1,
            180 => 2,
            270 => 3,
            _ => 0,
        };
        this.ApplyPageRotationBox.IsChecked = settings.PdfExportApplyPageRotation;
        this.OcrBox.IsChecked = settings.PdfExportOcr;
        this._initializing = false;
        this.UpdateCompressionState();
    }

    private void Compression_Changed(object? sender, SelectionChangedEventArgs e) {
        if (!this._initializing) {
            this.UpdateCompressionState();
        }
    }

    private void UpdateCompressionState() {
        bool jpeg = (this.CompressionBox.SelectedItem as ComboBoxItem)?.Tag as string == "jpeg";
        this.QualityBox.IsEnabled = jpeg;
    }

    private void Export_Click(object? sender, RoutedEventArgs e) {
        PdfImageCompression compression = (this.CompressionBox.SelectedItem as ComboBoxItem)?.Tag as string == "jpeg"
            ? PdfImageCompression.Jpeg
            : PdfImageCompression.Lossless;
        int jpegQuality = (int)(this.QualityBox.Value ?? 90);
        string? rotationTag = (this.RotationBox.SelectedItem as ComboBoxItem)?.Tag as string;
        PdfRotation rotation = rotationTag switch {
            "90" => PdfRotation.Rotate90,
            "180" => PdfRotation.Rotate180,
            "270" => PdfRotation.Rotate270,
            _ => PdfRotation.None,
        };
        this.Close(new ExportPdfDialogResult(
            this.ScopeAll.IsChecked == true,
            this.TextLayerBox.IsChecked == true,
            this.OutlineBox.IsChecked == true,
            compression,
            Math.Clamp(jpegQuality, 1, 100),
            rotation,
            this.ApplyPageRotationBox.IsChecked == true,
            this.OcrBox.IsChecked == true,
            TrimOrEmpty(this.TitleBox.Text),
            TrimOrEmpty(this.AuthorBox.Text),
            TrimOrEmpty(this.SubjectBox.Text),
            TrimOrEmpty(this.KeywordsBox.Text)));
    }

    private static string TrimOrEmpty(string? value) {
        return value?.Trim() ?? "";
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
