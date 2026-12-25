using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Compression;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class ProfilesWindow : Window {

    private readonly CompressionProfileStore _store;
    private readonly AppWindowComposition? _defaultComposition;

    private CompressionProfileStore Store => this._store;

    public ProfilesWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private ProfilesWindow(AppWindowComposition composition)
        : this(composition.Dependencies.ProfileStore) {
        this._defaultComposition = composition;
        this.Closed += (_, _) => this._defaultComposition?.Dispose();
    }

    public ProfilesWindow(CompressionProfileStore store) {
        this._store = store ?? throw new ArgumentNullException(nameof(store));
        this.InitializeComponent();
        this.Reload();
    }

    private void Reload() {
        IReadOnlyList<CompressionProfile> custom = this.Store.Custom;
        this.ProfilesList.ItemsSource = custom;
        this.ProfilesList.SelectedIndex = custom.Count == 0 ? -1 : 0;
        if (custom.Count == 0) {
            this.ClearEditor();
        }
    }

    private void Profile_Selected(object? sender, SelectionChangedEventArgs e) {
        if (this.ProfilesList.SelectedItem is CompressionProfile profile) {
            this.NameBox.Text = profile.Name;
            this.DisplayNameBox.Text = profile.DisplayName;
            this.DescriptionBox.Text = profile.Description;
            this.QualityBox.Value = profile.Quality;
            this.LossLevelBox.Value = profile.LossLevel;
            this.PaletteBox.Value = profile.PaletteColors;
            this.LosslessBox.IsChecked = profile.Lossless;
            this.CleanBox.IsChecked = profile.Clean;
            this.ErrorText.Text = "";
        }
    }

    private void New_Click(object? sender, RoutedEventArgs e) {
        this.ProfilesList.SelectedItem = null;
        this.ClearEditor();
        this.NameBox.Text = "custom-profile";
        this.DisplayNameBox.Text = Loc.T("Profiles.NewName");
        this.QualityBox.Value = 75;
        this.LossLevelBox.Value = 0;
        this.PaletteBox.Value = 8;
        this.LosslessBox.IsChecked = true;
        this.CleanBox.IsChecked = false;
        this.NameBox.Focus();
    }

    private void Save_Click(object? sender, RoutedEventArgs e) {
        this.ErrorText.Text = "";
        var profile = new CompressionProfile(
            this.NameBox.Text?.Trim() ?? "",
            this.DisplayNameBox.Text?.Trim() ?? "",
            this.DescriptionBox.Text?.Trim() ?? "",
            this.LosslessBox.IsChecked == true,
            (int)(this.QualityBox.Value ?? 75),
            (int)(this.LossLevelBox.Value ?? 0),
            this.CleanBox.IsChecked == true,
            (int)(this.PaletteBox.Value ?? 8));
        if (!CompressionProfileStore.TryValidate(profile, out string? error)) {
            this.ErrorText.Text = error ?? Loc.T("Profiles.Invalid");
            return;
        }
        try {
            this.Store.AddOrUpdate(profile);
            this.Store.Save();
            string selected = profile.Name;
            this.Reload();
            CompressionProfile? item = this.Store.Custom.FirstOrDefault(
                candidate => string.Equals(candidate.Name, selected, StringComparison.OrdinalIgnoreCase));
            this.ProfilesList.SelectedItem = item;
        } catch (Exception exception) {
            this.ErrorText.Text = Loc.F("Profiles.SaveFailed", exception.Message);
        }
    }

    private void Delete_Click(object? sender, RoutedEventArgs e) {
        if (this.ProfilesList.SelectedItem is not CompressionProfile profile) {
            return;
        }
        try {
            this.Store.Remove(profile.Name);
            this.Store.Save();
            this.Reload();
        } catch (Exception exception) {
            this.ErrorText.Text = Loc.F("Profiles.DeleteFailed", exception.Message);
        }
    }

    private void Close_Click(object? sender, RoutedEventArgs e) {
        this.Close();
    }

    private void ClearEditor() {
        this.NameBox.Text = "";
        this.DisplayNameBox.Text = "";
        this.DescriptionBox.Text = "";
        this.QualityBox.Value = 75;
        this.LossLevelBox.Value = 0;
        this.PaletteBox.Value = 8;
        this.LosslessBox.IsChecked = false;
        this.CleanBox.IsChecked = false;
    }
}
