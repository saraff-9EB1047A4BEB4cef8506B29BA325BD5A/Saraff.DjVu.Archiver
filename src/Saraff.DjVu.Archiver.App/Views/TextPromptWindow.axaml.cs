using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record TextPromptResult(string Value);

public partial class TextPromptWindow : Window {

    public TextPromptWindow() {
        this.InitializeComponent();
        this.Opened += (_, _) => {
            this.NameBox.Focus();
            this.NameBox.SelectAll();
        };
    }

    public TextPromptWindow(string title, string prompt, string initial)
        : this() {
        this.Title = title;
        this.PromptText.Text = prompt;
        this.NameBox.Text = initial;
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) {
        string value = this.NameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(value)) {
            this.NameBox.Focus();
            return;
        }
        this.Close(new TextPromptResult(value));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
