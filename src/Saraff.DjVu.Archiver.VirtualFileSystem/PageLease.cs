using System;
using System.IO;
using System.Threading;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// An open read-only handle to materialized page content.
/// </summary>
public sealed class PageLease : IDisposable {

    private readonly MountSession session;
    private readonly FileStream stream;
    private readonly IDisposable cachePin;
    private readonly long length;
    private bool disposed;

    internal PageLease(
        MountSession session,
        MountNode node,
        FileStream stream,
        long length,
        IDisposable cachePin) {

        this.session = session;
        this.Node = node;
        this.stream = stream;
        this.length = length;
        this.cachePin = cachePin;
    }

    public MountNode Node { get; }

    public long Length => this.length;

    /// <summary>
    /// Reads a range at the specified offset without changing the stream position.
    /// </summary>
    public int Read(long offset, Span<byte> buffer) {
        this.ThrowIfDisposed();
        this.session.ThrowIfStale();
        if (offset < 0) {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }
        if (offset >= this.length || buffer.Length == 0) {
            return 0;
        }
        int toRead = (int)Math.Min(buffer.Length, this.length - offset);
        return RandomAccess.Read(this.stream.SafeFileHandle, buffer.Slice(0, toRead), offset);
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (this.disposed) {
            return;
        }
        this.disposed = true;
        this.stream.Dispose();
        this.cachePin.Dispose();
    }

    private void ThrowIfDisposed() {
        if (this.disposed) {
            throw new ObjectDisposedException(nameof(PageLease));
        }
    }
}
