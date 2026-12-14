using System;
using System.IO;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ArchivePathSanitizerTests {

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con.txt", "_con.txt")]
    [InlineData("a:b", "a_b")]
    [InlineData("a/b", "a_b")]
    [InlineData("name. ", "name")]
    public void SanitizeSegment_ReplacesInvalidAndReservedNames(string input, string expected) {
        Assert.Equal(expected, ArchivePathSanitizer.SanitizeSegment(input));
    }

    [Fact]
    public void SanitizeRelativePath_RejectsTraversal() {
        Assert.Throws<ArgumentException>(() => ArchivePathSanitizer.SanitizeRelativePath("../escape.tif"));
    }

    [Fact]
    public void SanitizeRelativePath_RejectsAbsolutePath() {
        Assert.Throws<ArgumentException>(() => ArchivePathSanitizer.SanitizeRelativePath("C:/escape.tif"));
        Assert.Throws<ArgumentException>(() => ArchivePathSanitizer.SanitizeRelativePath("/escape.tif"));
    }

    [Fact]
    public void SanitizeRelativePath_KeepsNestedPath() {
        Assert.Equal("2024/01/page.tif", ArchivePathSanitizer.SanitizeRelativePath("2024\\01\\page.tif"));
    }

    [Fact]
    public void ResolveUnderRoot_PreventsEscape() {
        string root = Path.Combine(Path.GetTempPath(), "dvfolio-root-" + Guid.NewGuid().ToString("N"));
        Assert.Throws<InvalidOperationException>(
            () => ArchivePathSanitizer.ResolveUnderRoot(root, "../escape.tif"));
    }

    [Fact]
    public void MakeUniqueRelativePath_AddsSuffixBeforeExtension() {
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "page.tif" };
        string unique = ArchivePathSanitizer.MakeUniqueRelativePath("page.tif", used);
        Assert.Equal("page (2).tif", unique);
    }
}
