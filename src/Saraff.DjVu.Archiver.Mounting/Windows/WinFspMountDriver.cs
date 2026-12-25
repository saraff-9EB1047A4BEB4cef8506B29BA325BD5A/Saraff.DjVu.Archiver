using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Fsp;
using Microsoft.Win32;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using FileInfo = Fsp.Interop.FileInfo;
using VolumeInfo = Fsp.Interop.VolumeInfo;

namespace Saraff.DjVu.Archiver.Mounting.Windows;

/// <summary>
/// WinFsp-based read-only mount driver for Windows.
/// </summary>
public sealed class WinFspMountDriver : IMountDriver {

    public string Name => "winfsp";

    public MountAvailability GetAvailability() {
        if (!OperatingSystem.IsWindows()) {
            return new MountAvailability(false, this.Name, "WinFsp is only available on Windows.");
        }
        string? dllPath = FindWinFspDll();
        if (dllPath == null) {
            return new MountAvailability(
                false,
                this.Name,
                "WinFsp is not installed.",
                "Install WinFsp from https://winfsp.dev/ and run 'dvfolio doctor' again.");
        }
        return new MountAvailability(true, this.Name, dllPath);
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
        string? dllDirectory = Path.GetDirectoryName(availability.Detail);
        if (!string.IsNullOrWhiteSpace(dllDirectory)) {
            try {
                SetDllDirectory(dllDirectory!);
            } catch (Exception) {
            }
        }
        string target = ResolveMountPoint(mountPoint);
        var fileSystem = new ReadOnlyArchiveFileSystem(session);
        var host = new FileSystemHost(fileSystem);
        try {
            host.SectorSize = 512;
            host.SectorsPerAllocationUnit = 1;
            host.VolumeCreationTime = (ulong)session.ArchiveModifiedUtc.UtcDateTime.ToFileTimeUtc();
            host.VolumeSerialNumber = 0x44564A55;
            host.FileSystemName = "-DjVuFolio";
            host.CaseSensitiveSearch = false;
            host.CasePreservedNames = true;
            host.UnicodeOnDisk = true;
            host.PersistentAcls = false;
            host.ReparsePoints = false;
            host.NamedStreams = false;
            host.ExtendedAttributes = false;
            host.PostCleanupWhenModifiedOnly = true;
            host.FlushAndPurgeOnCleanup = true;
            host.FileInfoTimeout = 1000;
            int result = host.Mount(target, null, false, 0);
            if (result < 0) {
                throw new MountException(
                    "WinFsp failed to mount the volume (status 0x"
                    + unchecked((uint)result).ToString("X8")
                    + ").");
            }
            string actualMountPoint = host.MountPoint();
            if (string.IsNullOrWhiteSpace(actualMountPoint)) {
                actualMountPoint = target;
            }
            var volume = new WinFspVolume(host, actualMountPoint, fileSystem, session.IsReadOnly);
            return volume;
        } catch {
            try {
                host.Unmount();
            } catch (Exception) {
            }
            host.Dispose();
            throw;
        }
    }

