using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExportPdfDialogResult(bool AllPages, bool IncludeTextLayer, bool IncludeOutline);

public partial class ExportPdfWindow : Window {

    public ExportPdfWindow() : this(null) {
    }

    public ExportPdfWindow(string? scopeLabel) {
        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
    }

    private void Export_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExportPdfDialogResult(
            this.ScopeAll.IsChecked == true,
            this.TextLayerBox.IsChecked == true,
            this.OutlineBox.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
