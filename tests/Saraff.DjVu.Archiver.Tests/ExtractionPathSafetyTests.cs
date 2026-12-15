using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public void Planner_ResolvesSourceArchiveConflictThroughCallback() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        ExtractionConflict? reported = null;
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            SourceArchivePath = Path.Combine(temp.Root, "cover.djvu"),
            OutputExtension = ".djvu",
            ResolveConflict = conflict => {
                reported = conflict;
                return new ExtractionConflictResolution(
                    ExtractionConflictAction.Rename,
                    "renamed.djvu");
            },
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.NotNull(reported);
        Assert.True(reported!.IsSourceArchive);
        Assert.Equal("cover.djvu", reported.RelativeOutputPath);
        ExtractionItem item = Assert.Single(plan.Items);
        Assert.Equal("renamed.djvu", item.RelativeOutputPath);
        Assert.Equal(Path.Combine(temp.Root, "renamed.djvu"), item.FullOutputPath);
    }

    [Fact]
    public void Planner_SkipsSourceArchiveConflictThroughCallback() {
        using var temp = new TempDirectory();
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        var request = new ExtractionRequest {
            Tree = tree,
            DestinationRoot = temp.Root,
            SourceArchivePath = Path.Combine(temp.Root, "cover.djvu"),
            OutputExtension = ".djvu",
            ResolveConflict = _ => new ExtractionConflictResolution(
                ExtractionConflictAction.Skip),
        };

        ExtractionPlan plan = ExtractionPlanner.Create(request);

        Assert.Empty(plan.Items);
        Assert.Contains(plan.Warnings, warning => warning.Contains("skipped", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ConflictResolver_RenamesExistingOutputThroughCallback() {
        using var temp = new TempDirectory();
        string existing = temp.CreateFile("cover.tif", "existing");
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        ArchivePage page = Assert.Single(tree.EnumeratePages());
        string outputPath = Path.Combine(temp.Root, "cover.tif");
        var plan = new ExtractionPlan(
            temp.Root,
            new[] { new ExtractionItem(page, "cover.tif", outputPath, false) },
            Array.Empty<string>());
        ExtractionConflict? reported = null;

        ExtractionPlan resolved = ExtractionConflictResolver.ResolveExistingFiles(
            plan,
            overwrite: false,
            conflict => {
                reported = conflict;
                return new ExtractionConflictResolution(
                    ExtractionConflictAction.Rename,
                    "new-cover.tif");
            });

        Assert.NotNull(reported);
        Assert.False(reported!.IsSourceArchive);
        Assert.Equal(existing, reported.FullOutputPath);
        ExtractionItem item = Assert.Single(resolved.Items);
        Assert.Equal("new-cover.tif", item.RelativeOutputPath);
        Assert.Equal(Path.Combine(temp.Root, "new-cover.tif"), item.FullOutputPath);
        Assert.Equal("existing", File.ReadAllText(existing));
    }

    [Fact]
    public void ConflictResolver_CancelStopsBeforeWriting() {
        using var temp = new TempDirectory();
        temp.CreateFile("cover.tif", "existing");
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        ArchivePage page = Assert.Single(tree.EnumeratePages());
        var plan = new ExtractionPlan(
            temp.Root,
            new[] {
                new ExtractionItem(page, "cover.tif", Path.Combine(temp.Root, "cover.tif"), false),
            },
            Array.Empty<string>());

        Assert.Throws<OperationCanceledException>(() =>
            ExtractionConflictResolver.ResolveExistingFiles(
                plan,
                overwrite: false,
                _ => new ExtractionConflictResolution(ExtractionConflictAction.Cancel)));
    }

    [Fact]
    public void ConflictResolver_SkipExistingOutputRemovesItem() {
        using var temp = new TempDirectory();
        temp.CreateFile("cover.tif", "existing");
        var tree = new ArchiveTree();
        tree.Root.AddPage("cover.png", "cover.png");
        tree.RefreshPageIndices();
        ArchivePage page = Assert.Single(tree.EnumeratePages());
        var plan = new ExtractionPlan(
            temp.Root,
            new[] {
                new ExtractionItem(page, "cover.tif", Path.Combine(temp.Root, "cover.tif"), false),
            },
            Array.Empty<string>());

        ExtractionPlan resolved = ExtractionConflictResolver.ResolveExistingFiles(
            plan,
            overwrite: false,
            _ => new ExtractionConflictResolution(ExtractionConflictAction.Skip));

        Assert.Empty(resolved.Items);
        Assert.Equal("existing", File.ReadAllText(Path.Combine(temp.Root, "cover.tif")));
    }

    [Fact]
    public void ConflictResolver_SkipAllSkipsOnlyConflictingOutputs() {
        using var temp = new TempDirectory();
        temp.CreateFile("first.tif", "first");
        temp.CreateFile("second.tif", "second");
        var tree = new ArchiveTree();
        tree.Root.AddPage("first.png", "first.png");
        tree.Root.AddPage("second.png", "second.png");
        tree.Root.AddPage("third.png", "third.png");
        tree.RefreshPageIndices();
        ArchivePage[] pages = tree.EnumeratePages().ToArray();
        var plan = new ExtractionPlan(
            temp.Root,
            new[] {
                new ExtractionItem(pages[0], "first.tif", Path.Combine(temp.Root, "first.tif"), false),
                new ExtractionItem(pages[1], "second.tif", Path.Combine(temp.Root, "second.tif"), false),
                new ExtractionItem(pages[2], "third.tif", Path.Combine(temp.Root, "third.tif"), false),
            },
            Array.Empty<string>());
        int calls = 0;

        ExtractionPlan resolved = ExtractionConflictResolver.ResolveExistingFiles(
            plan,
            overwrite: false,
            _ => {
                calls++;
                return new ExtractionConflictResolution(ExtractionConflictAction.SkipAll);
            });

        ExtractionItem remaining = Assert.Single(resolved.Items);
        Assert.Equal("third.tif", remaining.RelativeOutputPath);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void ConflictResolver_OverwriteAllKeepsConflictingOutputs() {
        using var temp = new TempDirectory();
        temp.CreateFile("first.tif", "first");
        temp.CreateFile("second.tif", "second");
        var tree = new ArchiveTree();
        tree.Root.AddPage("first.png", "first.png");
        tree.Root.AddPage("second.png", "second.png");
        tree.RefreshPageIndices();
        ArchivePage[] pages = tree.EnumeratePages().ToArray();
        var plan = new ExtractionPlan(
            temp.Root,
            new[] {
                new ExtractionItem(pages[0], "first.tif", Path.Combine(temp.Root, "first.tif"), false),
                new ExtractionItem(pages[1], "second.tif", Path.Combine(temp.Root, "second.tif"), false),
            },
            Array.Empty<string>());
        int calls = 0;

        ExtractionPlan resolved = ExtractionConflictResolver.ResolveExistingFiles(
            plan,
            overwrite: false,
            _ => {
                calls++;
                return new ExtractionConflictResolution(ExtractionConflictAction.OverwriteAll);
            });

        Assert.Equal(2, resolved.Items.Count);
        Assert.Equal("first.tif", resolved.Items[0].RelativeOutputPath);
        Assert.Equal("second.tif", resolved.Items[1].RelativeOutputPath);
        Assert.Equal(1, calls);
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
