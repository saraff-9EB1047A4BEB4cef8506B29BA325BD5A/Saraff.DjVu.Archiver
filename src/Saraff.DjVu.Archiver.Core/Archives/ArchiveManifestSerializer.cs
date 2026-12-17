using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Reads and writes the archive tree manifest.
/// </summary>
public static class ArchiveManifestSerializer {

    /// <summary>
    /// The document metadata key that stores the archive tree manifest.
    /// </summary>
    public const string TreeMetadataKey = "Saraff_Archiver_Tree";

    /// <summary>
    /// The page metadata key that stores the original relative path.
    /// </summary>
    public const string PagePathMetadataKey = "Saraff_Archiver_Path";

    private static readonly JsonSerializerOptions Options = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    /// <summary>
    /// Serializes a tree to compact JSON.
    /// </summary>
    public static string Serialize(ArchiveTree tree) {
        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        tree.RefreshPageIndices();
        tree.Validate(allowEmptyFolders: true);
        ArchiveManifest manifest = ToManifest(tree);
        return JsonSerializer.Serialize(manifest, Options);
    }

    /// <summary>
    /// Deserializes a tree from JSON.
    /// </summary>
    public static ArchiveTree Deserialize(string json, int? expectedPageCount = null) {
        if (json == null) {
            throw new ArgumentNullException(nameof(json));
        }
        ArchiveManifest? manifest;
        try {
            manifest = JsonSerializer.Deserialize<ArchiveManifest>(json, Options);
        } catch (JsonException exception) {
            throw new ArchiveManifestException("The archive tree manifest is not valid JSON.", exception);
        }
        if (manifest == null) {
            throw new ArchiveManifestException("The archive tree manifest is empty.");
        }
        if (manifest.Version != ArchiveManifest.CurrentVersion) {
            throw new ArchiveManifestException(
                $"The archive tree manifest version {manifest.Version} is not supported.");
        }
        if (manifest.Root == null) {
            throw new ArchiveManifestException("The archive tree manifest has no root node.");
        }
        if (!string.Equals(manifest.Root.Kind, "folder", StringComparison.OrdinalIgnoreCase)) {
            throw new ArchiveManifestException("The archive tree root must be a folder.");
        }

        ArchiveTree tree = BuildTree(manifest.Root);
        tree.RefreshPageIndices();
        tree.Validate(expectedPageCount, allowEmptyFolders: true);
        return tree;
    }

    /// <summary>
    /// Reads a manifest from document metadata.
    /// </summary>
    public static ArchiveTree? TryReadFromMetadata(
        IReadOnlyDictionary<string, string>? metadata,
        int? expectedPageCount = null) {

        if (metadata == null
            || !metadata.TryGetValue(TreeMetadataKey, out string? json)
            || string.IsNullOrWhiteSpace(json)) {
            return null;
        }
        return Deserialize(json!, expectedPageCount);
    }

    /// <summary>
    /// Writes a manifest into a metadata dictionary.
    /// </summary>
    public static Dictionary<string, string> CreateMetadata(ArchiveTree tree) {
        return new Dictionary<string, string>(StringComparer.Ordinal) {
            [TreeMetadataKey] = Serialize(tree),
        };
    }

    /// <summary>
    /// Converts a tree to a manifest DTO.
    /// </summary>
    public static ArchiveManifest ToManifest(ArchiveTree tree) {
        if (tree == null) {
            throw new ArgumentNullException(nameof(tree));
        }
        return new ArchiveManifest {
            Version = ArchiveManifest.CurrentVersion,
            Root = ToNode(tree.Root),
        };
    }

    private static ArchiveManifestNode ToNode(ArchiveNode node) {
        if (node is ArchivePage page) {
            return new ArchiveManifestNode {
                Kind = "page",
                Name = page.Name,
                Title = page.Title,
                Id = page.Id,
                OriginalPath = page.OriginalPath,
                OriginalExtension = page.OriginalExtension,
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
        }

        var folder = (ArchiveFolder)node;
        var children = new List<ArchiveManifestNode>();
        foreach (ArchiveNode child in folder.Children) {
            children.Add(ToNode(child));
        }
        return new ArchiveManifestNode {
            Kind = "folder",
            Name = folder.Name,
            Title = folder.Title,
            Id = folder.Id,
            Children = children.Count == 0 ? null : children,
        };
    }

    private static ArchiveTree BuildTree(ArchiveManifestNode rootDto) {
        var root = new ArchiveFolder(rootDto.Name ?? "") {
            Title = string.IsNullOrWhiteSpace(rootDto.Title) ? null : rootDto.Title,
            Id = string.IsNullOrWhiteSpace(rootDto.Id) ? null : rootDto.Id,
        };
        var tree = new ArchiveTree(root);
        foreach (ArchiveManifestNode child in rootDto.Children ?? new List<ArchiveManifestNode>()) {
            AddNode(root, child);
        }
        return tree;
    }

    private static void AddNode(ArchiveFolder parent, ArchiveManifestNode dto) {
        if (dto == null) {
            throw new ArchiveManifestException("The archive tree contains a null node.");
        }
        if (string.Equals(dto.Kind, "folder", StringComparison.OrdinalIgnoreCase)) {
            ArchiveFolder folder = parent.AddFolder(dto.Name ?? "");
            folder.Title = string.IsNullOrWhiteSpace(dto.Title) ? null : dto.Title;
            folder.Id = string.IsNullOrWhiteSpace(dto.Id) ? null : dto.Id;
            foreach (ArchiveManifestNode child in dto.Children ?? new List<ArchiveManifestNode>()) {
                AddNode(folder, child);
            }
            return;
        }

        if (string.Equals(dto.Kind, "page", StringComparison.OrdinalIgnoreCase)) {
            var page = new ArchivePage(dto.Name ?? "", dto.OriginalPath);
            page.Title = string.IsNullOrWhiteSpace(dto.Title) ? null : dto.Title;
            page.Id = string.IsNullOrWhiteSpace(dto.Id) ? null : dto.Id;
            page.OriginalExtension = dto.OriginalExtension ?? page.OriginalExtension;
            page.SourceSize = dto.SourceSize;
            page.SourceModifiedUtc = dto.SourceModifiedUtc;
            parent.Add(page);
            if (!string.IsNullOrWhiteSpace(dto.OriginalPath)) {
                page.OriginalPath = ArchivePage.NormalizePath(dto.OriginalPath!);
            } else {
                page.OriginalPath = page.Path;
            }
            return;
        }

        throw new ArchiveManifestException($"The archive tree contains an unknown node kind '{dto.Kind}'.");
    }
}

/// <summary>
/// Represents an invalid archive tree manifest.
/// </summary>
public sealed class ArchiveManifestException : Exception {

    /// <summary>
    /// Initializes a new manifest exception.
    /// </summary>
    public ArchiveManifestException(string message)
        : base(message) {
    }

    /// <summary>
    /// Initializes a new manifest exception with an inner exception.
    /// </summary>
    public ArchiveManifestException(string message, Exception innerException)
        : base(message, innerException) {
    }
}
