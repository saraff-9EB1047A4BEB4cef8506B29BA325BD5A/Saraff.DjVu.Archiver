using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Batches multiple archive edits and saves them in a single pass.
/// </summary>
public sealed class ArchiveEditSession {

    private readonly ArchiveCreationOptions defaultOptions;
    private readonly ArchiveEditor.EditContext context;
    private readonly object syncRoot = new();
    private readonly List<SessionSnapshot> undoStack = new();
    private readonly List<SessionSnapshot> redoStack = new();
    private string savedSignature;
    private Dictionary<ArchivePage, byte[]> savedPages;
    private SessionSnapshot savedSnapshot;
    private volatile bool canUndo;
    private volatile bool canRedo;

    private ArchiveEditSession(
        ArchiveEditor.EditContext context,
        ArchiveCreationOptions defaultOptions) {

        this.context = context;
        this.defaultOptions = defaultOptions;
        this.ArchivePath = context.Info.Path;
        this.savedSignature = Signature(context.Tree);
        this.savedPages = new Dictionary<ArchivePage, byte[]>(context.Pages);
        this.savedSnapshot = this.CaptureSnapshot();
    }

    /// <summary>
    /// Gets the full path of the edited archive.
    /// </summary>
    public string ArchivePath { get; }

    /// <summary>
    /// Gets whether the session has edits that have not been saved yet.
    /// </summary>
    public bool HasUnsavedChanges { get; private set; }

    /// <summary>
    /// Gets whether an undo operation is available.
    /// </summary>
    public bool CanUndo => this.canUndo;

    /// <summary>
    /// Gets whether a redo operation is available.
    /// </summary>
    public bool CanRedo => this.canRedo;

    /// <summary>
    /// Gets the current archive information, including unsaved tree changes.
    /// </summary>
    public ArchiveInfo Info {
        get {
            lock (this.syncRoot) {
                return this.CreateInfo();
            }
        }
    }

    /// <summary>
    /// Gets the archive tree edited by the session.
    /// </summary>
    public ArchiveTree Tree {
        get {
            lock (this.syncRoot) {
                return this.context.Tree;
            }
        }
    }

    /// <summary>
    /// Opens an archive for batched editing.
    /// </summary>
    public static ArchiveEditSession Open(
        string archivePath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        options ??= new ArchiveCreationOptions();
        ArchiveEditor.EditContext context = ArchiveEditor.LoadContext(
            archivePath,
            options,
            cancellationToken,
            progress);
        return new ArchiveEditSession(context, options);
    }