    internal static string? FindWinFspDll() {
        if (!OperatingSystem.IsWindows()) {
            return null;
        }
        var candidates = new List<string>();
        string? installDirectory = FindWinFspInstallDirectory();
        if (!string.IsNullOrWhiteSpace(installDirectory)) {
            candidates.Add(Path.Combine(installDirectory!, "bin", "winfsp-x64.dll"));
        }
        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            "WinFsp",
            "bin",
            "winfsp-x64.dll"));
        candidates.Add(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "WinFsp",
            "bin",
            "winfsp-x64.dll"));
        foreach (string candidate in candidates) {
            if (!string.IsNullOrWhiteSpace(candidate) && File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }

    private static string? FindWinFspInstallDirectory() {
        if (!OperatingSystem.IsWindows()) {
            return null;
        }
        string? environmentDirectory = Environment.GetEnvironmentVariable("WINFSP_HOME");
        if (!string.IsNullOrWhiteSpace(environmentDirectory)
            && File.Exists(Path.Combine(environmentDirectory!, "bin", "winfsp-x64.dll"))) {
            return environmentDirectory;
        }
        foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 }) {
            try {
                using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using RegistryKey? key = baseKey.OpenSubKey(@"SOFTWARE\WinFsp");
                if (key?.GetValue("InstallDir") is string directory
                    && !string.IsNullOrWhiteSpace(directory)) {
                    return directory;
                }
            } catch (Exception exception) when (
                exception is UnauthorizedAccessException
                || exception is System.Security.SecurityException
                || exception is IOException) {
            }
        }
        return null;
    }

    internal static string ResolveMountPoint(string? mountPoint) {
        if (string.IsNullOrWhiteSpace(mountPoint)) {
            return FindFreeDriveLetter();
        }
        string trimmed = mountPoint!.Trim();
        if (trimmed.Length == 1 && char.IsLetter(trimmed[0])) {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }
        if (trimmed.Length == 2 && trimmed[1] == ':' && char.IsLetter(trimmed[0])) {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }
        string fullPath = Path.GetFullPath(trimmed);
        if (Directory.Exists(fullPath) || File.Exists(fullPath)) {
            throw new MountException(
                "The WinFsp mount point must not exist; WinFsp creates the directory itself: " + fullPath);
        }
        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) {
            throw new MountException("The parent directory of the mount point does not exist: " + fullPath);
        }
        return fullPath;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string lpPathName);

    private static string FindFreeDriveLetter() {
        var used = new HashSet<char>(
            DriveInfo.GetDrives().Select(drive => char.ToUpperInvariant(drive.Name[0])));
        for (char letter = 'Z'; letter >= 'D'; letter--) {
            if (!used.Contains(letter)) {
                return letter + ":";
            }
        }
        throw new MountException("No free drive letter is available.");
    }
}

internal sealed class WinFspVolume : IMountedVolume {

    private readonly FileSystemHost host;
    private readonly TaskCompletionSource<bool> terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly bool isReadOnly;
    private int disposed;
    private int unmounted;

