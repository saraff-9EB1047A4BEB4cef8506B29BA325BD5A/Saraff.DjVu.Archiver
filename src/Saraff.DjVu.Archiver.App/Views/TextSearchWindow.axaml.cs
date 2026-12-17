using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Ocr;

namespace Saraff.DjVu.Archiver.App.Views;

public sealed record TextSearchResultItem(TextSearchMatch Match) {

    public string PageLabel => Match.PagePath.Length != 0
        ? Loc.F("TextSearch.PagePath", Match.PageIndex + 1, Match.PagePath)
        : Loc.F("TextSearch.Page", Match.PageIndex + 1);

    public string Snippet => Match.Snippet;
}

public partial class TextSearchWindow : Window {

    private readonly string _archivePath;
    private readonly string? _nodePath;
    private readonly Func<string, TextSearchOptions, CancellationToken, Task<IReadOnlyList<TextSearchMatch>>>? _searchAsync;
    private readonly CancellationTokenSource _cancellation = new();
    private bool _searching;

    public TextSearchWindow()
        : this("", null, null) {
    }

    public TextSearchWindow(
        string archivePath,
        string? nodePath,
        string? scopeLabel,
        Func<string, TextSearchOptions, CancellationToken, Task<IReadOnlyList<TextSearchMatch>>>? searchAsync = null) {

        this.InitializeComponent();
        this._archivePath = archivePath;
        this._nodePath = nodePath;
        this._searchAsync = searchAsync;
        this.ScopeSelectedLabel.Text = scopeLabel;
        this.ScopeAll.IsChecked = scopeLabel is null;
        this.ScopeAll.IsVisible = scopeLabel is not null;
        this.Closed += (_, _) => this._cancellation.Cancel();
        this.Opened += (_, _) => this.QueryBox.Focus();
    }

    private async void QueryBox_KeyDown(object? sender, KeyEventArgs e) {
        if (e.Key == Key.Enter) {
            e.Handled = true;
            await this.RunSearchAsync();
        }
    }

    private async void Search_Click(object? sender, RoutedEventArgs e) {
        await this.RunSearchAsync();
    }

    private async Task RunSearchAsync() {
        if (this._searching) {
            return;
        }
        string query = this.QueryBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(query)) {
            this.QueryBox.Focus();
            return;
        }
        this.ErrorMessage("");
        this._searching = true;
        this.SearchButton.IsEnabled = false;
        this.SummaryText.Text = Loc.T("TextSearch.Searching");
        this.ResultsList.IsVisible = false;
        this.OpenButton.IsEnabled = false;
        try {
            string? nodePath = this.ScopeAll.IsChecked == true ? null : this._nodePath;
            var options = new TextSearchOptions {
                NodePath = nodePath,
                CaseSensitive = this.CaseSensitiveBox.IsChecked == true,
                WholeWord = this.WholeWordBox.IsChecked == true,
            };
            IReadOnlyList<TextSearchMatch> matches = this._searchAsync != null
                ? await this._searchAsync(query, options, this._cancellation.Token)
                : await Task.Run(() => ArchiveTextService.Search(
                    this._archivePath,
                    query,
                    options,
                    this._cancellation.Token));
            if (this._cancellation.IsCancellationRequested) {
                return;
            }
            var items = matches.Select(match => new TextSearchResultItem(match)).ToArray();
            this.ResultsList.ItemsSource = items;
            this.ResultsList.IsVisible = items.Length != 0;
            if (items.Length != 0) {
                this.ResultsList.SelectedIndex = 0;
                this.OpenButton.IsEnabled = true;
            }
            this.SummaryText.Text = items.Length == 0
                ? Loc.T("TextSearch.NotFound")
                : Loc.F("TextSearch.Found", items.Length);
        } catch (OperationCanceledException) {
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            this.SummaryText.Text = "";
            this.ErrorMessage(exception.Message);
        } finally {
            this._searching = false;
            if (!this._cancellation.IsCancellationRequested) {
                this.SearchButton.IsEnabled = true;
            }
        }
    }

    private void ErrorMessage(string message) {
        if (!string.IsNullOrEmpty(message)) {
            this.SummaryText.Text = message;
        }
    }

    private void ResultsList_DoubleTapped(object? sender, TappedEventArgs e) {
        this.Complete();
    }

    private void Open_Click(object? sender, RoutedEventArgs e) {
        this.Complete();
    }

    private void Complete() {
        if (this.ResultsList.SelectedItem is TextSearchResultItem item) {
            this.Close(item.Match);
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }
}
