using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Printing;

namespace Saraff.DjVu.Archiver.App.Views;

public enum PrintInitialScope {
    CurrentPage,
    SelectedPages,
    Range,
    All,
}

public sealed record PrintDialogRequest(
    string ArchivePath,
    int PageCount,
    int? CurrentPageIndex,
    IReadOnlyList<int>? SelectedPageIndices,
    PrintInitialScope InitialScope);

public sealed record PrintDialogResult(
    string PrinterName,
    PaperFormat Paper,
    PrintOrientation Orientation,
    int PagesPerSheet,
    int Copies,
    IReadOnlyList<int> PageIndices);

public partial class PrintWindow : Window {

    private const double PreviewScale = 2.0;
    private const int PreviewThumbnailSize = 600;

    private readonly MainWindowViewModel _viewModel;
    private readonly IArchivePrintService _printService;
    private readonly PrintDialogRequest _request;
    private readonly AppWindowComposition? _defaultComposition;
    private readonly Dictionary<int, PrintLayoutPage> _layoutPageCache = new();
    private readonly Dictionary<int, Bitmap> _currentBitmaps = new();
    private bool _initializing = true;
    private bool _loadingPrinters;
    private CancellationTokenSource? _previewCancellation;
    private IReadOnlyList<PrintSheet>? _sheets;
    private int _currentSheet;
    private bool _hasPrinter;

    public PrintWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private PrintWindow(AppWindowComposition composition)
        : this(
            composition.ViewModel,
            new PrintDialogRequest("", 0, null, null, PrintInitialScope.All)) {
        this._defaultComposition = composition;
    }

    public PrintWindow(MainWindowViewModel viewModel, PrintDialogRequest request) {
        this._viewModel = viewModel ?? throw new ArgumentNullException(nameof(viewModel));
        this._request = request ?? throw new ArgumentNullException(nameof(request));
        this._printService = viewModel.ArchivePrintService;
        this.InitializeComponent();
        this.ConfigureScopeOptions();
        this.OrientationBox.SelectedIndex = 0;
        this.SheetsBox.SelectedIndex = 0;
        this.CopiesBox.Value = 1;
        this._initializing = false;
        this.CopiesBox.ValueChanged += (_, _) => {
            if (!this._initializing) {
                this.UpdateSummary();
            }
        };
        this.Closed += (_, _) => {
            this.CleanupPreview();
            this._defaultComposition?.Dispose();
        };
        _ = this.LoadPrintersAsync();
    }

