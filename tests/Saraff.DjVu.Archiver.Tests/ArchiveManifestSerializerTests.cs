using System;
using System.Collections.Generic;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ArchiveManifestSerializerTests {

    [Fact]
    public void RoundTrip_PreservesTreeAndPageMetadata() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("2024");
        ArchivePage page = folder.AddPage("page-001.tif", "2024/01/page-001.tif");
        page.SourceSize = 123;
        page.SourceModifiedUtc = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);
        tree.RefreshPageIndices();

        string json = ArchiveManifestSerializer.Serialize(tree);
        ArchiveTree restored = ArchiveManifestSerializer.Deserialize(json, expectedPageCount: 1);

        ArchivePage restoredPage = Assert.Single(restored.EnumeratePages());
        Assert.Equal("page-001.tif", restoredPage.Name);
        Assert.Equal("2024/01/page-001.tif", restoredPage.OriginalPath);
        Assert.Equal(123, restoredPage.SourceSize);
        Assert.Equal(page.SourceModifiedUtc, restoredPage.SourceModifiedUtc);
        Assert.Equal("2024", restored.FindFolder("2024")!.Name);
    }

    [Fact]
    public void Serialize_ContainsVersionAndCamelCaseFields() {
        var tree = new ArchiveTree();
        tree.Root.AddPage("page.tif");
        tree.RefreshPageIndices();

        string json = ArchiveManifestSerializer.Serialize(tree);

        Assert.Contains("\"version\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"kind\":\"page\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Saraff.Archiver", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Deserialize_ThrowsForPageCountMismatch() {
        var tree = new ArchiveTree();
        tree.Root.AddPage("page.tif");
        string json = ArchiveManifestSerializer.Serialize(tree);

        Assert.Throws<ArchiveValidationException>(
            () => ArchiveManifestSerializer.Deserialize(json, expectedPageCount: 2));
    }

    [Fact]
    public void MetadataHelpers_UseValidKey() {
        var tree = new ArchiveTree();
        tree.Root.AddPage("page.tif");
        tree.RefreshPageIndices();

        Dictionary<string, string> metadata = ArchiveManifestSerializer.CreateMetadata(tree);

        Assert.True(metadata.ContainsKey(ArchiveManifestSerializer.TreeMetadataKey));
        Assert.Equal("Saraff_Archiver_Tree", ArchiveManifestSerializer.TreeMetadataKey);
        ArchiveTree? restored = ArchiveManifestSerializer.TryReadFromMetadata(metadata, 1);
        Assert.NotNull(restored);
    }

    [Fact]
    public void Deserialize_ThrowsForInvalidJson() {
        Assert.Throws<ArchiveManifestException>(
            () => ArchiveManifestSerializer.Deserialize("{"));
    }
}
