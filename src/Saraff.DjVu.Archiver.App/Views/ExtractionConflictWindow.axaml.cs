using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Extraction;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record ExtractionConflictDialogResult(
    ExtractionConflictAction Action,
    string? FileName = null);

public partial class ExtractionConflictWindow : Window {

    private readonly Func<string, string?>? _validate;

    public ExtractionConflictWindow() {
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

    public ExtractionConflictWindow(
        string title,
        string message,
        string initial,
        bool allowOverwrite,
        Func<string, string?>? validate)
        : this() {
        this._validate = validate;
        this.Title = title;
        this.MessageText.Text = message;
        this.NameBox.Text = initial;
        this.OverwriteButton.IsVisible = allowOverwrite;
        this.OverwriteAllButton.IsVisible = allowOverwrite;
    }

    private void Rename_Click(object? sender, RoutedEventArgs e) {
        string value = this.NameBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(value)) {
            this.ShowError(Loc.T("Dialogs.Prompt.EnterFileName"));
            return;
        }
        string? error = this._validate?.Invoke(value);
        if (error != null) {
            this.ShowError(error);
            return;
        }
        this.Close(new ExtractionConflictDialogResult(
            ExtractionConflictAction.Rename,
            value));
    }

    private void Skip_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExtractionConflictDialogResult(ExtractionConflictAction.Skip));
    }

    private void SkipAll_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExtractionConflictDialogResult(ExtractionConflictAction.SkipAll));
    }

    private void Overwrite_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExtractionConflictDialogResult(ExtractionConflictAction.Overwrite));
    }

    private void OverwriteAll_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExtractionConflictDialogResult(ExtractionConflictAction.OverwriteAll));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(new ExtractionConflictDialogResult(ExtractionConflictAction.Cancel));
    }

    private void ShowError(string message) {
        this.ErrorText.Text = message;
        this.ErrorText.IsVisible = true;
        this.NameBox.Focus();
        this.NameBox.SelectAll();
    }
}
