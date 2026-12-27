using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.VirtualFileSystem;

namespace Saraff.DjVu.Archiver.Mounting.Linux;

/// <summary>
/// FUSE3 mount driver for Linux. Uses libfuse3 directly through P/Invoke.
/// </summary>
public sealed class Fuse3MountDriver : IMountDriver {

    public string Name => "fuse3";

    public MountAvailability GetAvailability() {
        if (!OperatingSystem.IsLinux()) {
            return new MountAvailability(false, this.Name, "FUSE3 is only available on Linux.");
        }
        if (RuntimeInformation.ProcessArchitecture != Architecture.X64) {
            return new MountAvailability(
                false,
                this.Name,
                "FUSE3 mount is currently supported on x64 Linux only.",
                "Build/run on x64 Linux or use the CLI/WebDAV fallback when available.");
        }
        string? library = FuseNative.FindAvailableLibrary();
        if (library == null) {
            return new MountAvailability(
                false,
                this.Name,
                "libfuse3.so.3/libfuse3.so.4 is not installed.",
                "Install fuse3/libfuse3 (for example: sudo apt install fuse3).");
        }
        if (FindExecutable("fusermount3") == null) {
            return new MountAvailability(
                false,
                this.Name,
                "fusermount3 is not installed.",
                "Install the fuse3 package (for example: sudo apt install fuse3).");
        }
        return new MountAvailability(true, this.Name, library);
    }

    public IMountedVolume Mount(
        MountSession session,
        string? mountPoint,
        CancellationToken cancellationToken = default) {

        if (session == null) {
            throw new ArgumentNullException(nameof(session));
        }
        MountAvailability availability = this.GetAvailability();
        if (!availability.IsSupported) {
            throw new MountUnavailableException(
                availability.Detail + (string.IsNullOrWhiteSpace(availability.InstallHint) ? "" : " " + availability.InstallHint),
                availability);
        }
        cancellationToken.ThrowIfCancellationRequested();
        string target = ResolveMountPoint(mountPoint, session.ArchivePath);
        Directory.CreateDirectory(target);
        if (Directory.EnumerateFileSystemEntries(target).Any()) {
            throw new MountException("The mount point directory is not empty: " + target);
        }
        var state = new FuseMountState(session, target);
        try {
            state.Start();
        } catch {
            state.Dispose();
            throw;
        }
        return state;
    }

    private static string ResolveMountPoint(string? mountPoint, string archivePath) {
        if (!string.IsNullOrWhiteSpace(mountPoint)) {
            return Path.GetFullPath(mountPoint!);
        }
        string stem = Path.GetFileNameWithoutExtension(archivePath);
        if (string.IsNullOrWhiteSpace(stem)) {
            stem = "djvu";
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "mnt",
            stem);
    }

    internal static string? FindExecutable(string name) {
        string? path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path)) {
            return null;
        }
        foreach (string directory in path!.Split(Path.PathSeparator)) {
            if (string.IsNullOrWhiteSpace(directory)) {
                continue;
            }
            string candidate = Path.Combine(directory.Trim(), name);
            if (File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }
}

internal sealed class FuseMountState : IMountedVolume {

    private readonly MountSession session;
    private readonly string mountPoint;
    private readonly FuseCallbacks callbacks;
    private readonly FuseOperations operations;
    private readonly TaskCompletionSource<bool> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<int> terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly GCHandle stateHandle;
    private readonly List<IntPtr> allocatedStrings = new();
    private Thread? thread;
    private IntPtr fuseHandle;
    private int disposed;
    private int unmountRequested;

    public FuseMountState(MountSession session, string mountPoint) {
        this.session = session;
        this.mountPoint = mountPoint;
        this.callbacks = new FuseCallbacks(this);
        this.stateHandle = GCHandle.Alloc(this);
        this.operations = this.callbacks.BuildOperations();
    }

    public string MountPoint => this.mountPoint;

    public bool IsReadOnly => !this.session.IsWritable;

    public IntPtr PrivateData => GCHandle.ToIntPtr(this.stateHandle);

    public MountSession Session => this.session;

    public FuseCallbacks Callbacks => this.callbacks;

    internal void SetFuseHandle(IntPtr handle) {
        this.fuseHandle = handle;
    }

    internal void MarkMounted() {
        this.ready.TrySetResult(true);
    }

