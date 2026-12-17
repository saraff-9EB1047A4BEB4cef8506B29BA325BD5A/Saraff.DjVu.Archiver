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

    /// <summary>
    /// Writes bytes atomically, falling back to an in-place overwrite when the destination is locked.
    /// </summary>
    public static void WriteAllBytesAllowLocked(string path, byte[] data) {
        try {
            WriteAllBytes(path, data);
        } catch (Exception exception) when (
            (exception is UnauthorizedAccessException || exception is IOException)
            && File.Exists(path)) {
            using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            stream.Write(data, 0, data.Length);
        }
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
