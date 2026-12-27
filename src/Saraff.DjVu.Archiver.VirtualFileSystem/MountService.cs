using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// Coordinates active mounts, persisted mount state and unmounting.
/// </summary>
public sealed class MountService : IDisposable {

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;
    private readonly IMountDriver driver;
    private readonly Func<string, ArchiveInfo> inspector;
    private readonly MountRegistry registry;
    private readonly object syncRoot = new();
    private readonly Dictionary<string, ActiveMount> active = new(PathComparer);
    private readonly MountControlServer? controlServer;
    private readonly int processId = Environment.ProcessId;
    private readonly long processStartUtcTicks = GetCurrentProcessStartUtcTicks();
    private bool disposed;

    public MountService(
        IMountDriver driver,
        string? stateDirectory = null,
        Func<string, ArchiveInfo>? inspector = null,
        bool enableControlServer = true) {

        this.driver = driver ?? throw new ArgumentNullException(nameof(driver));
        this.inspector = inspector ?? ArchiveInspector.Read;
        this.registry = new MountRegistry(stateDirectory ?? GetDefaultStateDirectory());
        this.controlServer = enableControlServer
            ? new MountControlServer(mountPoint => this.UnmountAsync(mountPoint, CancellationToken.None))
            : null;
    }

    public string DriverName => this.driver.Name;

    public string StateDirectory => Path.GetDirectoryName(this.registry.FilePath) ?? "";

    public MountAvailability GetAvailability() => this.driver.GetAvailability();