    internal void InvalidatePath(string path) {
        IntPtr handle = this.fuseHandle;
        if (handle == IntPtr.Zero || string.IsNullOrEmpty(path) || this.disposed != 0) {
            return;
        }
        IntPtr utf8 = Marshal.StringToCoTaskMemUTF8(path);
        try {
            FuseNative.FuseInvalidatePath(handle, utf8);
        } catch (Exception) {
        } finally {
            Marshal.FreeCoTaskMem(utf8);
        }
    }

    public void Start() {
        this.thread = new Thread(this.Run) {
            IsBackground = true,
            Name = "SARAFF-DjVuFolio-FUSE",
        };
        this.thread.Start();
        try {
            if (!this.ready.Task.Wait(TimeSpan.FromSeconds(10))) {
                throw new MountException("FUSE mount did not become ready in time.");
            }
        } catch (AggregateException exception) {
            throw new MountException(
                exception.InnerException?.Message ?? "FUSE mount failed.",
                exception.InnerException ?? exception);
        }
        this.ready.Task.GetAwaiter().GetResult();
    }

    private void Run() {
        IntPtr? argv = null;
        try {
            (int argc, IntPtr argvPointer) = this.BuildArguments();
            argv = argvPointer;
            FuseOperations operations = this.operations;
            int result = FuseNative.FuseMainReal(argc, argvPointer, ref operations, (nuint)Marshal.SizeOf<FuseOperations>(), this.PrivateData);
            this.terminated.TrySetResult(result);
            if (!this.ready.Task.IsCompleted) {
                string message = "FUSE mount failed";
                if (result != 0) {
                    message += " with exit code " + result.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                this.ready.TrySetException(new MountException(message + "."));
            }
        } catch (Exception exception) {
            this.terminated.TrySetResult(-1);
            if (!this.ready.Task.IsCompleted) {
                this.ready.TrySetException(new MountException("FUSE mount failed: " + exception.Message, exception));
            }
        } finally {
            if (argv.HasValue) {
                Marshal.FreeHGlobal(argv.Value);
            }
            FuseMountState.FreeArgs(this.allocatedStrings);
            this.allocatedStrings.Clear();
        }
    }

    public Task WaitForTerminationAsync(CancellationToken cancellationToken = default) {
        return this.terminated.Task.WaitAsync(cancellationToken);
    }

    public async Task UnmountAsync(CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref this.unmountRequested, 1) == 0) {
            IntPtr handle = this.fuseHandle;
            if (handle != IntPtr.Zero) {
                try {
                    FuseNative.FuseExit(handle);
                } catch (Exception) {
                }
            }
        }
        Task finished = await Task.WhenAny(
            this.terminated.Task,
            Task.Delay(TimeSpan.FromSeconds(3), cancellationToken)).ConfigureAwait(false);
        if (finished != this.terminated.Task) {
            TryExternalUnmount(this.mountPoint);
            finished = await Task.WhenAny(
                this.terminated.Task,
                Task.Delay(TimeSpan.FromSeconds(5), cancellationToken)).ConfigureAwait(false);
        }
        if (finished != this.terminated.Task) {
            throw new MountException("The FUSE volume did not detach in time: " + this.mountPoint);
        }
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0) {
            return;
        }
        if (Interlocked.Exchange(ref this.unmountRequested, 1) == 0) {
            IntPtr handle = this.fuseHandle;
            if (handle != IntPtr.Zero) {
                try {
                    FuseNative.FuseExit(handle);
                } catch (Exception) {
                }
            }
        }
        this.ready.TrySetCanceled();
        Thread? worker = this.thread;
        if (worker != null) {
            if (!worker.Join(TimeSpan.FromSeconds(5))) {
                TryExternalUnmount(this.mountPoint);
                if (!worker.Join(TimeSpan.FromSeconds(5))) {
                    return;
                }
            }
        }
        if (this.stateHandle.IsAllocated) {
            this.stateHandle.Free();
        }
    }

    private (int Argc, IntPtr Argv) BuildArguments() {
        string[] args = {
            "dvfolio",
            this.mountPoint,
            "-f",
            "-o", this.session.IsWritable ? "rw" : "ro",
            "-o", "default_permissions",
            "-o", "fsname=SARAFF-DjVuFolio",
            "-o", "subtype=dvufolio",
        };
        IntPtr argv = Marshal.AllocHGlobal((args.Length + 1) * IntPtr.Size);
        for (int i = 0; i < args.Length; i++) {
            IntPtr value = Marshal.StringToCoTaskMemUTF8(args[i]);
            this.allocatedStrings.Add(value);
            Marshal.WriteIntPtr(argv, i * IntPtr.Size, value);
        }
        Marshal.WriteIntPtr(argv, args.Length * IntPtr.Size, IntPtr.Zero);
        return (args.Length, argv);
    }

    internal static void FreeArgs(List<IntPtr> values) {
        foreach (IntPtr value in values) {
            if (value != IntPtr.Zero) {
                Marshal.FreeCoTaskMem(value);
            }
        }
    }

    private static bool TryExternalUnmount(string mountPoint) {
        try {
            string? executable = Fuse3MountDriver.FindExecutable("fusermount3");
            if (executable == null) {
                return false;
            }
            var startInfo = new ProcessStartInfo(executable) {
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
            if (!process.WaitForExit(5000)) {
                try {
                    process.Kill(entireProcessTree: true);
                } catch (InvalidOperationException) {
                }
                return false;
            }
            return process.ExitCode == 0;
        } catch (Exception) {
            return false;
        }
    }
}

