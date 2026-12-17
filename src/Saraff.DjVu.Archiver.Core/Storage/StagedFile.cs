using System;
using System.IO;

namespace Saraff.DjVu.Archiver.Storage;

internal static class StagedFile {

    public static string WriteBeside(string targetPath, byte[] data) {
        string fullPath = Path.GetFullPath(targetPath);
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
                stream.Write(data, 0, data.Length);
                stream.Flush(flushToDisk: true);
            }
            return temporary;
        } catch {
            TryDelete(temporary);
            throw;
        }
    }

    public static void TryDelete(string? path) {
        if (string.IsNullOrEmpty(path)) {
            return;
        }
        try {
            File.Delete(path!);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
