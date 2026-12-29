using System;
using System.ComponentModel;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Printing;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class PageViewerWindow : Window {

    private const double MinZoomPercent = 10;
    private const double MaxZoomPercent = 400;

    private readonly MainWindowViewModel _viewModel;
    private readonly AppWindowComposition? _defaultComposition;
    private int? _zoomPercent;

    public PageViewerWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private PageViewerWindow(AppWindowComposition composition)
        : this(composition.ViewModel) {
        this._defaultComposition = composition;
    }

    public PageViewerWindow(MainWindowViewModel viewModel) {
        this._viewModel = viewModel;
        this.InitializeComponent();
        this.DataContext = viewModel;
        this.WindowState = WindowState.FullScreen;
        this._viewModel.PropertyChanged += this.ViewModel_PropertyChanged;
        this.AddHandler(
            InputElement.PointerWheelChangedEvent,
            this.ViewerScroll_PointerWheelChanged,
            RoutingStrategies.Tunnel);
        this.AddHandler(
            InputElement.KeyDownEvent,
            this.Viewer_KeyDown,
            RoutingStrategies.Tunnel);
        this.Opened += (_, _) => {
            this.WindowState = WindowState.FullScreen;
            this.UpdateImageSize();
            this.UpdatePageCounter();
        };
        this.Closed += (_, _) => {
            this._viewModel.PropertyChanged -= this.ViewModel_PropertyChanged;
            this._defaultComposition?.Dispose();
        };
        this.UpdateImageSize();
        this.UpdatePageCounter();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e) {
        if (e.PropertyName == nameof(MainWindowViewModel.Preview)) {
            this.ViewerScroll.Offset = default;
            this.UpdateImageSize();
        } else if (e.PropertyName is nameof(MainWindowViewModel.SelectedPage)
            or nameof(MainWindowViewModel.PageCount)) {
            this.UpdatePageCounter();
        }
    }

    private void UpdatePageCounter() {
        int count = this._viewModel.PageCount;
        int index = this._viewModel.SelectedPage is { } page ? page.PageIndex : -1;
        this.PageCounter.Text = count <= 0
            ? Loc.T("Viewer.NoPages")
            : index >= 0
                ? $"{index + 1} / {count}"
                : $"— / {count}";
        this.PreviousButton.IsEnabled = index > 0;
        this.NextButton.IsEnabled = index >= 0 && index < count - 1;
    }

    private void UpdateImageSize() {
        if (this._viewModel.Preview is not { } bitmap) {
            return;
        }
        if (this._zoomPercent is int percent) {
            double scale = percent / 100.0;
            this.ViewerScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
            this.ViewerScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            this.ViewerImage.Width = bitmap.PixelSize.Width * scale;
            this.ViewerImage.Height = bitmap.PixelSize.Height * scale;
            this.ZoomText.Text = percent + "%";
            return;
        }
        this.ViewerScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        this.ViewerScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
        double width = Math.Max(0, this.ViewerScroll.Bounds.Width - 16);
        double height = Math.Max(0, this.ViewerScroll.Bounds.Height - 76);
        if (width <= 0 || height <= 0) {
            this.ViewerImage.Width = double.NaN;
            this.ViewerImage.Height = double.NaN;
            this.ZoomText.Text = Loc.T("Viewer.Fit");
            return;
        }
        double ratio = (double)bitmap.PixelSize.Width / bitmap.PixelSize.Height;
        if (width / ratio > height) {
            width = height * ratio;
        } else {
            height = width / ratio;
        }
        this.ViewerImage.Width = width;
        this.ViewerImage.Height = height;
        this.ZoomText.Text = Loc.T("Viewer.Fit");
    }

    private double GetCurrentZoomPercent(Bitmap bitmap) {
        if (this._zoomPercent is int percent) {
            return percent;
        }
        if (this.ViewerImage.Bounds.Width > 0 && bitmap.PixelSize.Width > 0) {
            return this.ViewerImage.Bounds.Width / bitmap.PixelSize.Width * 100;
        }
        return 100;
    }

    private void ZoomAt(int percent, Point pointer) {
        Point imageOrigin = this.ViewerImage.TranslatePoint(default, this.ViewerScroll) ?? default;
        double oldWidth = Math.Max(1, this.ViewerImage.Bounds.Width);
        double oldHeight = Math.Max(1, this.ViewerImage.Bounds.Height);
        double relativeX = Math.Clamp((pointer.X - imageOrigin.X) / oldWidth, 0, 1);
        double relativeY = Math.Clamp((pointer.Y - imageOrigin.Y) / oldHeight, 0, 1);

        this._zoomPercent = percent;
        this.UpdateImageSize();

        Dispatcher.UIThread.Post(() => {
            Point origin = this.ViewerImage.TranslatePoint(default, this.ViewerScroll) ?? default;
            double newWidth = Math.Max(1, this.ViewerImage.Bounds.Width);
            double newHeight = Math.Max(1, this.ViewerImage.Bounds.Height);
            Vector current = this.ViewerScroll.Offset;
            double desiredLeft = pointer.X - relativeX * newWidth;
            double desiredTop = pointer.Y - relativeY * newHeight;
            this.ViewerScroll.Offset = new Vector(
                Math.Max(0, current.X + origin.X - desiredLeft),
                Math.Max(0, current.Y + origin.Y - desiredTop));
        }, DispatcherPriority.Loaded);
    }

    private void AdjustZoom(int direction) {
        if (this._viewModel.Preview is not { } bitmap) {
            return;
        }
        double current = this.GetCurrentZoomPercent(bitmap);
        double factor = direction > 0 ? 1.1 : 1 / 1.1;
        int next = (int)Math.Clamp(
            Math.Round(current * factor),
            MinZoomPercent,
            MaxZoomPercent);
        if (next == (int)Math.Round(current)) {
            return;
        }
        Point pointer = new(
            this.ViewerScroll.Bounds.Width / 2,
            this.ViewerScroll.Bounds.Height / 2);
        this.ZoomAt(next, pointer);
    }

    private void ViewerScroll_PointerWheelChanged(object? sender, PointerWheelEventArgs e) {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0) {
            return;
        }
        if (this._viewModel.Preview is not { } bitmap) {
            return;
        }
        e.Handled = true;
        Point pointer = e.GetPosition(this.ViewerScroll);
        double current = this.GetCurrentZoomPercent(bitmap);
        double factor = e.Delta.Y > 0 ? 1.1 : 1 / 1.1;
        int next = (int)Math.Clamp(
            Math.Round(current * factor),
            MinZoomPercent,
            MaxZoomPercent);
        if (next == (int)Math.Round(current)) {
            return;
        }
        this.ZoomAt(next, pointer);
    }

    private void Viewer_KeyDown(object? sender, KeyEventArgs e) {
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        if (e.Key == Key.P && e.KeyModifiers.HasFlag(KeyModifiers.Control)) {
            e.Handled = true;
            _ = this.RunPrintAsync();
            return;
        }
        switch (e.Key) {
            case Key.Escape:
            case Key.F11:
                e.Handled = true;
                this.Close();
                return;
            case Key.Left:
            case Key.PageUp:
                e.Handled = true;
                this.GoRelative(-1);
                return;
            case Key.Right:
            case Key.PageDown:
                e.Handled = true;
                this.GoRelative(1);
                return;
            case Key.Space:
                e.Handled = true;
                this.GoRelative(shift ? -1 : 1);
                return;
            case Key.Home:
                e.Handled = true;
                this.GoToPage(1);
                return;
            case Key.End:
                e.Handled = true;
                this.GoToPage(this._viewModel.PageCount);
                return;
            case Key.Add:
            case Key.OemPlus:
                e.Handled = true;
                this.AdjustZoom(1);
                return;
            case Key.Subtract:
            case Key.OemMinus:
                e.Handled = true;
                this.AdjustZoom(-1);
                return;
            case Key.D0:
            case Key.NumPad0:
                e.Handled = true;
                this.ResetZoom();
                return;
        }
    }

    private void GoRelative(int delta) {
        if (this._viewModel.SelectedPage is not { } page) {
            return;
        }
        this.GoToPage(page.PageIndex + 1 + delta);
    }

    private void GoToPage(int pageNumber) {
        if (pageNumber < 1 || pageNumber > this._viewModel.PageCount) {
            return;
        }
        if (this._viewModel.SelectedPage is { } page && page.PageIndex == pageNumber - 1) {
            return;
        }
        this._viewModel.GoToPage(pageNumber);
    }

    private void ResetZoom() {
        this._zoomPercent = null;
        this.ViewerScroll.Offset = default;
        this.UpdateImageSize();
    }

    private void Previous_Click(object? sender, RoutedEventArgs e) {
        this.GoRelative(-1);
    }

    private void Next_Click(object? sender, RoutedEventArgs e) {
        this.GoRelative(1);
    }

    private void Fit_Click(object? sender, RoutedEventArgs e) {
        this.ResetZoom();
    }

    private void Close_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }

    private void Print_Click(object? sender, RoutedEventArgs e) {
        _ = this.RunPrintAsync();
    }

    private async Task RunPrintAsync() {
        if (this._viewModel.PageCount <= 0
            || this._viewModel.SelectedPage is null
            || string.IsNullOrWhiteSpace(this._viewModel.ArchivePath)) {
            return;
        }
        if (!await this._viewModel.SavePendingForPrintAsync()) {
            return;
        }
        if (this._viewModel.PageCount <= 0
            || this._viewModel.SelectedPage is not { } refreshedPage
            || string.IsNullOrWhiteSpace(this._viewModel.ArchivePath)) {
            return;
        }
        var request = new PrintDialogRequest(
            this._viewModel.ArchivePath,
            this._viewModel.PageCount,
            refreshedPage.PageIndex,
            null,
            PrintInitialScope.CurrentPage);
        PrintDialogResult? result = await new PrintWindow(this._viewModel, request)
            .ShowDialog<PrintDialogResult?>(this);
        if (result == null
            || string.IsNullOrWhiteSpace(this._viewModel.ArchivePath)) {
            return;
        }
        await this._viewModel.PrintAsync(new ArchivePrintRequest {
            ArchivePath = this._viewModel.ArchivePath,
            PageIndices = result.PageIndices,
            PrinterName = result.PrinterName,
            Paper = result.Paper,
            Orientation = result.Orientation,
            PagesPerSheet = result.PagesPerSheet,
            Copies = result.Copies,
        });
    }

    private void ViewerScroll_SizeChanged(object? sender, SizeChangedEventArgs e) {
        this.UpdateImageSize();
    }
}
