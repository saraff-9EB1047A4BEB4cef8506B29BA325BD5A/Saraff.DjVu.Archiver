using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Batches multiple archive edits and saves them in a single pass.
/// </summary>
public sealed class ArchiveEditSession {

    private readonly ArchiveCreationOptions defaultOptions;
    private readonly ArchiveEditor.EditContext context;

    private ArchiveEditSession(
        ArchiveEditor.EditContext context,
        ArchiveCreationOptions defaultOptions) {

        this.context = context;
        this.defaultOptions = defaultOptions;
        this.ArchivePath = context.Info.Path;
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
    /// Gets the current archive information, including unsaved tree changes.
    /// </summary>
    public ArchiveInfo Info {
        get {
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
    }

    /// <summary>
    /// Gets the archive tree edited by the session.
    /// </summary>
    public ArchiveTree Tree => this.context.Tree;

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
        CancellationToken cancellationToken = default) {

        ArchiveEditor.AddPagesCore(
            this.context,
            sources,
            folderPath,
            beforePagePath,
            afterPagePath,
            options ?? this.defaultOptions,
            cancellationToken);
        this.HasUnsavedChanges = true;
    }

    /// <summary>
    /// Creates an empty folder in the tree.
    /// </summary>
    public void CreateFolder(string folderPath) {
        ArchiveEditor.CreateFolderCore(this.context, folderPath);
        this.HasUnsavedChanges = true;
    }

    /// <summary>
    /// Renames a folder or page in the tree.
    /// </summary>
    public void Rename(string path, string newName) {
        ArchiveEditor.RenameCore(this.context, path, newName);
        this.HasUnsavedChanges = true;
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
    /// Moves multiple folders and pages into a destination folder.
    /// </summary>
    public void MoveMany(
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null) {

        ArchiveEditor.MoveManyCore(
            this.context,
            paths,
            destinationFolderPath,
            beforePath,
            afterPath);
        this.HasUnsavedChanges = true;
    }

    /// <summary>
    /// Removes a folder or page from the tree.
    /// </summary>
    public void Remove(string path, bool keepPages = false) {
        ArchiveEditor.RemoveCore(this.context, path, keepPages);
        this.HasUnsavedChanges = true;
    }

    /// <summary>
    /// Saves all pending changes to the archive.
    /// </summary>
    public ArchiveEditResult Save(
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveEditResult result = ArchiveEditor.SaveContext(
            this.context,
            this.ArchivePath,
            options ?? this.defaultOptions,
            cancellationToken,
            progress);
        this.HasUnsavedChanges = false;
        return result;
    }
}