    private void ConfigureScopeOptions() {
        int pageCount = Math.Max(0, this._request.PageCount);
        int? current = this._request.CurrentPageIndex;
        IReadOnlyList<int> selected = this._request.SelectedPageIndices ?? Array.Empty<int>();
        this.ScopeCurrent.Content = current is int currentIndex && currentIndex >= 0 && currentIndex < pageCount
            ? Loc.F("Print.ScopeCurrent", currentIndex + 1)
            : Loc.T("Print.ScopeCurrentPlain");
        this.ScopeCurrent.IsVisible = current is int value && value >= 0 && value < pageCount;
        this.ScopeSelected.Content = Loc.F("Print.ScopeSelected", selected.Count);
        this.ScopeSelected.IsVisible = selected.Count > 0;
        this.ScopeAll.Content = Loc.F("Print.ScopeAllCount", pageCount);
        this.ScopeRange.Content = Loc.T("Print.ScopeRange");
        if (current is int pageIndex && pageIndex >= 0 && pageIndex < pageCount) {
            this.RangeBox.Text = (pageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        PrintInitialScope scope = this._request.InitialScope;
        if (scope == PrintInitialScope.CurrentPage && !this.ScopeCurrent.IsVisible) {
            scope = PrintInitialScope.All;
        }
        if (scope == PrintInitialScope.SelectedPages && !this.ScopeSelected.IsVisible) {
            scope = PrintInitialScope.All;
        }
        switch (scope) {
            case PrintInitialScope.CurrentPage:
                this.ScopeCurrent.IsChecked = true;
                break;
            case PrintInitialScope.SelectedPages:
                this.ScopeSelected.IsChecked = true;
                break;
            case PrintInitialScope.Range:
                this.ScopeRange.IsChecked = true;
                break;
            default:
                this.ScopeAll.IsChecked = true;
                break;
        }
        this.RangeBox.IsEnabled = this.ScopeRange.IsChecked == true;
    }

    private async Task LoadPrintersAsync(string? preferredPrinter = null) {
        if (this._loadingPrinters) {
            return;
        }
        this._loadingPrinters = true;
        bool previousInitializing = this._initializing;
        bool previousPrinterEnabled = this.PrinterBox.IsEnabled;
        bool previousPaperEnabled = this.PaperBox.IsEnabled;
        this._initializing = true;
        this.PrinterBox.IsEnabled = false;
        this.PaperBox.IsEnabled = false;
        try {
            this.PrinterBox.Items.Clear();
            this.PaperBox.Items.Clear();
            this._hasPrinter = false;
            IReadOnlyList<PrinterInfo> printers;
            try {
                printers = await Task.Run(() => this._printService.ListPrinters());
            } catch (Exception exception) {
                this.ShowError(exception.Message);
                return;
            }
            if (printers.Count == 0) {
                string detail = await Task.Run(() => this._printService.Backend.AvailabilityDetail);
                this.ShowError(string.IsNullOrWhiteSpace(detail)
                    ? Loc.T("Print.ErrorNoPrinters")
                    : Loc.F("Print.ErrorNoPrintersDetail", detail));
                return;
            }
            PrinterInfo? defaultPrinter = null;
            try {
                defaultPrinter = await Task.Run(() => this._printService.GetDefaultPrinter());
            } catch {
            }
            int selectedIndex = 0;
            for (int i = 0; i < printers.Count; i++) {
                PrinterInfo printer = printers[i];
                this.PrinterBox.Items.Add(new ComboBoxItem {
                    Content = printer.Name,
                    Tag = printer.Name,
                });
                if (!string.IsNullOrWhiteSpace(preferredPrinter)
                    && string.Equals(printer.Name, preferredPrinter, StringComparison.OrdinalIgnoreCase)) {
                    selectedIndex = i;
                } else if (string.IsNullOrWhiteSpace(preferredPrinter)) {
                    if (defaultPrinter != null
                        && string.Equals(printer.Name, defaultPrinter.Name, StringComparison.OrdinalIgnoreCase)) {
                        selectedIndex = i;
                    } else if (printer.IsDefault && selectedIndex == 0 && (defaultPrinter == null)) {
                        selectedIndex = i;
                    }
                }
            }
            this.PrinterBox.SelectedIndex = selectedIndex;
            this._hasPrinter = true;
            string? printerName = this.GetSelectedPrinterName();
            await this.LoadPaperFormatsAsync(printerName);
        } finally {
            this.PrinterBox.IsEnabled = previousPrinterEnabled;
            this.PaperBox.IsEnabled = previousPaperEnabled;
            this._initializing = previousInitializing;
            this._loadingPrinters = false;
        }
        this.ResetPreviewState();
        _ = this.RefreshStateAsync();
    }

    private async Task LoadPaperFormatsAsync(string? printerName) {
        bool previous = this._initializing;
        bool previousPrinterEnabled = this.PrinterBox.IsEnabled;
        bool previousPaperEnabled = this.PaperBox.IsEnabled;
        this._initializing = true;
        this.PrinterBox.IsEnabled = false;
        this.PaperBox.IsEnabled = false;
        try {
            this.PaperBox.Items.Clear();
            if (string.IsNullOrWhiteSpace(printerName)) {
                return;
            }
            IReadOnlyList<PaperFormat> formats = PaperFormats.Standard;
            PaperFormat? defaultPaper = null;
            try {
                (formats, defaultPaper) = await Task.Run(() => {
                    IReadOnlyList<PaperFormat> listed;
                    try {
                        listed = this._printService.ListPaperFormats(printerName);
                    } catch {
                        listed = PaperFormats.Standard;
                    }
                    if (listed.Count == 0) {
                        listed = PaperFormats.Standard;
                    }
                    PaperFormat? fallback = null;
                    try {
                        fallback = this._printService.GetDefaultPaperFormat(printerName);
                    } catch {
                    }
                    return (listed, fallback);
                });
            } catch {
                formats = PaperFormats.Standard;
                defaultPaper = null;
            }
            int selectedIndex = 0;
            for (int i = 0; i < formats.Count; i++) {
                PaperFormat format = formats[i];
                this.PaperBox.Items.Add(new ComboBoxItem {
                    Content = format.Name,
                    Tag = format,
                });
                if (defaultPaper != null
                    && string.Equals(format.Id, defaultPaper.Id, StringComparison.OrdinalIgnoreCase)) {
                    selectedIndex = i;
                }
            }
            this.PaperBox.SelectedIndex = selectedIndex;
        } finally {
            this.PrinterBox.IsEnabled = previousPrinterEnabled;
            this.PaperBox.IsEnabled = previousPaperEnabled;
            this._initializing = previous;
        }
    }

    private string? GetSelectedPrinterName() {
        return (this.PrinterBox.SelectedItem as ComboBoxItem)?.Tag as string;
    }

    private PaperFormat? GetSelectedPaper() {
        return (this.PaperBox.SelectedItem as ComboBoxItem)?.Tag as PaperFormat;
    }

    private PrintOrientation GetSelectedOrientation() {
        string? tag = (this.OrientationBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return tag switch {
            "portrait" => PrintOrientation.Portrait,
            "landscape" => PrintOrientation.Landscape,
            _ => PrintOrientation.Auto,
        };
    }

    private int GetPagesPerSheet() {
        string? tag = (this.SheetsBox.SelectedItem as ComboBoxItem)?.Tag as string;
        return int.TryParse(tag, out int value) && PrintLayoutOptions.IsSupportedPagesPerSheet(value)
            ? value
            : 1;
    }

    private int GetCopies() {
        return (int)Math.Clamp(this.CopiesBox.Value ?? 1, ArchivePrintService.MinCopies, ArchivePrintService.MaxCopies);
    }

    private async void Printer_Changed(object? sender, SelectionChangedEventArgs e) {
        if (this._initializing) {
            return;
        }
        string? printerName = this.GetSelectedPrinterName();
        await this.LoadPaperFormatsAsync(printerName);
        this.ResetPreviewState();
        _ = this.RefreshStateAsync();
    }

    private async void RefreshPrinters_Click(object? sender, RoutedEventArgs e) {
        await this.LoadPrintersAsync(this.GetSelectedPrinterName());
    }

    private void Setting_Changed(object? sender, SelectionChangedEventArgs e) {
        if (this._initializing) {
            return;
        }
        _ = this.RefreshStateAsync();
    }

    private void Scope_Changed(object? sender, RoutedEventArgs e) {
        if (this._initializing) {
            return;
        }
        this.RangeBox.IsEnabled = this.ScopeRange.IsChecked == true;
        _ = this.RefreshStateAsync();
    }

    private void Range_Changed(object? sender, TextChangedEventArgs e) {
        if (this._initializing) {
            return;
        }
        _ = this.RefreshStateAsync();
    }

    private bool TryResolvePageIndices(out IReadOnlyList<int> indices, out string? error) {
        indices = Array.Empty<int>();
        error = null;
        int pageCount = Math.Max(0, this._request.PageCount);
        if (pageCount <= 0) {
            error = Loc.T("Print.ErrorNoPages");
            return false;
        }
        if (this.ScopeCurrent.IsChecked == true) {
            if (this._request.CurrentPageIndex is int current
                && current >= 0
                && current < pageCount) {
                indices = new[] { current };
                return true;
            }
            error = Loc.T("Print.ErrorNoCurrentPage");
            return false;
        }
        if (this.ScopeSelected.IsChecked == true) {
            IReadOnlyList<int> selected = (this._request.SelectedPageIndices ?? Array.Empty<int>())
                .Where(index => index >= 0 && index < pageCount)
                .Distinct()
                .OrderBy(index => index)
                .ToArray();
            if (selected.Count == 0) {
                error = Loc.T("Print.ErrorNoPages");
                return false;
            }
            indices = selected;
            return true;
        }
        if (this.ScopeRange.IsChecked == true) {
            string text = this.RangeBox.Text?.Trim() ?? "";
            if (text.Length == 0) {
                error = Loc.T("Print.ErrorRangeEmpty");
                return false;
            }
            if (!PageSelectionParser.TryParse(text, out IReadOnlyList<int>? parsed, out _)) {
                error = Loc.T("Print.ErrorRangeInvalid");
                return false;
            }
            if (parsed == null) {
                indices = Enumerable.Range(0, pageCount).ToArray();
                return true;
            }
            foreach (int index in parsed) {
                if (index < 0 || index >= pageCount) {
                    error = Loc.F("Print.ErrorRangeOutOfBounds", index + 1, pageCount);
                    return false;
                }
            }
            if (parsed.Count == 0) {
                error = Loc.T("Print.ErrorRangeEmpty");
                return false;
            }
            indices = parsed;
            return true;
        }
        indices = Enumerable.Range(0, pageCount).ToArray();
        return true;
    }

    private async Task RefreshStateAsync() {
        this._previewCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        this._previewCancellation = cancellation;
        CancellationToken token = cancellation.Token;
        if (this._initializing || !this._hasPrinter) {
            this.ShowError(Loc.T("Print.ErrorNoPrinter"));
            return;
        }
        if (!this.TryResolvePageIndices(out IReadOnlyList<int> indices, out string? error)) {
            this.ShowError(error);
            return;
        }
        string? printerName = this.GetSelectedPrinterName();
        PaperFormat? paper = this.GetSelectedPaper();
        if (string.IsNullOrWhiteSpace(printerName)) {
            this.ShowError(Loc.T("Print.ErrorNoPrinter"));
            return;
        }
        if (paper == null) {
            this.ShowError(Loc.T("Print.ErrorNoPaper"));
            return;
        }
        this.ErrorText.IsVisible = false;
        this.ErrorText.Text = "";
        this.PrintButton.IsEnabled = false;
        try {
            await Task.Delay(80, token);
            IReadOnlyList<int> missing = indices.Where(index => !this._layoutPageCache.ContainsKey(index)).ToArray();
            if (missing.Count > 0) {
                IReadOnlyList<PrintLayoutPage> loaded = await this._viewModel.ReadPrintLayoutPagesAsync(missing, token);
                token.ThrowIfCancellationRequested();
                foreach (PrintLayoutPage layoutPage in loaded) {
                    this._layoutPageCache[layoutPage.PageIndex] = layoutPage;
                }
            }
            token.ThrowIfCancellationRequested();
            var layoutPages = new List<PrintLayoutPage>(indices.Count);
            foreach (int index in indices) {
                layoutPages.Add(this._layoutPageCache.TryGetValue(index, out PrintLayoutPage? page)
                    ? page
                    : new PrintLayoutPage(index, 210, 297));
            }
            var options = new PrintLayoutOptions {
                Paper = paper,
                Orientation = this.GetSelectedOrientation(),
                PagesPerSheet = this.GetPagesPerSheet(),
            };
            IReadOnlyList<PrintSheet> sheets = PrintLayoutEngine.Calculate(layoutPages, options);
            token.ThrowIfCancellationRequested();
            this._sheets = sheets;
            this._currentSheet = Math.Clamp(this._currentSheet, 0, Math.Max(0, sheets.Count - 1));
            this.UpdateSummary();
            this.PrintButton.IsEnabled = sheets.Count > 0;
            if (sheets.Count == 0) {
                this.ShowError(Loc.T("Print.ErrorNoPages"));
                return;
            }
            await this.RenderCurrentSheetAsync(token);
        } catch (OperationCanceledException) {
        } catch (Exception exception) {
            if (!token.IsCancellationRequested) {
                this._sheets = null;
                this.ShowError(exception.Message);
            }
        }
    }

    private void ResetPreviewState() {
        this._sheets = null;
        this._currentSheet = 0;
        this.ClearPreviewBitmap();
        this.PreviewCanvas.Children.Clear();
        this.SheetLabel.Text = "";
        this.PreviousSheetButton.IsEnabled = false;
        this.NextSheetButton.IsEnabled = false;
        this.SummaryText.Text = "";
    }

    private async Task RenderCurrentSheetAsync(CancellationToken token) {
        IReadOnlyList<PrintSheet>? sheets = this._sheets;
        if (sheets == null || sheets.Count == 0 || this._currentSheet < 0 || this._currentSheet >= sheets.Count) {
            this.ClearPreviewBitmap();
            this.PreviewCanvas.Children.Clear();
            return;
        }
        PrintSheet sheet = sheets[this._currentSheet];
        this.SheetLabel.Text = Loc.F("Print.SheetCounter", this._currentSheet + 1, sheets.Count);
        this.PreviousSheetButton.IsEnabled = this._currentSheet > 0;
        this.NextSheetButton.IsEnabled = this._currentSheet < sheets.Count - 1;
        var bitmaps = new Dictionary<int, Bitmap>();
        try {
            foreach (PrintPagePlacement placement in sheet.Pages) {
                token.ThrowIfCancellationRequested();
                Bitmap? bitmap = await this._viewModel.RenderPrintPreviewPageAsync(
                    placement.PageIndex,
                    PreviewThumbnailSize,
                    token);
                token.ThrowIfCancellationRequested();
                if (bitmap != null) {
                    bitmaps[placement.PageIndex] = bitmap;
                }
            }
        } catch (OperationCanceledException) {
            foreach (Bitmap bitmap in bitmaps.Values) {
                bitmap.Dispose();
            }
            throw;
        } catch (Exception exception) {
            foreach (Bitmap bitmap in bitmaps.Values) {
                bitmap.Dispose();
            }
            this.ShowError(exception.Message);
            return;
        }
        if (token.IsCancellationRequested) {
            foreach (Bitmap bitmap in bitmaps.Values) {
                bitmap.Dispose();
            }
            return;
        }
        this.ClearPreviewBitmap();
        this.PreviewCanvas.Children.Clear();
        this.PreviewCanvas.Width = sheet.WidthMm * PreviewScale;
        this.PreviewCanvas.Height = sheet.HeightMm * PreviewScale;
        foreach (PrintPagePlacement placement in sheet.Pages) {
            if (!bitmaps.TryGetValue(placement.PageIndex, out Bitmap? bitmap)) {
                continue;
            }
            this._currentBitmaps[placement.PageIndex] = bitmap;
            var image = new Image {
                Source = bitmap,
                Stretch = Stretch.Fill,
                Width = placement.WidthMm * PreviewScale,
                Height = placement.HeightMm * PreviewScale,
            };
            Canvas.SetLeft(image, placement.XMm * PreviewScale);
            Canvas.SetTop(image, placement.YMm * PreviewScale);
            this.PreviewCanvas.Children.Add(image);
        }
        foreach (Bitmap bitmap in bitmaps.Values) {
            if (!this._currentBitmaps.ContainsValue(bitmap)) {
                bitmap.Dispose();
            }
        }
    }

    private void UpdateSummary() {
        if (this._sheets == null || this._sheets.Count == 0) {
            return;
        }
        int pages = this._sheets.Sum(sheet => sheet.Pages.Count);
        this.SummaryText.Text = Loc.F(
            "Print.Summary",
            pages,
            this._sheets.Count,
            this.GetSelectedPrinterName() ?? "",
            this.GetCopies());
    }

    private void PreviousSheet_Click(object? sender, RoutedEventArgs e) {
        if (this._sheets == null || this._currentSheet <= 0) {
            return;
        }
        this._currentSheet--;
        this.UpdateSheetNavigation();
        _ = this.RenderSheetOnlyAsync();
    }

    private void NextSheet_Click(object? sender, RoutedEventArgs e) {
        if (this._sheets == null || this._currentSheet >= this._sheets.Count - 1) {
            return;
        }
        this._currentSheet++;
        this.UpdateSheetNavigation();
        _ = this.RenderSheetOnlyAsync();
    }

    private void UpdateSheetNavigation() {
        this.SheetLabel.Text = this._sheets == null
            ? ""
            : Loc.F("Print.SheetCounter", this._currentSheet + 1, this._sheets.Count);
        this.PreviousSheetButton.IsEnabled = this._currentSheet > 0;
        this.NextSheetButton.IsEnabled = this._sheets != null && this._currentSheet < this._sheets.Count - 1;
    }

    private async Task RenderSheetOnlyAsync() {
        this._previewCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        this._previewCancellation = cancellation;
        try {
            await this.RenderCurrentSheetAsync(cancellation.Token);
        } catch (OperationCanceledException) {
        } catch (Exception exception) {
            this.ShowError(exception.Message);
        }
    }

    private void Print_Click(object? sender, RoutedEventArgs e) {
        if (!this._hasPrinter) {
            this.ShowError(Loc.T("Print.ErrorNoPrinter"));
            return;
        }
        string? printerName = this.GetSelectedPrinterName();
        PaperFormat? paper = this.GetSelectedPaper();
        if (string.IsNullOrWhiteSpace(printerName)) {
            this.ShowError(Loc.T("Print.ErrorNoPrinter"));
            return;
        }
        if (paper == null) {
            this.ShowError(Loc.T("Print.ErrorNoPaper"));
            return;
        }
        if (!this.TryResolvePageIndices(out IReadOnlyList<int> indices, out string? error)) {
            this.ShowError(error);
            return;
        }
        this.Close(new PrintDialogResult(
            printerName!,
            paper,
            this.GetSelectedOrientation(),
            this.GetPagesPerSheet(),
            this.GetCopies(),
            indices));
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) {
        this.Close(null);
    }

    private void ShowError(string? message) {
        this.ErrorText.Text = message ?? "";
        this.ErrorText.IsVisible = !string.IsNullOrWhiteSpace(message);
        this.SummaryText.Text = "";
        this.PrintButton.IsEnabled = false;
        this._sheets = null;
        this.UpdateSheetNavigation();
        this.ClearPreviewBitmap();
        this.PreviewCanvas.Children.Clear();
    }

    private void ClearPreviewBitmap() {
        this.PreviewCanvas.Children.Clear();
        foreach (Bitmap bitmap in this._currentBitmaps.Values) {
            bitmap.Dispose();
        }
        this._currentBitmaps.Clear();
    }

    private void CleanupPreview() {
        this._previewCancellation?.Cancel();
        this._previewCancellation = null;
        this.PreviewCanvas.Children.Clear();
        this.ClearPreviewBitmap();
    }
}
