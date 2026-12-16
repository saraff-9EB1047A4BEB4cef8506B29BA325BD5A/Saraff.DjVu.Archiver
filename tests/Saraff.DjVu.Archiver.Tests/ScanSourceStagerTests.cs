using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ScanSourceStagerTests {

    [Fact]
    public void StageFiles_RenamesSequentiallyAndMovesFiles() {
        using var temp = new TempDirectory();
        string first = temp.CreateFile("capture-1/scan-0001.tif", "one");
        string second = temp.CreateFile("capture-1/scan-0002.png", "two");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));

        IReadOnlyList<string> staged = stager.StageFiles(new[] { first, second });

        Assert.Equal(2, staged.Count);
        Assert.Equal(Path.Combine(stager.ScansDirectory, "scan-0001.tif"), staged[0]);
        Assert.Equal(Path.Combine(stager.ScansDirectory, "scan-0002.png"), staged[1]);
        Assert.False(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.Equal("one", File.ReadAllText(staged[0]));
        Assert.Equal("two", File.ReadAllText(staged[1]));
    }

    [Fact]
    public void StageFiles_ContinuesNumberingAcrossCalls() {
        using var temp = new TempDirectory();
        string first = temp.CreateFile("a/one.tif");
        string second = temp.CreateFile("b/two.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));

        stager.StageFiles(new[] { first });
        IReadOnlyList<string> staged = stager.StageFiles(new[] { second });

        string path = Assert.Single(staged);
        Assert.EndsWith("scan-0002.tif", path, StringComparison.Ordinal);
    }

    [Fact]
    public void RemoveFiles_DeletesOnlyStagedFiles() {
        using var temp = new TempDirectory();
        string source = temp.CreateFile("capture/one.tif");
        string outside = temp.CreateFile("outside.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));
        IReadOnlyList<string> staged = stager.StageFiles(new[] { source });

        stager.RemoveFiles(staged.Concat(new[] { outside }).ToArray());

        Assert.False(File.Exists(staged[0]));
        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void Dispose_DeletesStagingDirectory() {
        using var temp = new TempDirectory();
        string source = temp.CreateFile("capture/one.tif");
        string root = Path.Combine(temp.Root, "staging");
        var stager = new ScanSourceStager(root);
        stager.StageFiles(new[] { source });

        stager.Dispose();

        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public void StageFiles_MissingFileThrowsAndCleansStagedFiles() {
        using var temp = new TempDirectory();
        string source = temp.CreateFile("capture/one.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));

        Assert.Throws<FileNotFoundException>(() => stager.StageFiles(new[] {
            source,
            Path.Combine(temp.Root, "missing.tif"),
        }));

        Assert.Empty(Directory.Exists(stager.ScansDirectory)
            ? Directory.GetFiles(stager.ScansDirectory)
            : Array.Empty<string>());
    }

    [Fact]
    public void ImportPlanner_UsesControlledScanFolderName() {
        using var temp = new TempDirectory();
        string first = temp.CreateFile("capture/one.tif");
        string second = temp.CreateFile("capture/two.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));
        IReadOnlyList<string> staged = stager.StageFiles(new[] { first, second });
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
        };
        foreach (string path in staged) {
            request.LogicalSources.Add(new ImportSource(
                path,
                ScanSourceStager.LogicalFolderName + "/" + Path.GetFileName(path)));
        }

        ImportPlan plan = ImportPlanner.Create(request);

        ArchiveFolder rootFolder = Assert.Single(plan.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal("scans", rootFolder.Name);
        Assert.Equal(
            new[] { "scan-0001.tif", "scan-0002.tif" },
            plan.Tree.EnumeratePages().Select(page => page.Name));
        Assert.Equal(
            new[] { "scans/scan-0001.tif", "scans/scan-0002.tif" },
            plan.Tree.EnumeratePages().Select(page => page.OriginalPath));
    }

    [Fact]
    public void ImportPlanner_LogicalScanPathsDoNotChangeImportRoot() {
        using var temp = new TempDirectory();
        temp.CreateFile("documents/existing.png");
        string source = temp.CreateFile("capture/one.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));
        string staged = Assert.Single(stager.StageFiles(new[] { source }));
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(Path.Combine(temp.Root, "documents"));
        request.LogicalSources.Add(new ImportSource(
            staged,
            ScanSourceStager.LogicalFolderName + "/" + Path.GetFileName(staged)));

        ImportPlan plan = ImportPlanner.Create(request);

        ArchiveFolder rootFolder = Assert.Single(plan.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal("documents", rootFolder.Name);
        string[] pages = plan.Tree.EnumeratePages()
            .Select(page => page.Path)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { "documents/existing.png", "documents/scans/scan-0001.tif" },
            pages);
        string[] originalPaths = plan.Tree.EnumeratePages()
            .Select(page => page.OriginalPath)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            new[] { "documents/existing.png", "documents/scans/scan-0001.tif" },
            originalPaths);
    }

    [Fact]
    public void ImportPlanner_LogicalScanOnlyWithoutRootFolderPlacesPagesAtRoot() {
        using var temp = new TempDirectory();
        string source = temp.CreateFile("capture/one.tif");
        using var stager = new ScanSourceStager(Path.Combine(temp.Root, "staging"));
        string staged = Assert.Single(stager.StageFiles(new[] { source }));
        var request = new ImportRequest { IncludeRootFolder = false };
        request.LogicalSources.Add(new ImportSource(
            staged,
            ScanSourceStager.LogicalFolderName + "/" + Path.GetFileName(staged)));

        ImportPlan plan = ImportPlanner.Create(request);

        ArchivePage page = Assert.Single(plan.Tree.Root.Children.OfType<ArchivePage>());
        Assert.Equal("scan-0001.tif", page.Name);
        Assert.Equal("scan-0001.tif", page.OriginalPath);
    }
}
