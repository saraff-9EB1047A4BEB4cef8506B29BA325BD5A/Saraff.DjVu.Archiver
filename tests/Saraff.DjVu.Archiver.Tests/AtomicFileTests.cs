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
}