    public WinFspVolume(FileSystemHost host, string mountPoint, ReadOnlyArchiveFileSystem fileSystem, bool isReadOnly) {
        this.host = host;
        this.MountPoint = mountPoint;
        this.isReadOnly = isReadOnly;
        fileSystem.UnmountedTask.ContinueWith(
            _ => this.terminated.TrySetResult(true),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    public string MountPoint { get; }

    public bool IsReadOnly => this.isReadOnly;

    public Task WaitForTerminationAsync(CancellationToken cancellationToken = default) {
        return this.terminated.Task.WaitAsync(cancellationToken);
    }

    public Task UnmountAsync(CancellationToken cancellationToken = default) {
        if (Interlocked.Exchange(ref this.unmounted, 1) == 0) {
            try {
                this.host.Unmount();
            } catch (Exception exception) when (
                exception is IOException
                || exception is InvalidOperationException
                || exception is ObjectDisposedException) {
            }
            this.terminated.TrySetResult(true);
        }
        return Task.CompletedTask;
    }

    internal void NotifyUnmounted() {
        this.terminated.TrySetResult(true);
    }

    public void Dispose() {
        if (Interlocked.Exchange(ref this.disposed, 1) != 0) {
            return;
        }
        try {
            if (Interlocked.Exchange(ref this.unmounted, 1) == 0) {
                this.host.Unmount();
            }
        } catch (Exception) {
        }
        this.terminated.TrySetResult(true);
        try {
            this.host.Dispose();
        } catch (Exception) {
        }
    }
}

internal sealed class ReadOnlyArchiveFileSystem : FileSystemBase {

    private const uint FILE_READ_DATA = 0x00000001;
    private const uint FILE_WRITE_DATA = 0x00000002;
    private const uint FILE_APPEND_DATA = 0x00000004;
    private const uint FILE_WRITE_EA = 0x00000010;
    private const uint FILE_WRITE_ATTRIBUTES = 0x00000100;
    private const uint DELETE = 0x00010000;
    private const uint WRITE_DAC = 0x00040000;
    private const uint WRITE_OWNER = 0x00080000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint GENERIC_ALL = 0x10000000;

    private const uint WriteAccessMask =
        FILE_WRITE_DATA | FILE_APPEND_DATA | FILE_WRITE_EA | FILE_WRITE_ATTRIBUTES
        | WRITE_DAC | WRITE_OWNER | GENERIC_WRITE | GENERIC_ALL;

    private const uint ReadDataMask =
        FILE_READ_DATA | 0x00000008 | 0x00000080 | 0x80000000 | GENERIC_ALL;

    private readonly MountSession session;
    private readonly TaskCompletionSource<bool> unmountedSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ReadOnlyArchiveFileSystem(MountSession session) {
        this.session = session;
    }

    internal Task UnmountedTask => this.unmountedSignal.Task;

    public override int Init(object Host0) {
        return STATUS_SUCCESS;
    }

    public override void Unmounted(object Host) {
        this.unmountedSignal.TrySetResult(true);
    }

    public override int GetVolumeInfo(out VolumeInfo VolumeInfo) {
        VolumeInfo = default;
        long archiveSize = Math.Max(this.session.ArchiveLength, 1024L * 1024L);
        long freeSize = this.session.IsWritable ? GetAvailableFreeBytes(this.session.ArchivePath) : 0;
        VolumeInfo.TotalSize = (ulong)(archiveSize + freeSize);
        VolumeInfo.FreeSize = (ulong)freeSize;
        VolumeInfo.SetVolumeLabel(this.session.Label);
        return STATUS_SUCCESS;
    }

    public override int GetSecurityByName(
        string FileName,
        out uint FileAttributes,
        ref byte[] SecurityDescriptor) {

        MountNode? node = this.FindNode(FileName);
        if (node == null) {
            FileAttributes = 0;
            return STATUS_OBJECT_NAME_NOT_FOUND;
        }
        FileAttributes = this.GetAttributes(node);
        return STATUS_SUCCESS;
    }

    public override int GetSecurity(
        object FileNode,
        object FileDesc,
        ref byte[] SecurityDescriptor) {

        SecurityDescriptor = null!;
        return STATUS_SUCCESS;
    }

    public override int Open(
        string FileName,
        uint CreateOptions,
        uint GrantedAccess,
        out object FileNode,
        out object FileDesc,
        out FileInfo FileInfo,
        out string NormalizedName) {

        FileNode = default!;
        FileDesc = default!;
        FileInfo = default;
        NormalizedName = default!;
        bool wantsWrite = (GrantedAccess & WriteAccessMask) != 0;
        if (wantsWrite && !this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        MountNode? node = this.FindNode(FileName);
        if (node == null) {
            return STATUS_OBJECT_NAME_NOT_FOUND;
        }
        bool wantsData = (GrantedAccess & ReadDataMask) != 0;
        var handle = new OpenHandle(node);
        try {
            if (!node.IsDirectory && wantsWrite) {
                handle.WriteLease = this.session.OpenWriteFile(node.Path, overwrite: false, truncate: false);
                handle.Size = handle.WriteLease.Length;
            } else if (!node.IsDirectory && wantsData) {
                handle.Lease = this.session.OpenPage(node);
                handle.Size = handle.Lease.Length;
            }
            FileNode = handle;
            NormalizedName = ToWinPath(node.Path);
            FileInfo = this.BuildFileInfo(node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            handle.Dispose();
            return MapWriteError(exception);
        } catch (MountStaleException) {
            handle.Dispose();
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            handle.Dispose();
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            handle.Dispose();
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int Read(
        object FileNode,
        object FileDesc,
        IntPtr Buffer,
        ulong Offset,
        uint Length,
        out uint BytesTransferred) {

        BytesTransferred = 0;
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        if (handle.Node.IsDirectory) {
            return STATUS_FILE_IS_A_DIRECTORY;
        }
        try {
            if (Length == 0) {
                return STATUS_SUCCESS;
            }
            if (Offset > (ulong)long.MaxValue) {
                return STATUS_INVALID_PARAMETER;
            }
            long baseOffset = (long)Offset;
            if (handle.WriteLease == null) {
                handle.Lease ??= this.session.OpenPage(handle.Node);
            }
            uint total = 0;
            while (total < Length) {
                int chunkSize = (int)Math.Min(Length - total, 1024u * 1024u);
                var buffer = new byte[chunkSize];
                long offset = baseOffset + total;
                int read;
                if (handle.WriteLease != null) {
                    long length = handle.WriteLease.Length;
                    if (offset >= length) {
                        break;
                    }
                    read = handle.WriteLease.Read(offset, buffer);
                } else {
                    long length = handle.Lease!.Length;
                    if (offset >= length) {
                        break;
                    }
                    read = handle.Lease.Read(offset, buffer);
                }
                if (read <= 0) {
                    break;
                }
                Marshal.Copy(buffer, 0, IntPtr.Add(Buffer, (int)total), read);
                total += (uint)read;
            }
            BytesTransferred = total;
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (MountStaleException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int CreateEx(
        string FileName,
        uint CreateOptions,
        uint GrantedAccess,
        uint FileAttributes,
        byte[] SecurityDescriptor,
        ulong AllocationSize,
        IntPtr ExtraBuffer,
        uint ExtraLength,
        bool ExtraBufferIsReparsePoint,
        out object FileNode,
        out object FileDesc,
        out FileInfo FileInfo,
        out string NormalizedName) {

        FileNode = default!;
        FileDesc = default!;
        FileInfo = default;
        NormalizedName = default!;
        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        string path = NormalizePath(FileName);
        try {
            if ((CreateOptions & FILE_DIRECTORY_FILE) != 0
                || (FileAttributes & (uint)global::System.IO.FileAttributes.Directory) != 0) {
                this.session.CreateDirectory(path);
                MountNode node = this.session.FindNode(path)
                    ?? throw new MountWriteException(MountWriteError.Io, "The created folder was not found.");
                var directoryHandle = new OpenHandle(node);
                FileNode = directoryHandle;
                NormalizedName = ToWinPath(node.Path);
                FileInfo = this.BuildFileInfo(node, directoryHandle, ensureSize: false);
                return STATUS_SUCCESS;
            }
            MountWriteLease lease = this.session.CreateFile(path);
            MountNode? created = this.session.FindNode(path);
            if (created == null) {
                lease.Dispose();
                return STATUS_OBJECT_NAME_NOT_FOUND;
            }
            var handle = new OpenHandle(created) {
                WriteLease = lease,
                Size = lease.Length,
            };
            FileNode = handle;
            NormalizedName = ToWinPath(created.Path);
            FileInfo = this.BuildFileInfo(created, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int OverwriteEx(
        object FileNode,
        object FileDesc,
        uint FileAttributes,
        bool ReplaceFileAttributes,
        ulong AllocationSize,
        IntPtr Ea,
        uint EaLength,
        out FileInfo FileInfo) {

        FileInfo = default;
        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        if (handle.Node.IsDirectory) {
            return STATUS_FILE_IS_A_DIRECTORY;
        }
        if (!this.session.CanReplaceExisting) {
            return STATUS_ACCESS_DENIED;
        }
        try {
            handle.WriteLease ??= this.session.OpenWriteFile(handle.Node.Path, overwrite: true, truncate: true);
            handle.WriteLease.SetLength(0);
            handle.Size = 0;
            FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int Write(
        object FileNode,
        object FileDesc,
        IntPtr Buffer,
        ulong Offset,
        uint Length,
        bool WriteToEndOfFile,
        bool ConstrainedIo,
        out uint BytesTransferred,
        out FileInfo FileInfo) {

        BytesTransferred = 0;
        FileInfo = default;
        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        if (handle.Node.IsDirectory) {
            return STATUS_FILE_IS_A_DIRECTORY;
        }
        try {
            handle.WriteLease ??= this.session.OpenWriteFile(handle.Node.Path, overwrite: false, truncate: false);
            if (!WriteToEndOfFile && Offset > (ulong)long.MaxValue) {
                return STATUS_INVALID_PARAMETER;
            }
            long effectiveOffset = WriteToEndOfFile ? handle.WriteLease.Length : (long)Offset;
            uint total = 0;
            while (total < Length) {
                int chunkSize = (int)Math.Min(Length - total, 1024u * 1024u);
                var bytes = new byte[chunkSize];
                Marshal.Copy(IntPtr.Add(Buffer, (int)total), bytes, 0, chunkSize);
                handle.WriteLease.Write(effectiveOffset + total, bytes);
                total += (uint)chunkSize;
            }
            handle.Size = handle.WriteLease.Length;
            BytesTransferred = total;
            FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (MountStaleException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidOperationException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int SetFileSize(
        object FileNode,
        object FileDesc,
        ulong NewSize,
        bool SetAllocationSize,
        out FileInfo FileInfo) {

        FileInfo = default;
        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        if (handle.Node.IsDirectory) {
            return STATUS_FILE_IS_A_DIRECTORY;
        }
        try {
            handle.WriteLease ??= this.session.OpenWriteFile(handle.Node.Path, overwrite: false, truncate: false);
            if (!SetAllocationSize) {
                handle.WriteLease.SetLength(checked((long)NewSize));
                handle.Size = handle.WriteLease.Length;
            }
            FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int Flush(
        object FileNode,
        object FileDesc,
        out FileInfo FileInfo) {

        FileInfo = default;
        if (FileNode is OpenHandle handle) {
            try {
                handle.WriteLease?.Flush();
                if (this.session.IsWritable) {
                    this.session.Flush();
                }
                FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
                return STATUS_SUCCESS;
            } catch (MountWriteException exception) {
                return MapWriteError(exception);
            } catch (Exception) {
                return STATUS_UNEXPECTED_IO_ERROR;
            }
        }
        return STATUS_ACCESS_DENIED;
    }

    public override int SetBasicInfo(
        object FileNode,
        object FileDesc,
        uint FileAttributes,
        ulong CreationTime,
        ulong LastAccessTime,
        ulong LastWriteTime,
        ulong ChangeTime,
        out FileInfo FileInfo) {

        FileInfo = default;
        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        try {
            FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int Rename(
        object FileNode,
        object FileDesc,
        string FileName,
        string NewFileName,
        bool ReplaceIfExists) {

        if (!this.session.IsWritable) {
            return STATUS_MEDIA_WRITE_PROTECTED;
        }
        try {
            this.session.Rename(
                NormalizePath(FileName),
                NormalizePath(NewFileName),
                ReplaceIfExists);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidOperationException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override int CanDelete(object FileNode, object FileDesc, string FileName) {
        if (!this.session.IsWritable || !this.session.Options.AllowDelete) {
            return STATUS_ACCESS_DENIED;
        }
        MountWriteLease? ownLease = (FileNode as OpenHandle)?.WriteLease;
        try {
            this.session.ValidateDelete(NormalizePath(FileName), ownLease);
            return STATUS_SUCCESS;
        } catch (MountWriteException exception) {
            return MapWriteError(exception);
        } catch (Exception) {
            return STATUS_ACCESS_DENIED;
        }
    }

    public override void Cleanup(object FileNode, object FileDesc, string FileName, uint Flags) {
        if (this.session.IsWritable && (Flags & CleanupDelete) != 0) {
            if (FileNode is OpenHandle handle) {
                handle.DisposeWriteLease();
            }
            try {
                this.session.Delete(NormalizePath(FileName));
            } catch (Exception) {
            }
        }
    }

    public override int GetFileInfo(
        object FileNode,
        object FileDesc,
        out FileInfo FileInfo) {

        FileInfo = default;
        if (FileNode is not OpenHandle handle) {
            return STATUS_ACCESS_DENIED;
        }
        try {
            FileInfo = this.BuildFileInfo(handle.Node, handle, ensureSize: false);
            return STATUS_SUCCESS;
        } catch (MountStaleException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is InvalidDataException
            || exception is MountException) {
            return STATUS_UNEXPECTED_IO_ERROR;
        } catch (Exception) {
            return STATUS_UNEXPECTED_IO_ERROR;
        }
    }

    public override bool ReadDirectoryEntry(
        object FileNode,
        object FileDesc,
        string Pattern,
        string Marker,
        ref object Context,
        out string FileName,
        out FileInfo FileInfo) {

        FileName = default!;
        FileInfo = default;
        if (FileNode is not OpenHandle handle || !handle.Node.IsDirectory) {
            return false;
        }
        MountNode node = handle.Node;
        try {
            if (Context is not DirectoryEnumerator enumerator) {
                var items = new List<DirectoryItem>();
                if (node.Parent != null && string.IsNullOrEmpty(Marker)) {
                    items.Add(new DirectoryItem(".", node, null));
                    items.Add(new DirectoryItem("..", node.Parent, null));
                }
                IReadOnlyList<MountEntry> entries = this.session.ReadDirectory(node, ensureSizes: false);
                DirectoryItem[] children = entries
                    .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(entry => new DirectoryItem(
                        entry.Name,
                        this.session.FindNode(entry.Path),
                        entry))
                    .Where(item => item.Node != null)
                    .ToArray();
                if (!string.IsNullOrEmpty(Marker) && Marker != "." && Marker != "..") {
                    children = children
                        .Where(item => string.Compare(item.Name, Marker, StringComparison.OrdinalIgnoreCase) > 0)
                        .ToArray();
                }
                items.AddRange(children);
                enumerator = new DirectoryEnumerator(items);
                Context = enumerator;
            }
            if (enumerator.MoveNext()) {
                DirectoryItem item = enumerator.Current;
                FileName = item.Name;
                FileInfo = this.BuildFileInfo(item.Node!, null, ensureSize: false, item.Entry);
                return true;
            }
        } catch (Exception) {
        }
        return false;
    }

    public override void Close(object FileNode, object FileDesc) {
        if (FileNode is OpenHandle handle) {
            handle.Dispose();
        }
    }

    private MountNode? FindNode(string fileName) {
        try {
            return this.session.FindNode(NormalizePath(fileName));
        } catch (MountStaleException) {
            return null;
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            return null;
        }
    }

    private FileInfo BuildFileInfo(
        MountNode node,
        OpenHandle? handle,
        bool ensureSize,
        MountEntry? entry = null) {

        long size = 0;
        if (!node.IsDirectory) {
            if (handle?.WriteLease != null) {
                size = handle.WriteLease.Length;
            } else if (handle?.Lease != null) {
                size = handle.Lease.Length;
            } else if (entry != null) {
                size = entry.Size;
            } else if (ensureSize) {
                size = this.session.GetEntry(node, ensureSize: true).Size;
            } else {
                size = this.session.GetEntry(node, ensureSize: false).Size;
            }
        }
        ulong fileTime = (ulong)node.ModifiedUtc.UtcDateTime.ToFileTimeUtc();
        var info = new FileInfo {
            FileAttributes = this.GetAttributes(node),
            FileSize = (ulong)size,
            AllocationSize = (ulong)((size + 4095L) & ~4095L),
            CreationTime = fileTime,
            LastAccessTime = fileTime,
            LastWriteTime = fileTime,
            ChangeTime = fileTime,
            IndexNumber = (ulong)node.IndexNumber,
            HardLinks = node.IsDirectory ? 0u : 1u,
        };
        return info;
    }

    private uint GetAttributes(MountNode node) {
        uint attributes = 0;
        if (node.IsDirectory) {
            attributes |= (uint)FileAttributes.Directory;
        }
        if (!this.session.IsWritable) {
            attributes |= (uint)FileAttributes.ReadOnly;
        } else if (!node.IsDirectory) {
            attributes |= (uint)FileAttributes.Normal;
        }
        return attributes;
    }

    private static int MapWriteError(MountWriteException exception) => exception.Code switch {
        MountWriteError.NotFound => STATUS_OBJECT_NAME_NOT_FOUND,
        MountWriteError.AlreadyExists => STATUS_OBJECT_NAME_COLLISION,
        MountWriteError.Conflict => STATUS_OBJECT_NAME_COLLISION,
        MountWriteError.NotDirectory => STATUS_NOT_A_DIRECTORY,
        MountWriteError.IsDirectory => STATUS_FILE_IS_A_DIRECTORY,
        MountWriteError.DirectoryNotEmpty => STATUS_DIRECTORY_NOT_EMPTY,
        MountWriteError.AccessDenied => STATUS_ACCESS_DENIED,
        MountWriteError.ReadOnly => STATUS_MEDIA_WRITE_PROTECTED,
        MountWriteError.Busy => STATUS_SHARING_VIOLATION,
        MountWriteError.InvalidName => STATUS_OBJECT_NAME_INVALID,
        MountWriteError.NotSupported => STATUS_NOT_SUPPORTED,
        MountWriteError.Stale => STATUS_UNEXPECTED_IO_ERROR,
        _ => STATUS_UNEXPECTED_IO_ERROR,
    };

    private static long GetAvailableFreeBytes(string archivePath) {
        try {
            string? root = Path.GetPathRoot(Path.GetFullPath(archivePath));
            if (!string.IsNullOrEmpty(root)) {
                var drive = new DriveInfo(root);
                if (drive.IsReady && drive.AvailableFreeSpace > 0) {
                    return drive.AvailableFreeSpace;
                }
            }
        } catch (Exception) {
        }
        return 16L * 1024L * 1024L * 1024L;
    }

    private static string NormalizePath(string fileName) {
        if (string.IsNullOrEmpty(fileName)) {
            return "";
        }
        return fileName.Replace('\\', '/').Trim('/');
    }

    private static string ToWinPath(string path) {
        return string.IsNullOrEmpty(path) ? "\\" : "\\" + path.Replace('/', '\\');
    }

    private sealed class OpenHandle : IDisposable {

        private bool disposed;

        public OpenHandle(MountNode node) {
            this.Node = node;
        }

        public MountNode Node { get; }

        public PageLease? Lease { get; set; }

        public MountWriteLease? WriteLease { get; set; }

        public long Size { get; set; }

        public void DisposeWriteLease() {
            try {
                this.WriteLease?.Dispose();
            } catch (Exception) {
            }
            this.WriteLease = null;
        }

        public void Dispose() {
            if (this.disposed) {
                return;
            }
            this.disposed = true;
            this.DisposeWriteLease();
            try {
                this.Lease?.Dispose();
            } catch (Exception) {
            }
            this.Lease = null;
        }
    }

    private sealed record DirectoryItem(string Name, MountNode? Node, MountEntry? Entry);

    private sealed class DirectoryEnumerator : IEnumerator<DirectoryItem> {

        private readonly List<DirectoryItem> items;
        private int index = -1;

        public DirectoryEnumerator(List<DirectoryItem> items) {
            this.items = items;
        }

        public DirectoryItem Current => this.items[this.index];

        object System.Collections.IEnumerator.Current => this.Current;

        public bool MoveNext() {
            this.index++;
            while (this.index < this.items.Count && this.items[this.index].Node == null) {
                this.index++;
            }
            return this.index < this.items.Count;
        }

        public void Reset() => this.index = -1;

        public void Dispose() {
        }
    }
}
