using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

internal sealed class PageContentCache {

    private readonly string root;
    private readonly long limitBytes;
    private readonly object syncRoot = new();
    private readonly Dictionary<string, SemaphoreSlim> gates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> pins = new(StringComparer.Ordinal);

    public PageContentCache(string root, long limitBytes) {
        this.root = Path.GetFullPath(root ?? throw new ArgumentNullException(nameof(root)));
        this.limitBytes = limitBytes;
        Directory.CreateDirectory(this.root);
        this.EnforceLimit(null);
    }

    public bool TryGetExisting(string key, out string path) {
        path = this.GetPath(key);
        try {
            if (File.Exists(path)) {
                return true;
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
        }
        return false;
    }

    public bool TryPinExisting(string key, out string path, out IDisposable pin) {
        lock (this.syncRoot) {
            path = this.GetPath(key);
            if (File.Exists(path)) {
                this.PinCore(path);
                pin = new PinLease(this, path);
                return true;
            }
        }
        path = "";
        pin = NoopPin.Instance;
        return false;
    }

    public (string Path, IDisposable Pin) GetOrCreatePinned(
        string key,
        Action<Stream> writer,
        CancellationToken cancellationToken) {

        if (writer == null) {
            throw new ArgumentNullException(nameof(writer));
        }
        string path = this.GetPath(key);
        SemaphoreSlim gate;
        lock (this.syncRoot) {
            if (!this.gates.TryGetValue(key, out gate!)) {
                gate = new SemaphoreSlim(1, 1);
                this.gates[key] = gate;
            }
        }
        gate.Wait(cancellationToken);
        try {
            cancellationToken.ThrowIfCancellationRequested();
            lock (this.syncRoot) {
                if (File.Exists(path)) {
                    this.PinCore(path);
                    return (path, new PinLease(this, path));
                }
            }
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try {
                using (var stream = new FileStream(
                    temporary,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 64 * 1024,
                    FileOptions.SequentialScan)) {
                    writer(stream);
                    stream.Flush(flushToDisk: true);
                }
                lock (this.syncRoot) {
                    if (File.Exists(path)) {
                        try {
                            File.Delete(temporary);
                        } catch (Exception exception) when (
                            exception is IOException
                            || exception is UnauthorizedAccessException) {
                        }
                        this.PinCore(path);
                        return (path, new PinLease(this, path));
                    }
                    File.Move(temporary, path, overwrite: true);
                    this.PinCore(path);
                    this.EnforceLimit(path);
                    return (path, new PinLease(this, path));
                }
            } finally {
                try {
                    if (File.Exists(temporary)) {
                        File.Delete(temporary);
                    }
                } catch (Exception exception) when (
                    exception is IOException
                    || exception is UnauthorizedAccessException) {
                }
            }
        } finally {
            gate.Release();
        }
    }

    private void PinCore(string path) {
        string fullPath = Path.GetFullPath(path);
        this.pins.TryGetValue(fullPath, out int count);
        this.pins[fullPath] = count + 1;
    }

    private void Unpin(string path) {
        lock (this.syncRoot) {
            if (this.pins.TryGetValue(path, out int count)) {
                if (count <= 1) {
                    this.pins.Remove(path);
                } else {
                    this.pins[path] = count - 1;
                }
            }
        }
    }

    private string GetPath(string key) {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return Path.Combine(this.root, Convert.ToHexString(hash).ToLowerInvariant() + ".page");
    }

    private void EnforceLimit(string? excludedPath) {
        if (this.limitBytes <= 0) {
            return;
        }
        try {
            var files = new List<FileInfo>();
            long total = 0;
            foreach (string file in Directory.EnumerateFiles(this.root, "*.page")) {
                var info = new FileInfo(file);
                files.Add(info);
                total += info.Length;
            }
            if (total <= this.limitBytes) {
                return;
            }
            files.Sort((left, right) => left.LastWriteTimeUtc.CompareTo(right.LastWriteTimeUtc));
            lock (this.syncRoot) {
                foreach (FileInfo file in files) {
                    if (total <= this.limitBytes) {
                        break;
                    }
                    string fullPath = file.FullName;
                    if (string.Equals(fullPath, excludedPath, StringComparison.OrdinalIgnoreCase)
                        || this.pins.ContainsKey(fullPath)) {
                        continue;
                    }
                    try {
                        long length = file.Length;
                        file.Delete();
                        total -= length;
                    } catch (Exception exception) when (
                        exception is IOException
                        || exception is UnauthorizedAccessException) {
                    }
                }
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
        }
    }

    private sealed class NoopPin : IDisposable {

        public static readonly NoopPin Instance = new();

        public void Dispose() {
        }
    }

    private sealed class PinLease : IDisposable {

        private readonly PageContentCache cache;
        private readonly string path;
        private bool disposed;

        public PinLease(PageContentCache cache, string path) {
            this.cache = cache;
            this.path = path;
        }

        public void Dispose() {
            if (this.disposed) {
                return;
            }
            this.disposed = true;
            this.cache.Unpin(this.path);
        }
    }
}
