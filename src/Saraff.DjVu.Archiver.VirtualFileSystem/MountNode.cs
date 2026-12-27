using System;
using System.Collections.Generic;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// A folder or page file in the virtual file system.
/// </summary>
public sealed class MountNode {

    private readonly List<MountNode> children = new();

    internal MountNode(
        string name,
        string path,
        MountNode? parent,
        bool isDirectory,
        ArchiveNode? archiveNode,
        int indexNumber,
        DateTimeOffset modifiedUtc) {

        this.Name = name;
        this.Path = path;
        this.Parent = parent;
        this.IsDirectory = isDirectory;
        this.ArchiveNode = archiveNode;
        this.IndexNumber = indexNumber;
        this.ModifiedUtc = modifiedUtc;
    }

    public string Name { get; }

    public string Path { get; }

    public MountNode? Parent { get; }

    public bool IsDirectory { get; }

    public IReadOnlyList<MountNode> Children => this.children;

    public ArchiveNode? ArchiveNode { get; }

    public ArchivePage? Page => this.ArchiveNode as ArchivePage;

    public int? PageIndex => this.Page?.PageIndex;

    public int IndexNumber { get; }

    public DateTimeOffset ModifiedUtc { get; }

    /// <summary>
    /// Gets whether the file size is only known after rendering the page content.
    /// </summary>
    public bool IsRenderedContent => !this.IsDirectory && !this.Content.Standalone;

    public long? KnownSize { get; internal set; }

    internal MountContentSpec Content { get; set; }

    internal PendingFile? PendingFile { get; set; }

    internal void AddChild(MountNode child) {
        this.children.Add(child);
    }

    internal void RemoveChild(MountNode child) {
        this.children.Remove(child);
    }

    public override string ToString() => string.IsNullOrEmpty(this.Path) ? "/" : this.Path;
}

/// <summary>
/// A file system entry as reported to a platform driver.
/// </summary>
public sealed record MountEntry(
    string Name,
    string Path,
    bool IsDirectory,
    long Size,
    DateTimeOffset ModifiedUtc,
    int IndexNumber,
    bool IsReadOnly = true);

/// <summary>
/// Availability of a mount driver on the current platform.
/// </summary>
public sealed record MountAvailability(
    bool IsSupported,
    string DriverName,
    string? Detail = null,
    string? InstallHint = null);

/// <summary>
/// Public state of a mounted archive.
/// </summary>
public sealed record MountStatus {
    public string ArchivePath { get; init; } = "";
    public string MountPoint { get; init; } = "";
    public string View { get; init; } = "djvu";
    public string? Format { get; init; }
    public int? Dpi { get; init; }
    public string Label { get; init; } = "";
    public int ProcessId { get; init; }
    public long ProcessStartUtcTicks { get; init; }
    public DateTimeOffset StartedUtc { get; init; }
    public bool IsReadOnly { get; init; } = true;
    public long ArchiveLength { get; init; }
    public long ArchiveLastWriteUtcTicks { get; init; }
    public bool IsStale { get; init; }
    public string? WriteError { get; init; }
    public string? ControlEndpoint { get; init; }
    public string? ControlToken { get; init; }
}

public class MountException : Exception {
    public MountException(string message) : base(message) {
    }

    public MountException(string message, Exception innerException) : base(message, innerException) {
    }
}

public sealed class MountUnavailableException : MountException {
    public MountUnavailableException(string message, MountAvailability? availability = null)
        : base(message) {
        this.Availability = availability;
    }

    public MountAvailability? Availability { get; }
}

public sealed class MountStaleException : MountException {
    public MountStaleException(string archivePath)
        : base("The mounted archive has changed on disk and must be remounted: " + archivePath) {
        this.ArchivePath = archivePath;
    }

    public string ArchivePath { get; }
}

public sealed class MountNotFoundException : MountException {
    public MountNotFoundException(string message) : base(message) {
    }
}

internal readonly record struct MountContentSpec(
    bool Standalone,
    MountImageFormat? ImageFormat,
    int Dpi);
