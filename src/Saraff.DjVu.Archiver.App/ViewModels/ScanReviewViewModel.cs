using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed partial class ScanReviewPageViewModel : ObservableObject {

    private readonly ScanPageEditState _state;

    public ScanReviewPageViewModel(ScannedFile sourceFile, int position) {
        this.SourceFile = sourceFile;
        this.Position = position;
        this._state = new ScanPageEditState();
        this.width = 0;
        this.height = 0;
        this.dpi = 0;
    }

    public async Task LoadInfoAsync(int defaultDpi, CancellationToken cancellationToken = default) {
        try {
            ScanPageInfo info = await Task.Run(
                () => ScanPageEditor.ReadInfo(this.SourceFile.Path, defaultDpi, cancellationToken),
                cancellationToken).ConfigureAwait(true);
            if (cancellationToken.IsCancellationRequested) {
                return;
            }
            this.Width = info.Width;
            this.Height = info.Height;
            this.Dpi = info.Dpi;
        } catch (OperationCanceledException) {
        } catch (Exception) {
        }
    }

    public ScannedFile SourceFile { get; }

    public string OriginalPath => this.SourceFile.Path;

    public string OriginalContentType => this.SourceFile.ContentType;

    public string OriginalSuggestedName => this.SourceFile.SuggestedName;

    public ScanPageEditState State => this._state;

    [ObservableProperty]
    private int position;

    [ObservableProperty]
    private int width;

    [ObservableProperty]
    private int height;

    [ObservableProperty]
    private int dpi;

    [ObservableProperty]
    private double brightness;

    [ObservableProperty]
    private double contrast;

    [ObservableProperty]
    private int rotationQuarterTurns;

    public bool IsModified => !this._state.IsIdentity;

    public string DisplayName {
        get {
            string text = Loc.F("ScanReview.Page", this.Position);
            if (this.Width > 0 && this.Height > 0) {
                text += " · " + this.Width.ToString(CultureInfo.InvariantCulture)
                    + "×" + this.Height.ToString(CultureInfo.InvariantCulture);
            }
            if (this.IsModified) {
                text += " · " + Loc.T("ScanReview.Modified");
            }
            return text;
        }
    }

    partial void OnBrightnessChanged(double value) {
        this._state.Brightness = value;
        this.NotifyStateChanged();
    }

    partial void OnContrastChanged(double value) {
        this._state.Contrast = value;
        this.NotifyStateChanged();
    }

    partial void OnRotationQuarterTurnsChanged(int value) {
        this._state.RotationQuarterTurns = value;
        this.NotifyStateChanged();
    }

    partial void OnPositionChanged(int value) {
        this.OnPropertyChanged(nameof(this.DisplayName));
    }

    partial void OnWidthChanged(int value) {
        this.OnPropertyChanged(nameof(this.DisplayName));
    }

    partial void OnHeightChanged(int value) {
        this.OnPropertyChanged(nameof(this.DisplayName));
    }

    public void Rotate(int delta) {
        int turns = ((this.RotationQuarterTurns + delta) % 4 + 4) % 4;
        this.RotationQuarterTurns = turns;
    }

    public void Reset() {
        this.RotationQuarterTurns = 0;
        this.Brightness = 0;
        this.Contrast = 0;
    }

    private void NotifyStateChanged() {
        this._state.Normalize();
        this.OnPropertyChanged(nameof(this.IsModified));
        this.OnPropertyChanged(nameof(this.DisplayName));
    }
}

public sealed record ScanReviewEditSnapshot(
    string SourcePath,
    string ContentType,
    string SuggestedName,
    ScanPageEditState State,
    int Position);

public sealed class ScanReviewViewModel : ObservableObject {

    private readonly int _defaultDpi;
    private ScanReviewPageViewModel? _selectedPage;
    private bool _isApplying;

    public ScanReviewViewModel(ScanCapture capture, int defaultDpi) {
        this.Capture = capture ?? throw new ArgumentNullException(nameof(capture));
        this._defaultDpi = defaultDpi > 0 ? defaultDpi : 300;
        int position = 1;
        foreach (ScannedFile file in capture.Files) {
            this.Pages.Add(new ScanReviewPageViewModel(file, position++));
        }
        this.SelectedPage = this.Pages.FirstOrDefault();
    }

    public ScanCapture Capture { get; }

    public ObservableCollection<ScanReviewPageViewModel> Pages { get; } = new();

    public async Task LoadPageInfoAsync(CancellationToken cancellationToken = default) {
        await Task.WhenAll(
            this.Pages.Select(page => page.LoadInfoAsync(this._defaultDpi, cancellationToken)))
            .ConfigureAwait(true);
    }

    public ScanReviewPageViewModel? SelectedPage {
        get => this._selectedPage;
        set {
            if (ReferenceEquals(this._selectedPage, value)) {
                return;
            }
            this._selectedPage = value;
            this.OnPropertyChanged();
        }
    }

