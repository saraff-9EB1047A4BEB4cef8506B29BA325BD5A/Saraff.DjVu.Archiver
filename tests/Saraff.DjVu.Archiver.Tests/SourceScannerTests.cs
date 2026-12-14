using System;
using System.IO;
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
}
