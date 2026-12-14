using System;
using Avalonia.Media.Imaging;
using Bitmap = Avalonia.Media.Imaging.Bitmap;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class PageItemViewModel : ObservableObject, IDisposable {

    public PageItemViewModel(ArchivePage page) {
        this.Page = page;
        this.PageIndex = page.PageIndex;
        this.Name = page.Name;
        this.Path = page.Path;
        this.PageLabel = "#" + (page.PageIndex + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public ArchivePage Page { get; }

    public int PageIndex { get; }

    public string Name { get; }

    public string Path { get; }

    public string PageLabel { get; }

    [ObservableProperty]
    private Bitmap? thumbnail;

    [ObservableProperty]
    private bool isThumbnailLoading;

    public void Dispose() {
        Bitmap? bitmap = this.Thumbnail;
        this.Thumbnail = null;
        bitmap?.Dispose();
    }
}