    public bool CanConfirm => this.Pages.Count != 0 && !this._isApplying;

    public bool CanCancel => !this._isApplying;

    public bool IsEditingEnabled => !this._isApplying;

    public void SetApplying(bool applying) {
        if (this._isApplying == applying) {
            return;
        }
        this._isApplying = applying;
        this.OnPropertyChanged(nameof(this.CanConfirm));
        this.OnPropertyChanged(nameof(this.CanCancel));
        this.OnPropertyChanged(nameof(this.IsEditingEnabled));
    }

    public void RotateLeft() {
        if (this._isApplying) {
            return;
        }
        this.SelectedPage?.Rotate(-1);
    }

    public void RotateRight() {
        if (this._isApplying) {
            return;
        }
        this.SelectedPage?.Rotate(1);
    }

    public void ResetSelected() {
        if (this._isApplying) {
            return;
        }
        this.SelectedPage?.Reset();
    }

    public void RemoveSelected() {
        if (this._isApplying || this.SelectedPage == null) {
            return;
        }
        int index = this.Pages.IndexOf(this.SelectedPage);
        this.Pages.Remove(this.SelectedPage);
        this.RenumberPages();
        if (this.Pages.Count == 0) {
            this.SelectedPage = null;
        } else {
            this.SelectedPage = this.Pages[Math.Min(index, this.Pages.Count - 1)];
        }
        this.OnPropertyChanged(nameof(this.CanConfirm));
    }

    public void MoveSelectedUp() {
        this.MoveSelected(-1);
    }

    public void MoveSelectedDown() {
        this.MoveSelected(1);
    }

    public bool MoveSelected(int delta) {
        if (this._isApplying) {
            return false;
        }
        ScanReviewPageViewModel? page = this.SelectedPage;
        if (page == null) {
            return false;
        }
        int index = this.Pages.IndexOf(page);
        int target = index + delta;
        if (target < 0 || target >= this.Pages.Count || index < 0) {
            return false;
        }
        this.Pages.Move(index, target);
        this.RenumberPages();
        this.SelectedPage = page;
        return true;
    }

    public IReadOnlyList<ScanReviewEditSnapshot> CaptureEdits() {
        var result = new List<ScanReviewEditSnapshot>(this.Pages.Count);
        for (int index = 0; index < this.Pages.Count; index++) {
            ScanReviewPageViewModel page = this.Pages[index];
            result.Add(new ScanReviewEditSnapshot(
                page.OriginalPath,
                page.OriginalContentType,
                page.OriginalSuggestedName,
                page.State.Clone(),
                index + 1));
        }
        return result;
    }

    public ScannedFile[] ApplyEdits(CancellationToken cancellationToken = default) {
        return this.ApplyEdits(this.CaptureEdits(), cancellationToken);
    }

    public ScannedFile[] ApplyEdits(
        IReadOnlyList<ScanReviewEditSnapshot> snapshot,
        CancellationToken cancellationToken = default) {

        if (snapshot == null || snapshot.Count == 0) {
            throw new InvalidOperationException(Loc.T("Scan.Status.NoPages"));
        }
        var result = new List<ScannedFile>(snapshot.Count);
        string finalDirectory = Path.Combine(this.Capture.TemporaryDirectory, "confirmed");
        if (Directory.Exists(finalDirectory)) {
            Directory.Delete(finalDirectory, recursive: true);
        }
        Directory.CreateDirectory(finalDirectory);
        for (int index = 0; index < snapshot.Count; index++) {
            cancellationToken.ThrowIfCancellationRequested();
            ScanReviewEditSnapshot page = snapshot[index];
            string position = (index + 1).ToString("D4", CultureInfo.InvariantCulture);
            string path;
            string contentType;
            string suggestedName;
            if (!page.State.IsIdentity) {
                string extension = ".tif";
                suggestedName = "page-" + position + extension;
                path = Path.Combine(finalDirectory, suggestedName);
                ScanPageEditor.Materialize(
                    page.SourcePath,
                    page.State,
                    path,
                    defaultDpi: this._defaultDpi,
                    cancellationToken);
                contentType = "image/tiff";
            } else {
                string extension = Path.GetExtension(page.SourcePath);
                if (string.IsNullOrWhiteSpace(extension)) {
                    extension = ".img";
                }
                suggestedName = "page-" + position + extension;
                path = Path.Combine(finalDirectory, suggestedName);
                File.Copy(page.SourcePath, path, overwrite: false);
                contentType = page.ContentType;
            }
            result.Add(new ScannedFile(path, contentType, suggestedName, index + 1));
        }
        this.Capture.ReplaceFiles(result);
        return result.ToArray();
    }

    private void RenumberPages() {
        for (int index = 0; index < this.Pages.Count; index++) {
            this.Pages[index].Position = index + 1;
        }
    }
}
