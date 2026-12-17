using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class UnsavedChangesWindow : Window {

    public UnsavedChangesWindow() {
        this.InitializeComponent();
        this.MessageText.Text = Loc.T("Dialogs.Unsaved.Message");
    }

    private void Save_Click(object? sender, RoutedEventArgs e) {
        this.Close(UnsavedChangesChoice.Save);
    }

    private void Discard_Click(object? sender, RoutedEventArgs e) {
        this.Close(UnsavedChangesChoice.Discard);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(UnsavedChangesChoice.Cancel);
    }
}
