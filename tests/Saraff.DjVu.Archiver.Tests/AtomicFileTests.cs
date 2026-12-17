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
    public void TryRestoreBackup_RestoresInterruptedInPlaceWrite() {
        using var temp = new TempDirectory();
        string path = temp.CreateFile("archive.djvu", "partial archive");
        temp.CreateFile("archive.djvu.bak", "original archive");

        Assert.True(AtomicFile.TryRestoreBackup(path));

        Assert.Equal("original archive", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".bak"));
        Assert.False(AtomicFile.TryRestoreBackup(path));
    }
}
