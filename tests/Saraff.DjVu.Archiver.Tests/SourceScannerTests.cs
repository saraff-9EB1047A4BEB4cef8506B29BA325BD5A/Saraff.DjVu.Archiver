using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Import;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class SourceScannerTests {

    [Fact]
    public void Scan_DirectorySource_KeepsRelativePathsUnderCommonRoot() {
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        temp.CreateFile("input/sub/page.tif");
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
        };
        request.Sources.Add(input);

        ScanResult result = SourceScanner.Scan(request);

        Assert.Equal(Path.GetFullPath(input), result.CommonRoot);
        SourceFile file = Assert.Single(result.Files);
        Assert.Equal("sub/page.tif", file.RelativePath);
    }

    [Fact]
    public void FindCommonRoot_PosixPaths_PreserveLeadingSeparator() {
        string root = SourceScanner.FindCommonRoot(
            new[] { "/home/alice/scans", "/home/alice/scans/sub/deep" },
            '/',
            '/',
            StringComparison.Ordinal);

        Assert.Equal("/home/alice/scans", root);
    }

    [Fact]
    public void FindCommonRoot_PosixPathsWithNoCommonSegments_ReturnRoot() {
        string root = SourceScanner.FindCommonRoot(
            new[] { "/home/alice", "/opt/bob" },
            '/',
            '/',
            StringComparison.Ordinal);

        Assert.Equal("/", root);
    }

    [Fact]
    public void FindCommonRoot_WindowsPaths_PreserveDriveRoot() {
        string root = SourceScanner.FindCommonRoot(
            new[] { "C:\\Users\\alice\\scans", "C:\\Users\\alice\\scans\\sub" },
            '\\',
            '/',
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal("C:\\Users\\alice\\scans", root);
    }

    [Fact]
    public void FindCommonRoot_UncPaths_PreserveShareRoot() {
        string root = SourceScanner.FindCommonRoot(
            new[] { "\\\\server\\share\\scans\\a", "\\\\server\\share\\scans\\b" },
            '\\',
            '/',
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal("\\\\server\\share\\scans", root);
    }

    [Fact]
    public void Scan_LogicalSources_SkipsInvalidEntriesAndKeepsValidFiles() {
        using var temp = new TempDirectory();
        string valid = temp.CreateFile("capture/valid.png");
        string unsupported = temp.CreateFile("capture/valid.txt");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.LogicalSources.Add(new ImportSource(valid, "scans/valid.png"));
        request.LogicalSources.Add(new ImportSource(valid, "scans/../escape.png"));
        request.LogicalSources.Add(new ImportSource(valid, "scans/./dot.png"));
        request.LogicalSources.Add(new ImportSource(valid, "   "));
        request.LogicalSources.Add(new ImportSource(unsupported, "scans/valid.txt"));
        request.LogicalSources.Add(new ImportSource(
            Path.Combine(temp.Root, "missing.png"),
            "scans/missing.png"));

        ScanResult result = SourceScanner.Scan(request);

        SourceFile file = Assert.Single(result.Files);
        Assert.Equal(valid, file.FullPath);
        Assert.Equal("valid.png", file.RelativePath);
        Assert.Equal("scans", result.CommonRoot);
        Assert.Null(result.RootName);
        Assert.Equal(5, result.Skipped.Count);
        Assert.Contains(result.Skipped, item => item.Contains("invalid logical path", StringComparison.Ordinal));
        Assert.Contains(result.Skipped, item => item.Contains("unsupported extension", StringComparison.Ordinal));
        Assert.Contains(result.Skipped, item => item.Contains("not found", StringComparison.Ordinal));
    }

    [Fact]
    public void Scan_LogicalSourcesWithoutCommonFolder_UsesArchiveRootName() {
        using var temp = new TempDirectory();
        string first = temp.CreateFile("capture/one.png");
        string second = temp.CreateFile("capture/two.png");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.LogicalSources.Add(new ImportSource(first, "scans/one.png"));
        request.LogicalSources.Add(new ImportSource(second, "photos/two.png"));

        ScanResult result = SourceScanner.Scan(request);

        Assert.Equal("archive", result.RootName);
        Assert.Equal(string.Empty, result.CommonRoot);
        Assert.Equal(
            new[] { "photos/two.png", "scans/one.png" },
            result.Files.Select(file => file.RelativePath).OrderBy(path => path, StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void ImportPlanner_MixedLogicalSourcesWithoutRootFolder_KeepsLogicalFolders() {
        using var temp = new TempDirectory();
        temp.CreateFile("docs/existing.png");
        string scan = temp.CreateFile("capture/scan.png");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            PreserveHierarchy = true,
        };
        request.Sources.Add(Path.Combine(temp.Root, "docs"));
        request.LogicalSources.Add(new ImportSource(scan, "scans/scan.png"));

        ImportPlan plan = ImportPlanner.Create(request);

        string[] paths = plan.Tree.EnumeratePages()
            .Select(page => page.Path)
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "existing.png", "scans/scan.png" }, paths);
    }}
