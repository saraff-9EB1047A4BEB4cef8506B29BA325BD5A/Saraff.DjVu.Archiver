using System;
using System.IO;

namespace Saraff.DjVu.Archiver.Storage;

/// <summary>
/// Writes files atomically by using a sibling temporary file.
/// </summary>
public static class AtomicFile {

    /// <summary>
    /// Writes bytes to a file atomically.
    /// </summary>
    public static void WriteAllBytes(string path, byte[] data) {
        Write(path, stream => stream.Write(data, 0, data.Length));
    }

    private const string BackupSuffix = ".dvfolio-atomic.bak";
    private const string PendingSuffix = ".dvfolio-atomic.pending";

    /// <summary>
    /// Restores a backup left by an interrupted in-place write when an application-owned pending marker exists.
    /// </summary>
    public static bool TryRestoreBackup(string path) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string fullPath = Path.GetFullPath(path);
        string pending = GetPendingPath(fullPath);
        if (!File.Exists(pending)) {
            return false;
        }
        string backup = GetBackupPath(fullPath);
        try {
            if (!File.Exists(backup)) {
                TryDelete(pending);
                return false;
            }
            if (File.Exists(fullPath)) {
                File.Copy(backup, fullPath, overwrite: true);
            } else {
                File.Move(backup, fullPath);
            }
            TryDelete(backup);
            TryDelete(pending);
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    /// <summary>
    /// Writes bytes atomically, falling back to an in-place overwrite when the destination is locked.
    /// </summary>
    public static void WriteAllBytesAllowLocked(string path, byte[] data) {
        if (data == null) {
            throw new ArgumentNullException(nameof(data));
        }
        WriteAllowLocked(path, stream => stream.Write(data, 0, data.Length));
    }

    /// <summary>
    /// Writes a file atomically through a callback, falling back to an in-place overwrite when locked.
    /// </summary>
    public static void WriteAllowLocked(string path, Action<Stream> write) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (write == null) {
            throw new ArgumentNullException(nameof(write));
        }

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None)) {
                write(stream);
                stream.Flush();
            }
            if (!File.Exists(fullPath)) {
                File.Move(temporary, fullPath);
                return;
            }
            try {
                File.Replace(temporary, fullPath, null);
                return;
            } catch (Exception exception) when (
                exception is IOException || exception is UnauthorizedAccessException) {
                WriteInPlaceWithBackup(fullPath, stream => {
                    using FileStream source = new(
                        temporary,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.Read);
                    source.CopyTo(stream);
                });
            }
        } finally {
            TryDelete(temporary);
        }
    }

    private static void WriteInPlaceWithBackup(string path, Action<Stream> write) {
        string backup = GetBackupPath(path);
        string pending = GetPendingPath(path);
        File.Copy(path, backup, overwrite: true);
        File.WriteAllText(pending, string.Empty);
        bool writeStarted = false;
        try {
            using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)) {
                writeStarted = true;
                write(stream);
                stream.Flush(flushToDisk: true);
            }
        } catch (Exception exception) {
            if (writeStarted) {
                try {
                    File.Copy(backup, path, overwrite: true);
                } catch (Exception) {
                    throw new IOException(
                        "Не удалось записать файл и восстановить исходную версию. "
                        + "Резервная копия сохранена: " + backup,
                        exception);
                }
            }
            TryDelete(backup);
            TryDelete(pending);
            throw;
        }
        TryDelete(backup);
        TryDelete(pending);
    }

    private static string GetBackupPath(string fullPath) {
        return fullPath + BackupSuffix;
    }

    private static string GetPendingPath(string fullPath) {
        return fullPath + PendingSuffix;
    }

    /// <summary>
    /// Writes a file atomically using the supplied callback.
    /// </summary>
    public static void Write(string path, Action<Stream> write) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        if (write == null) {
            throw new ArgumentNullException(nameof(write));
        }

        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }

        string temporary = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None)) {
                write(stream);
                stream.Flush();
            }
            if (File.Exists(fullPath)) {
                File.Replace(temporary, fullPath, null);
            } else {
                File.Move(temporary, fullPath);
            }
        } catch {
            TryDelete(temporary);
            throw;
        }
    }

    private static void TryDelete(string path) {
        try {
            File.Delete(path);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