internal sealed class FuseCallbacks {

    private readonly FuseMountState state;
    private readonly FuseOperations operations = new();
    private readonly FuseNative.GetAttrDelegate getAttr;
    private readonly FuseNative.InitDelegate init;
    private readonly FuseNative.ReadDelegate read;
    private readonly FuseNative.ReaddirDelegate readDir;
    private readonly FuseNative.StatfsDelegate statFs;
    private readonly FuseNative.OpenDelegate open;
    private readonly FuseNative.CreateDelegate create;
    private readonly FuseNative.WriteDelegate write;
    private readonly FuseNative.TruncateDelegate truncate;
    private readonly FuseNative.FlushDelegate flush;
    private readonly FuseNative.FsyncDelegate fsync;
    private readonly FuseNative.ReleaseDelegate release;
    private readonly FuseNative.MkdirDelegate mkdir;
    private readonly FuseNative.UnlinkDelegate unlink;
    private readonly FuseNative.RmdirDelegate rmdir;
    private readonly FuseNative.RenameDelegate rename;

    public FuseCallbacks(FuseMountState state) {
        this.state = state;
        this.getAttr = this.GetAttr;
        this.init = this.Init;
        this.read = this.Read;
        this.readDir = this.ReadDirectory;
        this.statFs = this.StatFs;
        this.open = this.Open;
        this.create = this.Create;
        this.write = this.Write;
        this.truncate = this.Truncate;
        this.flush = this.Flush;
        this.fsync = this.Fsync;
        this.release = this.Release;
        this.mkdir = this.Mkdir;
        this.unlink = this.Unlink;
        this.rmdir = this.Rmdir;
        this.rename = this.Rename;
        this.operations.getattr = Marshal.GetFunctionPointerForDelegate(this.getAttr);
        this.operations.init = Marshal.GetFunctionPointerForDelegate(this.init);
        this.operations.read = Marshal.GetFunctionPointerForDelegate(this.read);
        this.operations.readdir = Marshal.GetFunctionPointerForDelegate(this.readDir);
        this.operations.statfs = Marshal.GetFunctionPointerForDelegate(this.statFs);
        this.operations.open = Marshal.GetFunctionPointerForDelegate(this.open);
        this.operations.create = Marshal.GetFunctionPointerForDelegate(this.create);
        this.operations.write = Marshal.GetFunctionPointerForDelegate(this.write);
        this.operations.truncate = Marshal.GetFunctionPointerForDelegate(this.truncate);
        this.operations.flush = Marshal.GetFunctionPointerForDelegate(this.flush);
        this.operations.fsync = Marshal.GetFunctionPointerForDelegate(this.fsync);
        this.operations.release = Marshal.GetFunctionPointerForDelegate(this.release);
        this.operations.mkdir = Marshal.GetFunctionPointerForDelegate(this.mkdir);
        this.operations.unlink = Marshal.GetFunctionPointerForDelegate(this.unlink);
        this.operations.rmdir = Marshal.GetFunctionPointerForDelegate(this.rmdir);
        this.operations.rename = Marshal.GetFunctionPointerForDelegate(this.rename);
    }

    public FuseOperations BuildOperations() => this.operations;

