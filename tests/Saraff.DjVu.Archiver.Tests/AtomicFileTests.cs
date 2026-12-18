using System;
using System.IO;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class AtomicFileTests {

    [Fact]
    public void WriteAllBytesAllowLocked_LockedDestination_PreservesOriginalAndLeavesNoBackup() {
        if (!OperatingSystem.IsWindows()) {
            return;
        }
        using var temp = new TempDirectory();
        string path = temp.CreateFile("archive.djvu", "original archive");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.ThrowsAny<IOException>(() =>
            AtomicFile.WriteAllBytesAllowLocked(path, new byte[] { 1, 2, 3 }));

        Assert.Equal("original archive", File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.bak"));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void WriteAllBytesAllowLocked_SharedDestination_WritesInPlaceAndLeavesNoBackup() {
        if (!OperatingSystem.IsWindows()) {
            return;
        }
        using var temp = new TempDirectory();
        string path = temp.CreateFile("archive.djvu", "original archive");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

        AtomicFile.WriteAllBytesAllowLocked(path, new byte[] { 1, 2, 3 });

        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(path));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.bak"));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void TryRestoreBackup_IgnoresUnmarkedBackup() {
        using var temp = new TempDirectory();
        string path = temp.CreateFile("archive.djvu", "current archive");
        string backup = temp.CreateFile("archive.djvu.bak", "unrelated backup");

        Assert.False(AtomicFile.TryRestoreBackup(path));

        Assert.Equal("current archive", File.ReadAllText(path));
        Assert.True(File.Exists(backup));
    }

    [Fact]
    public void TryRestoreBackup_RestoresMarkedInterruptedInPlaceWrite() {
        using var temp = new TempDirectory();
        string path = temp.CreateFile("archive.djvu", "partial archive");
        string backup = temp.CreateFile("archive.djvu.dvfolio-atomic.bak", "original archive");
        string pending = temp.CreateFile("archive.djvu.dvfolio-atomic.pending", "");

        Assert.True(AtomicFile.TryRestoreBackup(path));

        Assert.Equal("original archive", File.ReadAllText(path));
        Assert.False(File.Exists(backup));
        Assert.False(File.Exists(pending));
        Assert.False(AtomicFile.TryRestoreBackup(path));
    }
}
