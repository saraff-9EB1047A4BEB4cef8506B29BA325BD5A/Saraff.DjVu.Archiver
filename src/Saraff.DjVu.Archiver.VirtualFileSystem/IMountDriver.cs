using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// Platform-specific host that exposes a <see cref="MountSession"/> to the OS.
/// </summary>
public interface IMountDriver {

    /// <summary>
    /// Gets the driver identifier, for example "winfsp" or "fuse3".
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Gets whether the driver can currently mount archives.
    /// </summary>
    MountAvailability GetAvailability();

    /// <summary>
    /// Starts a read-only mount. The call returns after the volume is ready.
    /// </summary>
    IMountedVolume Mount(
        MountSession session,
        string? mountPoint,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// An active mounted volume.
/// </summary>
public interface IMountedVolume : IDisposable {

    string MountPoint { get; }

    bool IsReadOnly { get; }

    /// <summary>
    /// Completes when the volume is unmounted or the host stops.
    /// </summary>
    Task WaitForTerminationAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Requests a graceful unmount.
    /// </summary>
    Task UnmountAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Driver used when virtual file systems are not supported on the current platform.
/// </summary>
public sealed class UnsupportedMountDriver : IMountDriver {

    private readonly MountAvailability availability;

    public UnsupportedMountDriver(string hint = "Virtual file system mounting is not supported on this platform.") {
        this.availability = new MountAvailability(false, "unsupported", "Unsupported platform.", hint);
    }

    public string Name => this.availability.DriverName;

    public MountAvailability GetAvailability() => this.availability;

    public IMountedVolume Mount(
        MountSession session,
        string? mountPoint,
        CancellationToken cancellationToken = default) {

        throw new MountUnavailableException(this.availability.InstallHint ?? this.availability.Detail ?? "Unsupported.", this.availability);
    }
}
