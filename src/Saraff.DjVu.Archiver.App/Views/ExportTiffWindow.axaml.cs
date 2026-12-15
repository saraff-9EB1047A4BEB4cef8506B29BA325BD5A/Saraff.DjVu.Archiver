using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExportTiffDialogResult(bool AllPages);

public partial class ExportTiffWindow : Window {

    public ExportTiffWindow() : this(null) {
    }

    public ExportTiffWindow(string? scopeLabel) {
        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
    }

    private void Export_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExportTiffDialogResult(this.ScopeAll.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
