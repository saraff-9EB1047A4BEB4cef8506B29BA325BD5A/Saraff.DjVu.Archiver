using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record OcrDialogResult(
    bool AllPages,
    string Language,
    string? TessdataPath,
    bool ReplaceExisting);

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
        this.Opened += (_, _) => this.LanguageBox.Focus();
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
            this.ReplaceBox.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
