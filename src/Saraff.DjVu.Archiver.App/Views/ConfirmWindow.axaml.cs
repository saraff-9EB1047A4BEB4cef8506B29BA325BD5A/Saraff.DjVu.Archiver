using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class ConfirmWindow : Window {

    public ConfirmWindow() {
        this.InitializeComponent();
    }

    public ConfirmWindow(string title, string message, string? yesText = null, string? cancelText = null)
        : this() {
        this.Title = title;
        this.MessageText.Text = message;
        if (yesText != null) {
            this.YesButton.Content = yesText;
        }
        if (cancelText != null) {
            this.CancelButton.Content = cancelText;
        }
    }

    private void Yes_Click(object? sender, RoutedEventArgs e) {
        this.Close(true);
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(false);
    }
}