    /// <summary>
    /// Adds pages from image or TIFF sources to the tree.
    /// </summary>
    public void AddPages(
        IReadOnlyList<string> sources,
        string? folderPath = null,
        string? beforePagePath = null,
        string? afterPagePath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.AddPagesCore(
                    this.context,
                    sources,
                    folderPath,
                    beforePagePath,
                    afterPagePath,
                    options ?? this.defaultOptions,
                    cancellationToken,
                    importedPageMap: null,
                    progress: progress);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Creates an empty folder in the tree.
    /// </summary>
    public void CreateFolder(string folderPath) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.CreateFolderCore(this.context, folderPath);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Renames a folder or page in the tree.
    /// </summary>
    public void Rename(string path, string newName) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.RenameCore(this.context, path, newName);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Moves a folder or page into a destination folder.
    /// </summary>
    public void Move(
        string path,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null) {

        this.MoveMany(new[] { path }, destinationFolderPath, beforePath, afterPath);
    }

    /// <summary>
    /// Moves a folder or page into a destination folder.
    /// </summary>
    public void Move(
        string path,
        string destinationFolderPath) {
        this.MoveMany(new[] { path }, destinationFolderPath, null, null);
    }

    /// <summary>
    /// Moves a folder or page into a destination folder relative to an anchor node.
    /// </summary>
    public void MoveRelative(
        string path,
        string destinationFolderPath,
        string? beforePath,
        string? afterPath) {

        this.MoveMany(new[] { path }, destinationFolderPath, beforePath, afterPath);
    }

    /// <summary>
    /// Atomically replaces an optional target node, moves the source node into the
    /// destination folder and optionally renames it.
    /// </summary>
    public void MoveReplacing(
        string path,
        string destinationFolderPath,
        string? newName = null,
        string? replacePath = null) {

        if (string.IsNullOrWhiteSpace(path)) {
            throw new ArgumentException("A source node path is required.", nameof(path));
        }
        if (replacePath != null
            && string.Equals(path, replacePath, StringComparison.Ordinal)) {
            throw new ArgumentException("The replacement target must differ from the source.", nameof(replacePath));
        }
        if (newName != null
            && (string.IsNullOrWhiteSpace(newName)
                || newName.IndexOf('/') >= 0
                || newName.IndexOf('\\') >= 0)) {
            throw new ArgumentException("The new name is not valid.", nameof(newName));
        }
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                if (replacePath != null) {
                    ArchiveEditor.RemoveCore(this.context, replacePath, keepPages: false);
                }
                ArchiveNode source = this.context.Tree.FindNode(path)
                    ?? throw new InvalidOperationException("The archive node was not found: " + path);
                string currentParentPath = source.Parent?.Path ?? "";
                if (!string.Equals(currentParentPath, destinationFolderPath ?? "", StringComparison.Ordinal)) {
                    ArchiveEditor.MoveManyCore(
                        this.context,
                        new[] { path },
                        destinationFolderPath ?? "",
                        beforePath: null,
                        afterPath: null);
                }
                if (newName != null
                    && !string.Equals(source.Name, newName, StringComparison.Ordinal)) {
                    ArchiveEditor.RenameCore(this.context, source.Path, newName);
                }
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Moves multiple folders and pages into a destination folder.
    /// </summary>
    public void MoveMany(
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null) {

        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.MoveManyCore(
                    this.context,
                    paths,
                    destinationFolderPath,
                    beforePath,
                    afterPath);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Removes a folder or page from the tree.
    /// </summary>
    public void Remove(string path, bool keepPages = false) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.RemoveCore(this.context, path, keepPages);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Removes multiple nodes atomically as one undoable mutation.
    /// </summary>
    public void RemoveMany(IReadOnlyList<string> paths, bool keepPages = false) {
        if (paths == null || paths.Count == 0) {
            throw new ArgumentException("At least one path is required.", nameof(paths));
        }
        lock (this.syncRoot) {
            var ordered = paths
                .Where(path => !string.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(path => path.Count(ch => ch == '/'))
                .ToList();
            var effective = new List<string>(ordered.Count);
            foreach (string path in ordered) {
                bool covered = effective.Any(parent => path.StartsWith(parent + "/", StringComparison.Ordinal));
                if (!covered) {
                    effective.Add(path);
                }
            }
            if (effective.Count == 0) {
                throw new ArgumentException("At least one path is required.", nameof(paths));
            }
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                foreach (string path in effective) {
                    ArchiveEditor.RemoveCore(this.context, path, keepPages);
                }
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Sets the rotation stored in the INFO chunk of a page without re-encoding it.
    /// </summary>
    public void SetPageRotation(string path, DjVuRotation rotation) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.SetPageRotationCore(this.context, path, rotation);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Sets the rotation stored in the INFO chunk of a page by its zero-based index.
    /// </summary>
    public void SetPageRotation(int pageIndex, DjVuRotation rotation) {
        lock (this.syncRoot) {
            ArchivePage page = this.FindPage(pageIndex);
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.SetPageRotationCore(this.context, page, rotation);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Rotates a page by 90 degrees without re-encoding it.
    /// </summary>
    public void RotatePage(string path, bool clockwise = true) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.RotatePageCore(this.context, path, clockwise);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Sets the display title of a page or folder without changing its path.
    /// </summary>
    public void SetNodeTitle(string path, string? title) {
        lock (this.syncRoot) {
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.SetNodeTitleCore(this.context, path, title);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Sets the display title of a page without changing its path.
    /// </summary>
    public void SetPageTitle(string path, string? title) {
        this.SetNodeTitle(path, title);
    }

    /// <summary>
    /// Sets the display title of a page by its zero-based index.
    /// </summary>
    public void SetPageTitle(int pageIndex, string? title) {
        lock (this.syncRoot) {
            ArchivePage page = this.FindPage(pageIndex);
            SessionSnapshot before = this.CaptureSnapshot();
            try {
                ArchiveEditor.SetNodeTitleCore(this.context, page.Path, title);
            } catch {
                this.RestoreSnapshot(before);
                throw;
            }
            this.CommitMutation(before);
        }
    }

    /// <summary>
    /// Reverts the most recent unsaved tree mutation.
    /// </summary>
    public bool Undo() {
        lock (this.syncRoot) {
            if (this.undoStack.Count == 0) {
                return false;
            }
            SessionSnapshot current = this.CaptureSnapshot();
            SessionSnapshot previous = this.undoStack[^1];
            this.undoStack.RemoveAt(this.undoStack.Count - 1);
            this.redoStack.Add(current);
            this.RestoreSnapshot(previous);
            this.UpdateDirtyState();
            this.UpdateHistoryFlags();
            return true;
        }
    }

    /// <summary>
    /// Reapplies the most recently undone tree mutation.
    /// </summary>
    public bool Redo() {
        lock (this.syncRoot) {
            if (this.redoStack.Count == 0) {
                return false;
            }
            SessionSnapshot current = this.CaptureSnapshot();
            SessionSnapshot next = this.redoStack[^1];
            this.redoStack.RemoveAt(this.redoStack.Count - 1);
            this.undoStack.Add(current);
            this.RestoreSnapshot(next);
            this.UpdateDirtyState();
            this.UpdateHistoryFlags();
            return true;
        }
    }

    /// <summary>
    /// Discards all pending changes and restores the last saved state.
    /// </summary>
    public bool DiscardChanges() {
        lock (this.syncRoot) {
            if (!this.HasUnsavedChanges && this.undoStack.Count == 0 && this.redoStack.Count == 0) {
                return false;
            }
            this.RestoreSnapshot(this.savedSnapshot);
            this.undoStack.Clear();
            this.redoStack.Clear();
            this.HasUnsavedChanges = false;
            this.UpdateHistoryFlags();
            return true;
        }
    }

    /// <summary>
    /// Renders a page using the current tree order, including unsaved edits.
    /// </summary>
    public DjVuBitmap RenderPage(
        int pageIndex,
        DjVuRenderOptions? options = null) {

        lock (this.syncRoot) {
            ArchivePage page = this.FindPage(pageIndex);
            if (this.context.Pages.TryGetValue(page, out byte[]? bytes)) {
                using var stream = new MemoryStream(bytes, writable: false);
                using DjVuDocument document = DjVuDocument.Open(stream);
                return document.RenderPage(0, options ?? new DjVuRenderOptions());
            }
            if (this.context.OriginalPageIndices.TryGetValue(page, out int originalIndex)) {
                using DjVuDocument document = DocumentAccess.Open(this.context.Info.Path);
                return document.RenderPage(originalIndex, options ?? new DjVuRenderOptions());
            }
            throw new InvalidOperationException("Page data is not available for: " + page.Path);
        }
    }

    /// <summary>
    /// Gets standalone single-page DjVu bytes for a page, including unsaved edits.
    /// </summary>
    public byte[] GetStandalonePageBytes(int pageIndex) {
        lock (this.syncRoot) {
            ArchivePage page = this.FindPage(pageIndex);
            return ArchiveEditor.GetEditablePageBytes(this.context, page, CancellationToken.None);
        }
    }

    /// <summary>
    /// Renders a page, including unsaved edits, into a raster format with the selected DPI.
    /// </summary>
    public void WriteRenderedPage(
        int pageIndex,
        Stream output,
        ArchivePageImageFormat format,
        int dpi,
        int jpegQuality = 90,
        CancellationToken cancellationToken = default) {

        if (output == null) {
            throw new ArgumentNullException(nameof(output));
        }
        if (dpi < 25 || dpi > 6000) {
            throw new ArgumentOutOfRangeException(nameof(dpi), "DPI must be between 25 and 6000.");
        }
        if (jpegQuality < 1 || jpegQuality > 100) {
            throw new ArgumentOutOfRangeException(nameof(jpegQuality), "JPEG quality must be between 1 and 100.");
        }
        lock (this.syncRoot) {
            cancellationToken.ThrowIfCancellationRequested();
            ArchivePage page = this.FindPage(pageIndex);
            if (format == ArchivePageImageFormat.Tiff) {
                byte[] bytes = ArchiveEditor.GetEditablePageBytes(this.context, page, cancellationToken);
                using var stream = new MemoryStream(bytes, writable: false);
                using DjVuDocument document = DjVuDocument.Open(stream);
                var converter = new DjVuToTiffConverter(new DjVuToTiffOptions { Dpi = dpi });
                converter.ConvertPage(
                    document,
                    0,
                    output,
                    new DjVuToTiffOptions {
                        Dpi = dpi,
                        Layout = TiffOutputLayout.Strips,
                    },
                    cancellationToken);
                return;
            }
            DjVuBitmap bitmap = this.RenderPage(pageIndex, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
                Dpi = dpi,
                Timeout = TimeSpan.FromMinutes(2),
                CancellationToken = cancellationToken,
            });
            RasterImageFormat rasterFormat = format switch {
                ArchivePageImageFormat.Png => RasterImageFormat.Png,
                ArchivePageImageFormat.Jpeg => RasterImageFormat.Jpeg,
                ArchivePageImageFormat.Bmp => RasterImageFormat.Bmp,
                ArchivePageImageFormat.WebP => RasterImageFormat.WebP,
                _ => throw new ArgumentOutOfRangeException(nameof(format)),
            };
            SkiaPageImageEncoder.Encode(bitmap, output, rasterFormat, jpegQuality);
        }
    }

    /// <summary>
    /// Renders a page thumbnail using the current tree order, including unsaved edits.
    /// </summary>
    public DjVuBitmap? RenderThumbnail(
        int pageIndex,
        DjVuRenderOptions? options = null) {

        lock (this.syncRoot) {
            ArchivePage page = this.FindPage(pageIndex);
            DjVuRenderOptions renderOptions = options ?? new DjVuRenderOptions();
            if (this.context.Pages.TryGetValue(page, out byte[]? bytes)) {
                using var stream = new MemoryStream(bytes, writable: false);
                using DjVuDocument document = DjVuDocument.Open(stream);
                return document.RenderThumbnail(0, renderOptions);
            }
            if (this.context.OriginalPageIndices.TryGetValue(page, out int originalIndex)) {
                using DjVuDocument document = DocumentAccess.Open(this.context.Info.Path);
                return document.RenderThumbnail(originalIndex, renderOptions);
            }
            return null;
        }
    }

    /// <summary>
    /// Saves all pending changes to the archive.
    /// </summary>
    public ArchiveEditResult Save(
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        lock (this.syncRoot) {
            ArchiveEditResult result = ArchiveEditor.SaveContext(
                this.context,
                this.ArchivePath,
                options ?? this.defaultOptions,
                cancellationToken,
                progress);
            this.HasUnsavedChanges = false;
            this.savedSignature = Signature(this.context.Tree);
            this.savedPages = new Dictionary<ArchivePage, byte[]>(this.context.Pages);
            this.savedSnapshot = this.CaptureSnapshot();
            this.undoStack.Clear();
            this.redoStack.Clear();
            this.UpdateHistoryFlags();
            return result;
        }
    }

    /// <summary>
    /// Writes the current state to a different archive path without modifying this session or its source file.
    /// </summary>
    public ArchiveEditResult SaveCopyTo(
        string targetPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (targetPath == null) {
            throw new ArgumentNullException(nameof(targetPath));
        }
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(
            Path.GetFullPath(this.ArchivePath),
            Path.GetFullPath(targetPath),
            comparison)) {
            throw new InvalidOperationException(
                "The copy target must differ from the source archive: " + targetPath);
        }
        lock (this.syncRoot) {
            return ArchiveEditor.SaveCopy(
                this.context,
                targetPath,
                options ?? this.defaultOptions,
                cancellationToken,
                progress);
        }
    }

    private ArchiveInfo CreateInfo() {
        int pageCount = this.context.Tree.EnumeratePages().Count();
        if (this.context.Info.PageCount != pageCount
            || !ReferenceEquals(this.context.Info.Tree, this.context.Tree)) {
            return this.context.Info with {
                PageCount = pageCount,
                Tree = this.context.Tree,
            };
        }
        return this.context.Info;
    }

    private ArchivePage FindPage(int pageIndex) {
        ArchivePage? page = this.context.Tree.EnumeratePages().ElementAtOrDefault(pageIndex);
        if (page == null) {
            throw new ArgumentOutOfRangeException(nameof(pageIndex));
        }
        return page;
    }

    private void CommitMutation(SessionSnapshot before) {
        this.undoStack.Add(before);
        this.redoStack.Clear();
        this.HasUnsavedChanges = true;
        this.UpdateHistoryFlags();
    }

    private void UpdateHistoryFlags() {
        this.canUndo = this.undoStack.Count != 0;
        this.canRedo = this.redoStack.Count != 0;
    }

    private void UpdateDirtyState() {
        this.HasUnsavedChanges = !string.Equals(
                Signature(this.context.Tree),
                this.savedSignature,
                StringComparison.Ordinal)
            || !PagesMatch(this.context.Pages, this.savedPages);
    }

    private static bool PagesMatch(
        Dictionary<ArchivePage, byte[]> current,
        Dictionary<ArchivePage, byte[]> saved) {

        if (current.Count != saved.Count) {
            return false;
        }
        foreach (KeyValuePair<ArchivePage, byte[]> item in saved) {
            if (!current.TryGetValue(item.Key, out byte[]? bytes)) {
                return false;
            }
            if (!ReferenceEquals(bytes, item.Value)
                && !bytes.AsSpan().SequenceEqual(item.Value)) {
                return false;
            }
        }
        return true;
    }

    private static string Signature(ArchiveTree tree) {
        return ArchiveManifestSerializer.Serialize(tree);
    }

    private SessionSnapshot CaptureSnapshot() {
        return new SessionSnapshot(
            CaptureNode(this.context.Tree.Root),
            new Dictionary<ArchivePage, byte[]>(this.context.Pages));
    }

    private static NodeSnapshot CaptureNode(ArchiveNode node) {
        if (node is ArchiveFolder folder) {
            var children = new List<NodeSnapshot>(folder.Children.Count);
            foreach (ArchiveNode child in folder.Children) {
                children.Add(CaptureNode(child));
            }
            return new FolderSnapshot(folder.Name, folder.Title, folder.Id, children);
        }
        var page = (ArchivePage)node;
        return new PageSnapshot(
            page,
            page.Name,
            page.Title,
            page.Id,
            page.OriginalPath,
            page.OriginalExtension,
            page.SourceSize,
            page.SourceModifiedUtc);
    }

    private void RestoreSnapshot(SessionSnapshot snapshot) {
        var pageStates = new List<(ArchivePage Page, PageSnapshot State)>();
        ArchiveFolder root = RestoreNode(snapshot.Root, pageStates) as ArchiveFolder
            ?? throw new InvalidOperationException("The archive tree root must be a folder.");
        var tree = new ArchiveTree(root);
        foreach ((ArchivePage page, PageSnapshot state) in pageStates) {
            page.Name = state.Name;
            page.Title = state.Title;
            page.Id = state.Id;
            page.OriginalPath = state.OriginalPath;
            page.OriginalExtension = state.OriginalExtension;
            page.SourceSize = state.SourceSize;
            page.SourceModifiedUtc = state.SourceModifiedUtc;
        }
        tree.RefreshPageIndices();
        this.context.Info = this.context.Info with {
            PageCount = tree.EnumeratePages().Count(),
            Tree = tree,
        };
        this.context.Pages.Clear();
        foreach (KeyValuePair<ArchivePage, byte[]> item in snapshot.Pages) {
            this.context.Pages[item.Key] = item.Value;
        }
    }

    private static ArchiveNode RestoreNode(
        NodeSnapshot snapshot,
        List<(ArchivePage Page, PageSnapshot State)> pageStates) {

        if (snapshot is FolderSnapshot folderSnapshot) {
            var folder = new ArchiveFolder(folderSnapshot.Name) {
                Title = folderSnapshot.Title,
                Id = folderSnapshot.Id,
            };
            foreach (NodeSnapshot child in folderSnapshot.Children) {
                folder.Add(RestoreNode(child, pageStates));
            }
            return folder;
        }
        var pageState = (PageSnapshot)snapshot;
        pageState.Page.Parent = null;
        pageStates.Add((pageState.Page, pageState));
        return pageState.Page;
    }

    private abstract record NodeSnapshot(string Name, string? Title, string? Id);

    private sealed record FolderSnapshot(
        string Name,
        string? Title,
        string? Id,
        List<NodeSnapshot> Children)
        : NodeSnapshot(Name, Title, Id);

    private sealed record PageSnapshot(
        ArchivePage Page,
        string Name,
        string? Title,
        string? Id,
        string OriginalPath,
        string? OriginalExtension,
        long? SourceSize,
        DateTimeOffset? SourceModifiedUtc)
        : NodeSnapshot(Name, Title, Id);

    private sealed record SessionSnapshot(NodeSnapshot Root, Dictionary<ArchivePage, byte[]> Pages);
}