    /// <summary>
    /// Gets the default per-user directory used for mount state.
    /// </summary>
    public static string GetDefaultStateDirectory() {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SARAFF",
            "DjVuFolio");
    }

    /// <summary>
    /// Mounts an archive in read-only mode and returns a lease that owns the mount.
    /// </summary>
    public MountLease Mount(MountOptions options, CancellationToken cancellationToken = default) {
        this.ThrowIfDisposed();
        if (options == null) {
            throw new ArgumentNullException(nameof(options));
        }
        options.Validate();
        MountAvailability availability = this.driver.GetAvailability();
        if (!availability.IsSupported) {
            string message = availability.Detail ?? "Virtual file system mounting is not available.";
            if (!string.IsNullOrWhiteSpace(availability.InstallHint)) {
                message += " " + availability.InstallHint;
            }
            throw new MountUnavailableException(message, availability);
        }
        string archivePath = Path.GetFullPath(options.ArchivePath);
        if (!File.Exists(archivePath)) {
            throw new FileNotFoundException("The archive file does not exist.", archivePath);
        }
        options = options with {
            ArchivePath = archivePath,
            WorkDirectory = options.WorkDirectory ?? Path.Combine(this.StateDirectory, "MountWork"),
        };
        cancellationToken.ThrowIfCancellationRequested();
        ArchiveInfo info = this.inspector(archivePath);
        var session = new MountSession(info, options);
        IMountedVolume volume;
        try {
            cancellationToken.ThrowIfCancellationRequested();
            volume = this.driver.Mount(session, options.MountPoint, cancellationToken);
            try {
                this.controlServer?.EnsureStarted();
            } catch {
                volume.Dispose();
                throw;
            }
        } catch {
            session.Dispose();
            throw;
        }
        string mountPoint = volume.MountPoint;
        var status = new MountStatus {
            ArchivePath = archivePath,
            MountPoint = mountPoint,
            View = options.View.ToString().ToLowerInvariant(),
            Format = options.Format?.ToString().ToLowerInvariant(),
            Dpi = options.Dpi,
            Label = session.Label,
            ProcessId = this.processId,
            ProcessStartUtcTicks = this.processStartUtcTicks,
            StartedUtc = DateTimeOffset.UtcNow,
            IsReadOnly = session.IsReadOnly,
            ArchiveLength = session.ArchiveLength,
            ArchiveLastWriteUtcTicks = session.ArchiveLastWriteUtcTicks,
            IsStale = false,
            ControlEndpoint = this.controlServer?.Endpoint,
            ControlToken = this.controlServer?.Token,
        };
        var activeMount = new ActiveMount(session, volume, status);
        lock (this.syncRoot) {
            if (this.active.ContainsKey(mountPoint)) {
                volume.Dispose();
                session.Dispose();
                throw new MountException("The mount point is already in use: " + mountPoint);
            }
            this.active[mountPoint] = activeMount;
        }
        this.CleanupDeadRegistryEntries();
        this.registry.Add(status);
        session.ArchiveSaved += () => this.UpdateSavedMount(activeMount);
        return new MountLease(this, status);
    }

    /// <summary>
    /// Lists active and externally registered mounts, with freshness information.
    /// </summary>
    public IReadOnlyList<MountStatus> List() {
        this.CleanupDeadRegistryEntries();
        var result = new List<MountStatus>();
        var seen = new HashSet<string>(PathComparer);
        lock (this.syncRoot) {
            foreach (ActiveMount mount in this.active.Values) {
                if (mount.Unmounted) {
                    continue;
                }
                MountStatus status = mount.Status with {
                    IsReadOnly = mount.Session.IsReadOnly,
                    IsStale = mount.Session.CheckStale(),
                    WriteError = mount.Session.LastWriteError,
                };
                result.Add(status);
                seen.Add(status.MountPoint);
            }
        }
        foreach (MountStatus stored in this.registry.Load()) {
            if (!seen.Add(stored.MountPoint)) {
                continue;
            }
            result.Add(stored with { IsStale = IsArchiveStale(stored) });
        }
        return result;
    }

    /// <summary>
    /// Gets a single mount by mount point or archive path.
    /// </summary>
    public MountStatus? GetStatus(string target) {
        if (string.IsNullOrWhiteSpace(target)) {
            return null;
        }
        return this.List().FirstOrDefault(
            item => MatchesTarget(item, target));
    }

    /// <summary>
    /// Waits until a mounted volume stops, then removes its state.
    /// </summary>
    public async Task WaitForTerminationAsync(string target, CancellationToken cancellationToken = default) {
        ActiveMount? mount = this.FindActive(target);
        if (mount == null) {
            return;
        }
        await mount.Volume.WaitForTerminationAsync(cancellationToken).ConfigureAwait(false);
        await this.CompleteActiveAsync(mount, requestUnmount: false, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Unmounts an active volume or requests unmount of an externally hosted mount.
    /// </summary>
    public async Task<bool> UnmountAsync(string target, CancellationToken cancellationToken = default) {
        if (string.IsNullOrWhiteSpace(target)) {
            return false;
        }
        ActiveMount? activeMount = this.FindActive(target);
        if (activeMount != null) {
            try {
                await this.CompleteActiveAsync(activeMount, requestUnmount: true, cancellationToken).ConfigureAwait(false);
                return true;
            } catch (MountException) {
                return false;
            }
        }

        MountStatus? stored = this.registry.Load().FirstOrDefault(item => MatchesTarget(item, target));
        if (stored == null) {
            return false;
        }
        if (IsProcessDead(stored)) {
            if (OperatingSystem.IsLinux()) {
                TryUnmountFuse(stored.MountPoint);
            }
            this.registry.Remove(stored.MountPoint);
            return true;
        }
        if (await MountControlServer.TrySendUnmountAsync(stored, cancellationToken).ConfigureAwait(false)) {
            await this.WaitForRegistryRemovalAsync(stored.MountPoint, cancellationToken).ConfigureAwait(false);
            return true;
        }
        if (OperatingSystem.IsLinux() && TryUnmountFuse(stored.MountPoint)) {
            await this.WaitForRegistryRemovalAsync(stored.MountPoint, cancellationToken).ConfigureAwait(false);
            this.registry.Remove(stored.MountPoint);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Force-unmounts a stale externally hosted mount when the platform allows it.
    /// </summary>
    public bool ForceUnmount(string target) {
        if (string.IsNullOrWhiteSpace(target)) {
            return false;
        }
        if (this.FindActive(target) != null) {
            return false;
        }
        MountStatus? stored = this.registry.Load().FirstOrDefault(item => MatchesTarget(item, target));
        if (stored == null) {
            return false;
        }
        if (OperatingSystem.IsLinux() && TryUnmountFuse(stored.MountPoint)) {
            this.registry.Remove(stored.MountPoint);
            return true;
        }
        if (IsProcessDead(stored)) {
            this.registry.Remove(stored.MountPoint);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Unmounts all volumes owned by this service.
    /// </summary>
    public async Task UnmountAllAsync(CancellationToken cancellationToken = default) {
        List<string> mountPoints;
        lock (this.syncRoot) {
            mountPoints = this.active.Values
                .Where(mount => !mount.Unmounted)
                .Select(mount => mount.Status.MountPoint)
                .ToList();
        }
        foreach (string mountPoint in mountPoints) {
            try {
                await this.UnmountAsync(mountPoint, cancellationToken).ConfigureAwait(false);
            } catch (Exception) when (cancellationToken.IsCancellationRequested) {
                break;
            }
        }
        this.registry.RemoveByProcess(this.processId, this.processStartUtcTicks);
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (this.disposed) {
            return;
        }
        this.disposed = true;
        try {
            this.UnmountAllAsync(CancellationToken.None).GetAwaiter().GetResult();
        } catch (Exception) {
        }
        this.controlServer?.Dispose();
    }

    private async Task CompleteActiveAsync(
        ActiveMount mount,
        bool requestUnmount,
        CancellationToken cancellationToken) {

        await mount.UnmountGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if (mount.Unmounted) {
                return;
            }
            if (requestUnmount) {
                await mount.Volume.UnmountAsync(cancellationToken).ConfigureAwait(false);
            }
            Task termination = mount.Volume.WaitForTerminationAsync(CancellationToken.None);
            Task completed = await Task.WhenAny(
                termination,
                Task.Delay(TimeSpan.FromSeconds(15), CancellationToken.None)).ConfigureAwait(false);
            if (completed != termination) {
                throw new MountException(
                    "The mounted volume did not terminate in time: " + mount.Status.MountPoint);
            }
            await termination.ConfigureAwait(false);
            Exception? flushError = null;
            if (!mount.Session.IsReadOnly) {
                try {
                    mount.Session.Flush();
                } catch (Exception exception) {
                    flushError = exception;
                }
            }
            mount.Unmounted = true;
            lock (this.syncRoot) {
                this.active.Remove(mount.Status.MountPoint);
            }
            this.registry.Remove(mount.Status.MountPoint);
            try {
                mount.Volume.Dispose();
            } catch (Exception) {
            }
            try {
                mount.Session.Dispose();
            } catch (Exception) {
            }
            if (flushError == null && !string.IsNullOrWhiteSpace(mount.Session.LastWriteError)) {
                flushError = new MountException(mount.Session.LastWriteError!);
            }
            if (flushError != null) {
                throw new MountException(
                    "Failed to save changes before unmount: " + flushError.Message,
                    flushError);
            }
        } finally {
            mount.UnmountGate.Release();
        }
    }

    private async Task WaitForRegistryRemovalAsync(string mountPoint, CancellationToken cancellationToken) {
        for (int attempt = 0; attempt < 20; attempt++) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!this.registry.Load().Any(
                item => string.Equals(item.MountPoint, mountPoint, PathComparison))) {
                return;
            }
            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    private ActiveMount? FindActive(string target) {
        lock (this.syncRoot) {
            foreach (ActiveMount mount in this.active.Values) {
                if (MatchesTarget(mount.Status, target)) {
                    return mount;
                }
            }
        }
        return null;
    }

    private static bool MatchesTarget(MountStatus status, string target) {
        if (MatchesPath(status.MountPoint, target) || MatchesPath(status.ArchivePath, target)) {
            return true;
        }
        try {
            string fullPath = Path.GetFullPath(target);
            return MatchesPath(status.MountPoint, fullPath)
                || MatchesPath(status.ArchivePath, fullPath);
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is NotSupportedException
            || exception is PathTooLongException) {
            return false;
        }
    }

    private static bool MatchesPath(string left, string right) {
        return string.Equals(left, right, PathComparison);
    }

    private void UpdateSavedMount(ActiveMount mount) {
        if (mount.Unmounted) {
            return;
        }
        MountStatus updated = mount.Status with {
            ArchiveLength = mount.Session.ArchiveLength,
            ArchiveLastWriteUtcTicks = mount.Session.ArchiveLastWriteUtcTicks,
            WriteError = mount.Session.LastWriteError,
            IsStale = false,
        };
        mount.Status = updated;
        this.registry.Update(updated.MountPoint, existing => existing with {
            ArchiveLength = updated.ArchiveLength,
            ArchiveLastWriteUtcTicks = updated.ArchiveLastWriteUtcTicks,
            WriteError = updated.WriteError,
        });
    }

    private void CleanupDeadRegistryEntries() {
        foreach (MountStatus status in this.registry.Load()) {
            if (!IsProcessDead(status)) {
                continue;
            }
            if (OperatingSystem.IsLinux() && !string.IsNullOrWhiteSpace(status.MountPoint)) {
                TryUnmountFuse(status.MountPoint);
            }
            this.registry.Remove(status.MountPoint);
        }
    }

    private static bool IsProcessDead(MountStatus status) {
        if (status.ProcessId <= 0) {
            return true;
        }
        try {
            using Process process = Process.GetProcessById(status.ProcessId);
            if (process.HasExited) {
                return true;
            }
            if (status.ProcessStartUtcTicks != 0) {
                long startTicks = process.StartTime.ToUniversalTime().Ticks;
                return Math.Abs(startTicks - status.ProcessStartUtcTicks) > TimeSpan.TicksPerSecond;
            }
            return false;
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is InvalidOperationException
            || exception is System.ComponentModel.Win32Exception) {
            return true;
        }
    }

    private static bool IsArchiveStale(MountStatus status) {
        try {
            var fileInfo = new FileInfo(status.ArchivePath);
            if (!fileInfo.Exists) {
                return true;
            }
            return fileInfo.Length != status.ArchiveLength
                || fileInfo.LastWriteTimeUtc.Ticks != status.ArchiveLastWriteUtcTicks;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            return true;
        }
    }

    private static bool TryUnmountFuse(string mountPoint) {
        try {
            var startInfo = new ProcessStartInfo("fusermount3") {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.ArgumentList.Add("-u");
            startInfo.ArgumentList.Add(mountPoint);
            using Process? process = Process.Start(startInfo);
            if (process == null) {
                return false;
            }
            if (!process.WaitForExit(10_000)) {
                try {
                    process.Kill(entireProcessTree: true);
                } catch (InvalidOperationException) {
                }
                return false;
            }
            return process.ExitCode == 0;
        } catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception
            || exception is IOException
            || exception is InvalidOperationException) {
            return false;
        }
    }

    private static long GetCurrentProcessStartUtcTicks() {
        try {
            using Process process = Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime().Ticks;
        } catch (Exception) {
            return 0;
        }
    }

    private void ThrowIfDisposed() {
        if (this.disposed) {
            throw new ObjectDisposedException(nameof(MountService));
        }
    }

    private sealed class ActiveMount {

        public ActiveMount(MountSession session, IMountedVolume volume, MountStatus status) {
            this.Session = session;
            this.Volume = volume;
            this.Status = status;
        }

        public MountSession Session { get; }

        public IMountedVolume Volume { get; }

        public MountStatus Status { get; set; }

        public SemaphoreSlim UnmountGate { get; } = new(1, 1);

        public bool Unmounted { get; set; }
    }
}

/// <summary>
/// Represents one active mount owned by a <see cref="MountService"/>.
/// </summary>
public sealed class MountLease : IDisposable {

    private readonly MountService service;
    private readonly MountStatus initialStatus;
    private int disposed;

    internal MountLease(MountService service, MountStatus status) {
        this.service = service;
        this.initialStatus = status;
    }

    public string MountPoint => this.initialStatus.MountPoint;

    public MountStatus Status => this.service.GetStatus(this.initialStatus.MountPoint) ?? this.initialStatus;

    public Task WaitForTerminationAsync(CancellationToken cancellationToken = default) {
        return this.service.WaitForTerminationAsync(this.initialStatus.MountPoint, cancellationToken);
    }

    public Task<bool> UnmountAsync(CancellationToken cancellationToken = default) {
        return this.service.UnmountAsync(this.initialStatus.MountPoint, cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0) {
            return;
        }
        try {
            this.service.UnmountAsync(this.initialStatus.MountPoint, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        } catch (Exception) {
        }
    }
}
