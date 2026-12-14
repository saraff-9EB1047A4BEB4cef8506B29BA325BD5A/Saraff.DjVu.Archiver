using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class ConfirmWindow : Window {

    public ConfirmWindow() {
        this.InitializeComponent();
    }

    public ConfirmWindow(string title, string message)
        : this() {
        this.Title = title;
        this.MessageText.Text = message;
    }

    private void Yes_Click(object? sender, RoutedEventArgs e) {
        this.Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(false);
    }
}
