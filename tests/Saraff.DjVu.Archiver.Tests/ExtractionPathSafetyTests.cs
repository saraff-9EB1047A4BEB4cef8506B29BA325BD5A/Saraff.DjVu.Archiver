using System;
using System.Collections.Generic;
using System.IO;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ExtractionPathSafetyTests {

    [Fact]
    public void Planner_RejectsOutputMatchingSourceArchive() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            SourceArchivePath = Path.Combine(temp.Root, "cover.djvu"),
            OutputExtension = ".djvu",
        };

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => ExtractionPlanner.Create(request));

        Assert.Contains("source archive", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Planner_RejectsOutputMatchingNormalizedSourceArchivePath() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        tree.Root.AddPage("Cover.png", "Cover.png");
        tree.RefreshPageIndices();
        string fileName = OperatingSystem.IsWindows() ? "cOvEr.DjVu" : "Cover.djvu";
        string sourcePath = Path.Combine(temp.Root, "nested", "..", fileName);
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            SourceArchivePath = sourcePath,
            OutputExtension = ".djvu",
        };

        Assert.Throws<InvalidOperationException>(() => ExtractionPlanner.Create(request));
    }

    [Fact]
    public void Extractor_RejectsPlanOutputMatchingArchiveBeforeWriting() {
        using var temp = new TempDirectory();
        string archive = temp.CreateFile("cover.djvu", "original-archive");
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        ArchivePage page = Assert.Single(tree.EnumeratePages());
        string outputName = OperatingSystem.IsWindows() ? "COVER.DJVU" : "cover.djvu";
        string outputPath = Path.Combine(temp.Root, outputName);
        string directory = Path.Combine(temp.Root, "not-created");
        var plan = new ExtractionPlan(
            temp.Root,
            new[] {
                new ExtractionItem(page, outputName, outputPath, false),
            },
            Array.Empty<string>(),
            new[] { directory });
        var info = new ArchiveInfo(
            archive,
            1,
            tree,
            new Dictionary<string, string>(),
            HasManifest: false,
            IsIndirect: false);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => ArchiveExtractor.Extract(info, plan, ArchiveExtractionFormat.DjVuPage));

        Assert.Contains("source archive", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("original-archive", File.ReadAllText(archive));
        Assert.False(Directory.Exists(directory));
    }
}
