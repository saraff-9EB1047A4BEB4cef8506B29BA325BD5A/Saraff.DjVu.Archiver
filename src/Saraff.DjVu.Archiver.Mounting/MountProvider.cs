using System;
using Saraff.DjVu.Archiver.VirtualFileSystem;

namespace Saraff.DjVu.Archiver.Mounting;

/// <summary>
/// Creates the default platform mount driver.
/// </summary>
public static class MountProvider {

    public static IMountDriver CreateDefault() {
        if (OperatingSystem.IsWindows()) {
            return new Windows.WinFspMountDriver();
        }
        if (OperatingSystem.IsLinux()) {
            return new Linux.Fuse3MountDriver();
        }
        return new UnsupportedMountDriver();
    }
}