    private IntPtr Init(IntPtr connection, IntPtr config) {
        try {
            IntPtr context = FuseNative.FuseGetContext();
            if (context != IntPtr.Zero) {
                IntPtr fuse = Marshal.ReadIntPtr(context, 0);
                IntPtr privateData = Marshal.ReadIntPtr(context, 24);
                this.state.SetFuseHandle(fuse);
                this.state.MarkMounted();
                return privateData;
            }
            this.state.MarkMounted();
        } catch (Exception) {
        }
        return this.state.PrivateData;
    }

    private int GetAttr(IntPtr pathPtr, IntPtr statBuffer, IntPtr fileInfo) {
        try {
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            MountNode? node = this.state.Session.FindNode(path);
            if (node == null) {
                return -LinuxErrno.NoEnt;
            }
            MountEntry entry = this.state.Session.GetEntry(node, ensureSize: node.IsRenderedContent);
            LinuxX64Stat.Fill(
                statBuffer,
                entry,
                node.IndexNumber,
                isDirectory: entry.IsDirectory,
                modifiedUtc: entry.ModifiedUtc,
                size: entry.Size,
                writable: this.state.Session.IsWritable);
            return 0;
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return -LinuxErrno.Io;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private long Read(IntPtr pathPtr, IntPtr buffer, nuint size, long offset, IntPtr fileInfo) {
        try {
            if (offset < 0) {
                return -LinuxErrno.Invalid;
            }
            int requested = size > (nuint)int.MaxValue
                ? int.MaxValue
                : (int)size;
            if (requested <= 0) {
                return 0;
            }
            OpenFileHandle? handle = this.GetHandle(fileInfo);
            PageLease? openLease = handle?.Lease;
            if (openLease != null) {
                if (offset >= openLease.Length) {
                    return 0;
                }
                int handleToRead = (int)Math.Min(requested, openLease.Length - offset);
                var handleBytes = new byte[handleToRead];
                int handleRead = openLease.Read(offset, handleBytes);
                if (handleRead > 0) {
                    Marshal.Copy(handleBytes, 0, buffer, handleRead);
                }
                return handleRead;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            MountNode? node = this.state.Session.FindNode(path);
            if (node == null) {
                return -LinuxErrno.NoEnt;
            }
            if (node.IsDirectory) {
                return -LinuxErrno.IsDir;
            }
            using PageLease lease = this.state.Session.OpenPage(node);
            if (offset >= lease.Length) {
                return 0;
            }
            int toRead = (int)Math.Min(requested, lease.Length - offset);
            var bytes = new byte[toRead];
            int read = lease.Read(offset, bytes);
            if (read > 0) {
                Marshal.Copy(bytes, 0, buffer, read);
            }
            return read;
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return -LinuxErrno.Io;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int ReadDirectory(
        IntPtr pathPtr,
        IntPtr buffer,
        IntPtr fillerPtr,
        long offset,
        IntPtr fileInfo,
        int flags) {

        try {
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            MountNode? node = this.state.Session.FindNode(path);
            if (node == null) {
                return -LinuxErrno.NoEnt;
            }
            if (!node.IsDirectory) {
                return -LinuxErrno.NotDir;
            }
            if (offset < 0) {
                return -LinuxErrno.Invalid;
            }
            var filler = Marshal.GetDelegateForFunctionPointer<FuseNative.FillDirDelegate>(fillerPtr);
            var names = new List<string> { ".", ".." };
            foreach (MountEntry entry in this.state.Session.ReadDirectory(node, ensureSizes: false)) {
                names.Add(entry.Name);
            }
            int start = (int)Math.Min(offset, names.Count);
            for (int index = start; index < names.Count; index++) {
                if (AddDirEntry(filler, buffer, names[index], IntPtr.Zero, index + 1L) != 0) {
                    return 0;
                }
            }
            return 0;
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return -LinuxErrno.Io;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int StatFs(IntPtr pathPtr, IntPtr buffer) {
        try {
            LinuxX64Stat.FillStatVfs(buffer, this.state.Session);
            return 0;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Open(IntPtr pathPtr, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            MountNode? node = session.FindNode(path);
            if (node == null) {
                return -LinuxErrno.NoEnt;
            }
            int flags = fileInfo == IntPtr.Zero ? 0 : Marshal.ReadInt32(fileInfo, 0);
            int accessMode = flags & 3;
            if (session.IsWritable) {
                EnableDirectIo(fileInfo);
            }
            if (accessMode == 0) {
                if (node.IsDirectory) {
                    return -LinuxErrno.IsDir;
                }
                PageLease lease = session.OpenPage(node);
                this.SetHandle(fileInfo, new OpenFileHandle(path, lease, writable: false));
                return 0;
            }
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            if (node.IsDirectory) {
                return -LinuxErrno.IsDir;
            }
            bool truncate = (flags & 0x200) != 0;
            session.OpenWriteFile(path, overwrite: truncate, truncate: truncate);
            this.SetHandle(fileInfo, new OpenFileHandle(path, null, writable: true));
            if (truncate) {
                this.state.InvalidatePath(path);
            }
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Create(IntPtr pathPtr, uint mode, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.CreateFile(path);
            EnableDirectIo(fileInfo);
            this.SetHandle(fileInfo, new OpenFileHandle(path, null, writable: true));
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private long Write(IntPtr pathPtr, IntPtr buffer, nuint size, long offset, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            MountWriteLease? lease = session.GetActiveWriteLease(path);
            if (lease == null) {
                return -LinuxErrno.BadF;
            }
            int length = size > (nuint)int.MaxValue ? int.MaxValue : (int)size;
            if (length <= 0) {
                return 0;
            }
            var bytes = new byte[length];
            Marshal.Copy(buffer, bytes, 0, length);
            lease.Write(offset, bytes);
            return length;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Truncate(IntPtr pathPtr, long size, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.TruncateFile(path, size);
            this.state.InvalidatePath(path);
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Flush(IntPtr pathPtr, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return 0;
            }
            OpenFileHandle? handle = this.GetHandle(fileInfo);
            if (handle != null && !handle.Writable) {
                return 0;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.GetActiveWriteLease(path)?.Flush();
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Fsync(IntPtr pathPtr, int dataOnly, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return 0;
            }
            OpenFileHandle? handle = this.GetHandle(fileInfo);
            if (handle != null && !handle.Writable) {
                return 0;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.GetActiveWriteLease(path)?.Flush();
            session.Flush();
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Release(IntPtr pathPtr, IntPtr fileInfo) {
        try {
            MountSession session = this.state.Session;
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            OpenFileHandle? handle = this.TakeHandle(fileInfo);
            try {
                if (handle != null) {
                    if (handle.Writable && session.IsWritable) {
                        MountWriteLease? lease = session.GetActiveWriteLease(path);
                        if (lease != null) {
                            lease.Dispose();
                            this.state.InvalidatePath(path);
                        }
                    }
                    return 0;
                }
                if (!session.IsWritable) {
                    return 0;
                }
                MountWriteLease? fallback = session.GetActiveWriteLease(path);
                if (fallback != null) {
                    fallback.Dispose();
                    this.state.InvalidatePath(path);
                }
                return 0;
            } finally {
                handle?.Dispose();
            }
        } catch (Exception) {
            return 0;
        }
    }

    private int Mkdir(IntPtr pathPtr, uint mode) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.CreateDirectory(path);
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Unlink(IntPtr pathPtr) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            string path = Marshal.PtrToStringUTF8(pathPtr) ?? "";
            session.Delete(path);
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private int Rmdir(IntPtr pathPtr) {
        return this.Unlink(pathPtr);
    }

    private int Rename(IntPtr oldPathPtr, IntPtr newPathPtr, uint flags) {
        try {
            MountSession session = this.state.Session;
            if (!session.IsWritable) {
                return -LinuxErrno.ReadOnly;
            }
            if ((flags & 2) != 0) {
                return -LinuxErrno.Invalid;
            }
            string oldPath = Marshal.PtrToStringUTF8(oldPathPtr) ?? "";
            string newPath = Marshal.PtrToStringUTF8(newPathPtr) ?? "";
            bool replaceIfExists = (flags & 1) == 0;
            session.Rename(oldPath, newPath, replaceIfExists);
            this.state.InvalidatePath(oldPath);
            this.state.InvalidatePath(newPath);
            return 0;
        } catch (MountWriteException exception) {
            return -MapErrno(exception.Code);
        } catch (MountStaleException) {
            return -LinuxErrno.Stale;
        } catch (Exception) {
            return -LinuxErrno.Io;
        }
    }

    private static int MapErrno(MountWriteError error) => error switch {
        MountWriteError.NotFound => LinuxErrno.NoEnt,
        MountWriteError.AlreadyExists => LinuxErrno.Exist,
        MountWriteError.Conflict => LinuxErrno.Exist,
        MountWriteError.NotDirectory => LinuxErrno.NotDir,
        MountWriteError.IsDirectory => LinuxErrno.IsDir,
        MountWriteError.DirectoryNotEmpty => LinuxErrno.NotEmpty,
        MountWriteError.AccessDenied => LinuxErrno.Access,
        MountWriteError.ReadOnly => LinuxErrno.ReadOnly,
        MountWriteError.Busy => LinuxErrno.Busy,
        MountWriteError.InvalidName => LinuxErrno.Invalid,
        MountWriteError.NotSupported => LinuxErrno.NotSupported,
        MountWriteError.Stale => LinuxErrno.Stale,
        _ => LinuxErrno.Io,
    };

    private const int FileInfoFhOffset = 16;

    private OpenFileHandle? GetHandle(IntPtr fileInfo) {
        if (fileInfo == IntPtr.Zero) {
            return null;
        }
        long raw = Marshal.ReadInt64(fileInfo, FileInfoFhOffset);
        if (raw == 0) {
            return null;
        }
        var handle = GCHandle.FromIntPtr(new IntPtr(raw));
        return handle.IsAllocated ? handle.Target as OpenFileHandle : null;
    }

    private OpenFileHandle? TakeHandle(IntPtr fileInfo) {
        if (fileInfo == IntPtr.Zero) {
            return null;
        }
        long raw = Marshal.ReadInt64(fileInfo, FileInfoFhOffset);
        if (raw == 0) {
            return null;
        }
        Marshal.WriteInt64(fileInfo, FileInfoFhOffset, 0);
        var handle = GCHandle.FromIntPtr(new IntPtr(raw));
        if (!handle.IsAllocated) {
            return null;
        }
        var target = handle.Target as OpenFileHandle;
        handle.Free();
        return target;
    }

    private void SetHandle(IntPtr fileInfo, OpenFileHandle openHandle) {
        if (fileInfo == IntPtr.Zero) {
            openHandle.Dispose();
            return;
        }
        IntPtr raw = GCHandle.ToIntPtr(GCHandle.Alloc(openHandle));
        Marshal.WriteInt64(fileInfo, FileInfoFhOffset, raw.ToInt64());
    }

    private static void EnableDirectIo(IntPtr fileInfo) {
        if (fileInfo == IntPtr.Zero) {
            return;
        }
        int bits = Marshal.ReadInt32(fileInfo, 4);
        Marshal.WriteInt32(fileInfo, 4, bits | 0x2);
    }

    private static int AddDirEntry(FuseNative.FillDirDelegate filler, IntPtr buffer, string name, IntPtr stat, long offset) {
        IntPtr namePtr = Marshal.StringToCoTaskMemUTF8(name);
        try {
            return filler(buffer, namePtr, stat, offset, 0);
        } finally {
            Marshal.FreeCoTaskMem(namePtr);
        }
    }
}

internal sealed class OpenFileHandle : IDisposable {

    private PageLease? lease;

    public OpenFileHandle(string path, PageLease? lease, bool writable) {
        this.Path = path;
        this.lease = lease;
        this.Writable = writable;
    }

    public string Path { get; }

    public bool Writable { get; }

    public PageLease? Lease => this.lease;

    public void Dispose() {
        PageLease? current = Interlocked.Exchange(ref this.lease, null);
        current?.Dispose();
    }
}

internal static class LinuxErrno {
    public const int NoEnt = 2;
    public const int Io = 5;
    public const int BadF = 9;
    public const int Access = 13;
    public const int Busy = 16;
    public const int Exist = 17;
    public const int NotDir = 20;
    public const int IsDir = 21;
    public const int Invalid = 22;
    public const int ReadOnly = 30;
    public const int NotSupported = 38;
    public const int NotEmpty = 39;
    public const int Stale = 116;
}

internal static class LinuxX64Stat {

    private const int StatSize = 144;
    private const int StatVfsSize = 112;
    private const uint ModeDirectoryReadOnly = 0x4000 | 0x1ED;
    private const uint ModeFileReadOnly = 0x8000 | 0x124;
    private const uint ModeDirectoryWritable = 0x4000 | 0x1ED;
    private const uint ModeFileWritable = 0x8000 | 0x1A4;

    public static void Fill(
        IntPtr buffer,
        MountEntry entry,
        int inode,
        bool isDirectory,
        DateTimeOffset modifiedUtc,
        long size,
        bool writable) {

        if (buffer == IntPtr.Zero) {
            return;
        }
        var zero = new byte[StatSize];
        Marshal.Copy(zero, 0, buffer, StatSize);
        uint uid = GetUid();
        uint gid = GetGid();
        long seconds = modifiedUtc.ToUnixTimeSeconds();
        uint mode = isDirectory
            ? (writable ? ModeDirectoryWritable : ModeDirectoryReadOnly)
            : (writable ? ModeFileWritable : ModeFileReadOnly);
        WriteInt64(buffer, 8, inode);
        WriteInt64(buffer, 16, isDirectory ? 2 : 1);
        WriteInt32(buffer, 24, (int)mode);
        WriteInt32(buffer, 28, (int)uid);
        WriteInt32(buffer, 32, (int)gid);
        WriteInt64(buffer, 40, 0);
        WriteInt64(buffer, 48, isDirectory ? 0 : size);
        WriteInt64(buffer, 56, 4096);
        WriteInt64(buffer, 64, isDirectory ? 0 : ((size + 511) / 512));
        WriteTimespec(buffer, 72, seconds);
        WriteTimespec(buffer, 88, seconds);
        WriteTimespec(buffer, 104, seconds);
    }

    public static void FillStatVfs(IntPtr buffer, MountSession session) {
        if (buffer == IntPtr.Zero) {
            return;
        }
        var zero = new byte[StatVfsSize];
        Marshal.Copy(zero, 0, buffer, StatVfsSize);
        long blockSize = 4096;
        long archiveBytes = Math.Max(session.ArchiveLength, blockSize);
        long freeBytes = 0;
        if (session.IsWritable) {
            try {
                string? root = Path.GetPathRoot(Path.GetFullPath(session.ArchivePath));
                if (!string.IsNullOrEmpty(root)) {
                    var drive = new DriveInfo(root);
                    if (drive.IsReady && drive.AvailableFreeSpace > 0) {
                        freeBytes = drive.AvailableFreeSpace;
                    }
                }
            } catch (Exception) {
            }
            if (freeBytes <= 0) {
                freeBytes = 16L * 1024L * 1024L * 1024L;
            }
        }
        long totalBlocks = (archiveBytes + freeBytes) / blockSize;
        WriteInt64(buffer, 0, blockSize);
        WriteInt64(buffer, 8, blockSize);
        WriteInt64(buffer, 16, totalBlocks);
        WriteInt64(buffer, 24, freeBytes / blockSize);
        WriteInt64(buffer, 32, freeBytes / blockSize);
        WriteInt64(buffer, 40, 1_000_000);
        WriteInt64(buffer, 48, session.IsWritable ? 1_000_000 : 0);
        WriteInt64(buffer, 56, session.IsWritable ? 1_000_000 : 0);
        WriteInt64(buffer, 64, 0);
        WriteInt64(buffer, 72, session.IsWritable ? 0 : 1);
        WriteInt64(buffer, 80, 255);
    }

    private static void WriteInt32(IntPtr buffer, int offset, int value) {
        Marshal.WriteInt32(buffer, offset, value);
    }

    private static void WriteInt64(IntPtr buffer, int offset, long value) {
        Marshal.WriteInt64(buffer, offset, value);
    }

    private static void WriteTimespec(IntPtr buffer, int offset, long seconds) {
        Marshal.WriteInt64(buffer, offset, seconds);
        Marshal.WriteInt64(buffer, offset + 8, 0);
    }

    [DllImport("libc", EntryPoint = "getuid")]
    private static extern uint GetUidNative();

    [DllImport("libc", EntryPoint = "getgid")]
    private static extern uint GetGidNative();

    private static uint GetUid() {
        try {
            return GetUidNative();
        } catch (Exception) {
            return 0;
        }
    }

    private static uint GetGid() {
        try {
            return GetGidNative();
        } catch (Exception) {
            return 0;
        }
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct FuseOperations {
    public IntPtr getattr;
    public IntPtr readlink;
    public IntPtr mknod;
    public IntPtr mkdir;
    public IntPtr unlink;
    public IntPtr rmdir;
    public IntPtr symlink;
    public IntPtr rename;
    public IntPtr link;
    public IntPtr chmod;
    public IntPtr chown;
    public IntPtr truncate;
    public IntPtr open;
    public IntPtr read;
    public IntPtr write;
    public IntPtr statfs;
    public IntPtr flush;
    public IntPtr release;
    public IntPtr fsync;
    public IntPtr setxattr;
    public IntPtr getxattr;
    public IntPtr listxattr;
    public IntPtr removexattr;
    public IntPtr opendir;
    public IntPtr readdir;
    public IntPtr releasedir;
    public IntPtr fsyncdir;
    public IntPtr init;
    public IntPtr destroy;
    public IntPtr access;
    public IntPtr create;
    public IntPtr lock_;
    public IntPtr utimens;
    public IntPtr bmap;
    public IntPtr ioctl;
    public IntPtr poll;
    public IntPtr write_buf;
    public IntPtr read_buf;
    public IntPtr flock;
    public IntPtr fallocate;
    public IntPtr copy_file_range;
    public IntPtr lseek;
}

internal static class FuseNative {

    private const string Library = "libfuse3.so.3";
    private static readonly string[] LibraryNames = ["libfuse3.so.3", "libfuse3.so.4"];

    static FuseNative() {
        NativeLibrary.SetDllImportResolver(typeof(FuseNative).Assembly, ResolveLibrary);
    }

    private static IntPtr ResolveLibrary(string libraryName, Assembly assembly, DllImportSearchPath? searchPath) {
        if (!string.Equals(libraryName, Library, StringComparison.Ordinal)) {
            return IntPtr.Zero;
        }
        foreach (string name in LibraryNames) {
            if (NativeLibrary.TryLoad(name, assembly, searchPath, out IntPtr handle)) {
                return handle;
            }
        }
        return IntPtr.Zero;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int GetAttrDelegate(IntPtr path, IntPtr statBuffer, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate IntPtr InitDelegate(IntPtr connection, IntPtr config);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long ReadDelegate(IntPtr path, IntPtr buffer, nuint size, long offset, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int ReaddirDelegate(
        IntPtr path,
        IntPtr buffer,
        IntPtr filler,
        long offset,
        IntPtr fileInfo,
        int flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int FillDirDelegate(IntPtr buffer, IntPtr name, IntPtr stat, long offset, int flags);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int StatfsDelegate(IntPtr path, IntPtr statVfs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int OpenDelegate(IntPtr path, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int CreateDelegate(IntPtr path, uint mode, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate long WriteDelegate(IntPtr path, IntPtr buffer, nuint size, long offset, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int TruncateDelegate(IntPtr path, long size, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int FlushDelegate(IntPtr path, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int FsyncDelegate(IntPtr path, int dataOnly, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int ReleaseDelegate(IntPtr path, IntPtr fileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int MkdirDelegate(IntPtr path, uint mode);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int UnlinkDelegate(IntPtr path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int RmdirDelegate(IntPtr path);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int RenameDelegate(IntPtr oldPath, IntPtr newPath, uint flags);

    [DllImport(Library, EntryPoint = "fuse_main_real", CallingConvention = CallingConvention.Cdecl)]
    public static extern int FuseMainReal(int argc, IntPtr argv, ref FuseOperations operations, nuint opSize, IntPtr privateData);

    [DllImport(Library, EntryPoint = "fuse_get_context", CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr FuseGetContext();

    [DllImport(Library, EntryPoint = "fuse_exit", CallingConvention = CallingConvention.Cdecl)]
    public static extern void FuseExit(IntPtr fuse);

    [DllImport(Library, EntryPoint = "fuse_invalidate_path", CallingConvention = CallingConvention.Cdecl)]
    public static extern int FuseInvalidatePath(IntPtr fuse, IntPtr path);

    public static bool IsLibraryAvailable() => FindAvailableLibrary() != null;

    public static string? FindAvailableLibrary() {
        if (!OperatingSystem.IsLinux()) {
            return null;
        }
        foreach (string name in LibraryNames) {
            try {
                if (NativeLibrary.TryLoad(name, typeof(FuseNative).Assembly, searchPath: null, out IntPtr handle)) {
                    Free(handle);
                    return name;
                }
            } catch (Exception) {
            }
        }
        return null;
    }

    private static bool Free(IntPtr handle) {
        if (handle != IntPtr.Zero) {
            NativeLibrary.Free(handle);
        }
        return true;
    }
}
