using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Extraction;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExtractDialogResult(
    ArchiveExtractionFormat Format,
    ExtractionOptions Options);

public partial class ExtractOptionsWindow : Window {

    public ExtractOptionsWindow() : this(null) {
    }

    public ExtractOptionsWindow(string? scopeLabel) {
        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) {
        ArchiveExtractionFormat format = this.FormatBox.SelectedIndex switch {
            1 => ArchiveExtractionFormat.DjVuPage,
            2 => ArchiveExtractionFormat.PngImage,
            3 => ArchiveExtractionFormat.JpegImage,
            4 => ArchiveExtractionFormat.BmpImage,
            5 => ArchiveExtractionFormat.WebPImage,
            _ => ArchiveExtractionFormat.TiffImage,
        };
        var options = new ExtractionOptions(
            AllPages: this.ScopeAll.IsChecked == true,
            RestoreOriginalPaths: this.RestorePaths.IsChecked == true,
            StripRoot: this.StripRoot.IsChecked == true,
            Flat: this.Flat.IsChecked == true,
            Overwrite: this.Overwrite.IsChecked == true);
        this.Close(new ExtractDialogResult(format, options));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
