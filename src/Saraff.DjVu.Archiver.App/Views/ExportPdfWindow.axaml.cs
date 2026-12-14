using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExportPdfDialogResult(bool AllPages, bool IncludeTextLayer);

public partial class ExportPdfWindow : Window {

    public ExportPdfWindow() {
        this.InitializeComponent();
    }

    private void Export_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExportPdfDialogResult(
            this.ScopeAll.IsChecked == true,
            this.TextLayerBox.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
