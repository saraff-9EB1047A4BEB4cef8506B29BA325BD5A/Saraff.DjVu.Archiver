using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record TextPromptResult(string Value);

public partial class TextPromptWindow : Window {

    private readonly Func<string, string?>? _validate;

    public TextPromptWindow() {
        this.InitializeComponent();
        this.Opened += (_, _) => {
            this.NameBox.Focus();
            this.NameBox.SelectAll();
        };
        this.NameBox.TextChanged += (_, _) => {
            if (this.ErrorText.IsVisible) {
                this.ErrorText.IsVisible = false;
            }
        };
    }

    public TextPromptWindow(string title, string prompt, string initial)
        : this(title, prompt, initial, null) {
    }

    public TextPromptWindow(
        string title,
        string prompt,
        string initial,
        Func<string, string?>? validate)
        : this() {
        this._validate = validate;
        this.Title = title;
        this.PromptText.Text = prompt;
        this.NameBox.Text = initial;
    }

    private void Ok_Click(object? sender, RoutedEventArgs e) {
        string value = this.NameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(value)) {
            this.ShowError(Loc.T("Dialogs.Prompt.EnterName"));
            return;
        }
        string? error = this._validate?.Invoke(value);
        if (error != null) {
            this.ShowError(error);
            return;
        }
        this.Close(new TextPromptResult(value));
    }

    private void ShowError(string message) {
        this.ErrorText.Text = message;
        this.ErrorText.IsVisible = true;
        this.NameBox.Focus();
        this.NameBox.SelectAll();
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
