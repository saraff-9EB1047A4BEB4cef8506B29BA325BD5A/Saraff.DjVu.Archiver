using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.VirtualFileSystem;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class MountWindow : Window {

    private readonly string archivePath;
    private readonly MountService service;
    private IReadOnlyList<MountStatus> mounts = Array.Empty<MountStatus>();
    private bool busy;

    public MountWindow() {
        this.InitializeComponent();
        this.archivePath = "";
        this.service = null!;
    }

    public MountWindow(string archivePath, MountService service) {
        this.InitializeComponent();
        this.archivePath = archivePath ?? "";
        this.service = service ?? throw new ArgumentNullException(nameof(service));
        this.Title = Loc.T("Dialogs.Mount.Title");
        this.ArchiveText.Text = Loc.F("Dialogs.Mount.Archive", this.archivePath);
        this.MountPointLabel.Text = Loc.T("Dialogs.Mount.MountPoint");
        this.ViewLabel.Text = Loc.T("Dialogs.Mount.View");
        this.FormatLabel.Text = Loc.T("Dialogs.Mount.Format");
        this.DpiLabel.Text = Loc.T("Dialogs.Mount.Dpi");
        this.WritableBox.Content = Loc.T("Dialogs.Mount.Writable");
        this.AllowDeleteBox.Content = Loc.T("Dialogs.Mount.AllowDelete");
        this.ConflictLabel.Text = Loc.T("Dialogs.Mount.Conflict");
        this.ConflictBox.ItemsSource = new[] {
            Loc.T("Dialogs.Mount.ConflictError"),
            Loc.T("Dialogs.Mount.ConflictReplace"),
        };
        this.ConflictBox.SelectedIndex = 0;
        this.WritableBox.IsChecked = false;
        this.AllowDeleteBox.IsChecked = false;
        this.MountButton.Content = Loc.T("Dialogs.Mount.Mount");
        this.UnmountButton.Content = Loc.T("Dialogs.Mount.Unmount");
        this.ActiveLabel.Text = Loc.T("Dialogs.Mount.Active");
        this.NoMountsText.Text = Loc.T("Dialogs.Mount.None");
        this.ViewBox.ItemsSource = new[] {
            Loc.T("Dialogs.Mount.ViewDjVu"),
            Loc.T("Dialogs.Mount.ViewOriginal"),
            Loc.T("Dialogs.Mount.ViewRendered"),
        };
        this.ViewBox.SelectedIndex = 0;
        this.FormatBox.ItemsSource = new[] { "PNG", "JPEG", "TIFF", "BMP", "WebP" };
        this.FormatBox.SelectedIndex = -1;
        this.MountPointBox.Watermark = Loc.T("Dialogs.Mount.AutoMountPoint");
        if (OperatingSystem.IsWindows()) {
            this.AttributionText.Text = "WinFsp - Windows File System Proxy, Copyright (C) Bill Zissimopoulos";
        } else {
            this.AttributionText.IsVisible = false;
        }
        this.UpdateOptionControls();
        this.RefreshMounts();
    }

    private void ViewBox_SelectionChanged(object? sender, SelectionChangedEventArgs e) {
        this.UpdateOptionControls();
    }

    private void WritableBox_Click(object? sender, RoutedEventArgs e) {
        if (this.WritableBox.IsChecked == true) {
            this.ViewBox.SelectedIndex = 1;
        }
        this.UpdateOptionControls();
    }

    private void UpdateOptionControls() {
        bool writable = this.WritableBox.IsChecked == true;
        bool rendered = this.ViewBox.SelectedIndex == 2;
        bool needsDpi = this.ViewBox.SelectedIndex is 1 or 2;
        this.ViewBox.IsEnabled = !writable && !this.busy;
        this.FormatBox.IsEnabled = rendered && !writable && !this.busy;
        this.FormatLabel.IsEnabled = rendered && !writable && !this.busy;
        this.DpiBox.IsEnabled = needsDpi && !this.busy;
        this.DpiLabel.IsEnabled = needsDpi && !this.busy;
        this.AllowDeleteBox.IsEnabled = writable && !this.busy;
        this.ConflictBox.IsEnabled = writable && !this.busy;
        this.ConflictLabel.IsEnabled = writable && !this.busy;
    }

    private async void Mount_Click(object? sender, RoutedEventArgs e) {
        if (this.busy) {
            return;
        }
        this.ShowError(null);
        int viewIndex = this.ViewBox.SelectedIndex;
        MountView view = viewIndex switch {
            1 => MountView.Original,
            2 => MountView.Rendered,
            _ => MountView.DjVu,
        };
        MountImageFormat? format = null;
        if (view == MountView.Rendered) {
            if (this.FormatBox.SelectedIndex < 0) {
                this.ShowError(Loc.T("Dialogs.Mount.NeedFormat"));
                return;
            }
            format = this.FormatBox.SelectedIndex switch {
                0 => MountImageFormat.Png,
                1 => MountImageFormat.Jpeg,
                2 => MountImageFormat.Tiff,
                3 => MountImageFormat.Bmp,
                4 => MountImageFormat.WebP,
                _ => MountImageFormat.Png,
            };
        }
        int? dpi = null;
        if (view is MountView.Original or MountView.Rendered) {
            string text = this.DpiBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(text)) {
                this.ShowError(Loc.T("Dialogs.Mount.NeedDpi"));
                return;
            }
            if (!int.TryParse(text, out int value) || value < 25 || value > 6000) {
                this.ShowError(Loc.T("Dialogs.Mount.InvalidDpi"));
                return;
            }
            dpi = value;
        }
        bool writable = this.WritableBox.IsChecked == true;
        if (writable) {
            view = MountView.Original;
            format = null;
        }
        string? mountPoint = this.MountPointBox.Text?.Trim();
        var options = new MountOptions {
            ArchivePath = this.archivePath,
            MountPoint = string.IsNullOrEmpty(mountPoint) ? null : mountPoint,
            View = view,
            Format = format,
            Dpi = dpi,
            Writable = writable,
            AllowDelete = writable && this.AllowDeleteBox.IsChecked == true,
            ConflictPolicy = writable && this.ConflictBox.SelectedIndex == 1
                ? MountConflictPolicy.Replace
                : MountConflictPolicy.Error,
        };
        try {
            options.Validate();
        } catch (ArgumentException exception) {
            this.ShowError(exception.Message);
            return;
        }
        this.SetBusy(true);
        try {
            MountLease lease = await Task.Run(() => this.service.Mount(options));
            this.InfoText.Text = Loc.F(
                "Dialogs.Mount.Mounted",
                lease.Status.ArchivePath,
                lease.MountPoint);
            this.RefreshMounts();
        } catch (Exception exception) {
            this.ShowError(Loc.F("Dialogs.Mount.Error", exception.Message));
        } finally {
            this.SetBusy(false);
        }
    }

    private async void Unmount_Click(object? sender, RoutedEventArgs e) {
        if (this.busy) {
            return;
        }
        this.ShowError(null);
        MountStatus? target = null;
        if (this.MountList.SelectedIndex >= 0 && this.MountList.SelectedIndex < this.mounts.Count) {
            target = this.mounts[this.MountList.SelectedIndex];
        } else if (this.mounts.Count == 1) {
            target = this.mounts[0];
        }
        if (target == null) {
            this.ShowError(Loc.T("Dialogs.Mount.SelectToUnmount"));
            return;
        }
        this.SetBusy(true);
        try {
            bool unmounted = await Task.Run(
                () => this.service.UnmountAsync(target.MountPoint, System.Threading.CancellationToken.None));
            if (!unmounted) {
                this.ShowError(Loc.F("Dialogs.Mount.Error", target.MountPoint));
            } else {
                this.InfoText.Text = Loc.F("Dialogs.Mount.Unmounted", target.MountPoint);
            }
            this.RefreshMounts();
        } catch (Exception exception) {
            this.ShowError(Loc.F("Dialogs.Mount.Error", exception.Message));
        } finally {
            this.SetBusy(false);
        }
    }

    private void RefreshMounts() {
        this.mounts = this.service.List();
        this.MountList.ItemsSource = this.mounts.Select(FormatStatus).ToArray();
        this.MountList.IsVisible = this.mounts.Count > 0;
        this.NoMountsText.IsVisible = this.mounts.Count == 0;
        this.UnmountButton.IsEnabled = this.mounts.Count > 0 && !this.busy;
    }

    private static string FormatStatus(MountStatus status) {
        string details = "view=" + status.View;
        if (status.Dpi.HasValue) {
            details += ", dpi=" + status.Dpi.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(status.Format)) {
            details += ", format=" + status.Format;
        }
        details += status.IsReadOnly ? ", read-only" : ", read-write";
        if (status.IsStale) {
            details += ", stale";
        }
        if (!string.IsNullOrWhiteSpace(status.WriteError)) {
            details += ", write-error: " + status.WriteError;
        }
        return status.MountPoint + " ← " + status.ArchivePath + " [" + details + "]";
    }

    private void SetBusy(bool value) {
        this.busy = value;
        this.MountButton.IsEnabled = !value;
        this.UnmountButton.IsEnabled = !value && this.mounts.Count > 0;
        this.UpdateOptionControls();
    }

    private void ShowError(string? message) {
        this.ErrorText.Text = message ?? "";
        this.ErrorText.IsVisible = !string.IsNullOrWhiteSpace(message);
    }

    private void Close_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }
}
