using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record OcrDialogResult(
    bool AllPages,
    string Language,
    string? TessdataPath,
    bool ReplaceExisting,
    double MinConfidence);

public partial class OcrWindow : Window {

    public OcrWindow()
        : this(new AppSettings()) {
    }

    public OcrWindow(AppSettings settings, string? scopeLabel = null) {
        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
        this.LanguageBox.Text = settings.OcrLanguage;
        this.TessdataBox.Text = settings.OcrTessdataPath ?? "";
        this.ReplaceBox.IsChecked = settings.OcrReplaceExisting;
        this.ConfidenceBox.Value = (decimal)Math.Clamp(settings.OcrMinConfidence, 0, 100);
        this.Opened += (_, _) => this.LanguageBox.Focus();
    }

    private async void Languages_Click(object? sender, RoutedEventArgs e) {
        string? tessdata = this.TessdataBox.Text?.Trim();
        await new OcrLanguagesWindow(string.IsNullOrWhiteSpace(tessdata) ? null : tessdata)
            .ShowDialog(this);
    }

    private void Start_Click(object? sender, RoutedEventArgs e) {
        string language = this.LanguageBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(language)) {
            this.LanguageBox.Focus();
            return;
        }
        string? tessdata = this.TessdataBox.Text?.Trim();
        this.Close(new OcrDialogResult(
            this.ScopeAll.IsChecked == true,
            language,
            string.IsNullOrWhiteSpace(tessdata) ? null : tessdata,
            this.ReplaceBox.IsChecked == true,
            (double)(this.ConfidenceBox.Value ?? 0)));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
