using System;
using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Defines the serialized archive tree manifest.
/// </summary>
public sealed class ArchiveManifest {

    /// <summary>
    /// The current manifest schema version.
    /// </summary>
    public const int CurrentVersion = 1;

    /// <summary>
    /// Gets or sets the manifest schema version.
    /// </summary>
    public int Version { get; set; } = CurrentVersion;

    /// <summary>
    /// Gets or sets the root node.
    /// </summary>
    public ArchiveManifestNode Root { get; set; } = new();
}

/// <summary>
/// Defines a serialized archive tree node.
/// </summary>
public sealed class ArchiveManifestNode {

    /// <summary>
    /// Gets or sets the node kind: <c>folder</c> or <c>page</c>.
    /// </summary>
    public string Kind { get; set; } = "folder";

    /// <summary>
    /// Gets or sets the node name.
    /// </summary>
    public string Name { get; set; } = "";

    /// <summary>
    /// Gets or sets the optional display title of the node.
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Gets or sets the optional stable identifier of the node.
    /// </summary>
    public string? Id { get; set; }

    /// <summary>
    /// Gets or sets the original relative path of a page source.
    /// </summary>
    public string? OriginalPath { get; set; }

    /// <summary>
    /// Gets or sets the original page extension.
    /// </summary>
    public string? OriginalExtension { get; set; }

    /// <summary>
    /// Gets or sets the original source size in bytes.
    /// </summary>
    public long? SourceSize { get; set; }

    /// <summary>
    /// Gets or sets the original source modification time in UTC.
    /// </summary>
    public DateTimeOffset? SourceModifiedUtc { get; set; }

    /// <summary>
    /// Gets or sets the child nodes of a folder.
    /// </summary>
    public List<ArchiveManifestNode>? Children { get; set; }
}
