using System;
using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the kind of a node in an archive tree.
/// </summary>
public enum ArchiveNodeKind {
    Folder,
    Page,
}

/// <summary>
/// Base class for an entry in the archive tree.
/// </summary>
public abstract class ArchiveNode {

    /// <summary>
    /// Initializes a new archive node.
    /// </summary>
    protected ArchiveNode(string name) {
        this.Name = name ?? throw new ArgumentNullException(nameof(name));
    }

    /// <summary>
    /// Gets the display name of the node.
    /// </summary>
    public string Name { get; internal set; }

    /// <summary>
    /// Gets the optional display title of the node in the document outline.
    /// When unset, <see cref="Name"/> is used.
    /// </summary>
    public string? Title { get; internal set; }

    /// <summary>
    /// Gets the optional stable identifier of the node.
    /// </summary>
    public string? Id { get; internal set; }

    /// <summary>
    /// Gets the effective title used in the document outline.
    /// </summary>
    public string EffectiveTitle => string.IsNullOrWhiteSpace(this.Title) ? this.Name : this.Title!;

    /// <summary>
    /// Gets the parent folder, or <see langword="null"/> for the root.
    /// </summary>
    public ArchiveFolder? Parent { get; internal set; }

    /// <summary>
    /// Gets the node kind.
    /// </summary>
    public abstract ArchiveNodeKind Kind { get; }

    /// <summary>
    /// Gets the current archive path using '/' separators.
    /// </summary>
    public string Path {
        get {
            if (this.Parent == null || this.Parent.IsRoot) {
                return this.Name;
            }
            return this.Parent.Path + "/" + this.Name;
        }
    }

    /// <inheritdoc/>
    public override string ToString() {
        return this.Kind + ": " + this.Path;
    }
}

/// <summary>
/// Represents a folder in the archive tree.
/// </summary>
public sealed class ArchiveFolder : ArchiveNode {

    private readonly List<ArchiveNode> _children = new();

    /// <summary>
    /// Initializes a new folder. The root folder uses an empty name.
    /// </summary>
    public ArchiveFolder(string name = "")
        : base(name) {
    }

    /// <summary>
    /// Gets the child nodes.
    /// </summary>
    public IReadOnlyList<ArchiveNode> Children => this._children;

    /// <summary>
    /// Gets a value indicating whether this folder is the tree root.
    /// </summary>
    public bool IsRoot => this.Parent == null;

    /// <inheritdoc/>
    public override ArchiveNodeKind Kind => ArchiveNodeKind.Folder;

    /// <summary>
    /// Adds a child folder.
    /// </summary>
    public ArchiveFolder AddFolder(string name) {
        var folder = new ArchiveFolder(name);
        this.Add(folder);
        return folder;
    }

    /// <summary>
    /// Adds a page child.
    /// </summary>
    public ArchivePage AddPage(string name, string? originalPath = null) {
        var page = new ArchivePage(name, originalPath);
        this.Add(page);
        return page;
    }

    /// <summary>
    /// Adds a child node at the end.
    /// </summary>
    public void Add(ArchiveNode child) {
        this.Insert(this._children.Count, child);
    }

    /// <summary>
    /// Inserts a child node at the specified position.
    /// </summary>
    public void Insert(int index, ArchiveNode child) {
        if (child == null) {
            throw new ArgumentNullException(nameof(child));
        }
        if (child.Parent != null) {
            throw new InvalidOperationException("The node already belongs to a folder.");
        }
        if (index < 0 || index > this._children.Count) {
            throw new ArgumentOutOfRangeException(nameof(index));
        }
        if (this.IsRoot && string.IsNullOrEmpty(child.Name)) {
            throw new ArgumentException("A child node must have a name.", nameof(child));
        }
        ValidateChildName(child.Name);
        this._children.Insert(index, child);
        child.Parent = this;
    }

    /// <summary>
    /// Removes a child node.
    /// </summary>
    public bool Remove(ArchiveNode child) {
        if (child == null) {
            throw new ArgumentNullException(nameof(child));
        }
        if (this._children.Remove(child)) {
            child.Parent = null;
            return true;
        }
        return false;
    }

    /// <summary>
    /// Sorts children: folders first, then pages, using natural string order.
    /// </summary>
    public void SortChildren(IComparer<string>? comparer = null) {
        comparer ??= NaturalStringComparer.Instance;
        this._children.Sort((left, right) => {
            int kind = left.Kind.CompareTo(right.Kind);
            if (kind != 0) {
                return kind;
            }
            return comparer.Compare(left.Name, right.Name);
        });
    }

    private static void ValidateChildName(string name) {
        if (string.IsNullOrWhiteSpace(name)) {
            throw new ArgumentException("A node name must not be empty.", nameof(name));
        }
        if (name == "." || name == "..") {
            throw new ArgumentException("A node name must not be '.' or '..'.", nameof(name));
        }
        if (name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0) {
            throw new ArgumentException("A node name must not contain path separators.", nameof(name));
        }
    }
}

/// <summary>
/// Represents one physical page in the archive tree.
/// </summary>
public sealed class ArchivePage : ArchiveNode {

    /// <summary>
    /// Initializes a new page node.
    /// </summary>
    public ArchivePage(string name, string? originalPath = null)
        : base(name) {
        this.OriginalPath = NormalizePath(string.IsNullOrWhiteSpace(originalPath) ? name : originalPath!);
        this.OriginalExtension = System.IO.Path.GetExtension(name);
    }

    /// <summary>
    /// Gets the zero-based physical page index.
    /// </summary>
    public int PageIndex { get; internal set; } = -1;

    /// <summary>
    /// Gets the original relative path of the source file.
    /// </summary>
    public string OriginalPath { get; internal set; }

    /// <summary>
    /// Gets the original source extension.
    /// </summary>
    public string? OriginalExtension { get; internal set; }

    /// <summary>
    /// Gets the original source size in bytes.
    /// </summary>
    public long? SourceSize { get; internal set; }

    /// <summary>
    /// Gets the original source modification time in UTC.
    /// </summary>
    public DateTimeOffset? SourceModifiedUtc { get; internal set; }

    /// <inheritdoc/>
    public override ArchiveNodeKind Kind => ArchiveNodeKind.Page;

    /// <summary>
    /// Normalizes a relative path to use '/' separators.
    /// </summary>
    public static string NormalizePath(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("/", StringComparison.Ordinal)) {
            normalized = normalized.Substring(1);
        }
        return normalized;
    }
}
