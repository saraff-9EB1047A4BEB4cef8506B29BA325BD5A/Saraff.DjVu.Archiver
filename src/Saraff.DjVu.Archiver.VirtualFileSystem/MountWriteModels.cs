using System;
using System.IO;
using System.Text.Json.Serialization;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

public enum MountWriteError {
    Io,
    Stale,
    ReadOnly,
    AccessDenied,
    NotFound,
    AlreadyExists,
    Conflict,
    NotDirectory,
    IsDirectory,
    DirectoryNotEmpty,
    InvalidName,
    Busy,
    NotSupported,
}

public sealed class MountWriteException : MountException {

    public MountWriteException(MountWriteError code, string message) : base(message) {
        this.Code = code;
    }

    public MountWriteException(MountWriteError code, string message, Exception innerException)
        : base(message, innerException) {
        this.Code = code;
    }

    public MountWriteError Code { get; }
}

internal sealed class PendingFile {

    public string Id { get; } = Guid.NewGuid().ToString("N");
    public string VirtualPath { get; set; } = "";
    public string TargetFolderArchivePath { get; set; } = "";
    public string TargetArchiveName { get; set; } = "";
    public string SpoolDirectory { get; set; } = "";
    public string SpoolPath { get; set; } = "";
    public bool IsReplacement { get; set; }
    public bool Dirty { get; set; }
    public bool Journaled { get; set; }
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public MountWriteLease? ActiveLease { get; set; }
}

/// <summary>
/// An open read/write handle to a pending file in the mount spool.
/// </summary>
public sealed class MountWriteLease : IDisposable {

    private readonly MountSession session;
    private readonly PendingFile pending;
    private readonly FileStream stream;
    private readonly object syncRoot = new();
    private bool disposed;

    internal MountWriteLease(MountSession session, PendingFile pending, FileStream stream) {
        this.session = session;
        this.pending = pending;
        this.stream = stream;
    }

    public string VirtualPath => this.pending.VirtualPath;

    public long Length {
        get {
            lock (this.syncRoot) {
                this.ThrowIfDisposed();
                return this.stream.Length;
            }
        }
    }

    public int Read(long offset, Span<byte> buffer) {
        if (offset < 0) {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            this.session.ThrowIfStale();
            long length = this.stream.Length;
            if (offset >= length || buffer.Length == 0) {
                return 0;
            }
            int toRead = (int)Math.Min(buffer.Length, length - offset);
            this.stream.Position = offset;
            int total = 0;
            while (total < toRead) {
                int read = this.stream.Read(buffer.Slice(total, toRead - total));
                if (read <= 0) {
                    break;
                }
                total += read;
            }
            return total;
        }
    }

    public void Write(long offset, ReadOnlySpan<byte> buffer) {
        if (offset < 0) {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            this.session.ThrowIfStale();
            if (this.stream.Length < offset) {
                this.stream.SetLength(offset);
            }
            this.stream.Position = offset;
            this.stream.Write(buffer);
            this.stream.Flush();
            this.pending.Dirty = true;
            this.pending.ModifiedUtc = DateTimeOffset.UtcNow;
        }
    }

    public void SetLength(long length) {
        if (length < 0) {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            this.session.ThrowIfStale();
            this.stream.SetLength(length);
            this.stream.Flush();
            this.pending.Dirty = true;
            this.pending.ModifiedUtc = DateTimeOffset.UtcNow;
        }
    }

    public void Flush() {
        lock (this.syncRoot) {
            this.ThrowIfDisposed();
            this.stream.Flush(flushToDisk: true);
        }
        this.session.MarkPendingFlushed(this.pending);
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (this.disposed) {
            return;
        }
        this.disposed = true;
        lock (this.syncRoot) {
            try {
                this.stream.Flush(flushToDisk: true);
            } catch (Exception) {
            }
            this.stream.Dispose();
        }
        this.session.CloseWriteLease(this.pending, this);
    }

    private void ThrowIfDisposed() {
        if (this.disposed) {
            throw new ObjectDisposedException(nameof(MountWriteLease));
        }
    }
}

internal sealed class MountJournal {

    public string ArchivePath { get; set; } = "";
    public long BaseLength { get; set; }
    public long BaseLastWriteUtcTicks { get; set; }
    public System.Collections.Generic.List<MountJournalCommand> Commands { get; set; } = new();
    public System.Collections.Generic.List<MountPendingJournalEntry> PendingFiles { get; set; } = new();
}

internal sealed class MountPendingJournalEntry {

    public string VirtualPath { get; set; } = "";
    public string Folder { get; set; } = "";
    public string Name { get; set; } = "";
    public string Source { get; set; } = "";
    public bool Replace { get; set; }
}

internal sealed class MountJournalCommand {

    public string Kind { get; set; } = "";
    public string Path { get; set; } = "";
    public string? NewName { get; set; }
    public string? Destination { get; set; }
    public string? ReplacePath { get; set; }
    public string? Folder { get; set; }
    public string? Source { get; set; }
    public bool Replace { get; set; }
}
