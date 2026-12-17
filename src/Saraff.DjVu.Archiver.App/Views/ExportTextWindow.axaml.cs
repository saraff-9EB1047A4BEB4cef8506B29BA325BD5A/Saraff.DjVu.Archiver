using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExportTextDialogResult(
    bool AllPages,
    bool IncludePageHeaders);

public partial class ExportTextWindow : Window {

    public ExportTextWindow()
        : this(null) {
    }

    public ExportTextWindow(string? scopeLabel) {
        this.InitializeComponent();
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
    }

    private void Export_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExportTextDialogResult(
            this.ScopeAll.IsChecked == true,
            this.PageMarkersBox.IsChecked == true));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
