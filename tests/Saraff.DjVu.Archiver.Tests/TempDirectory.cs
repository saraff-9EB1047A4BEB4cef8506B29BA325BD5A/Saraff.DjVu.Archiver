using System;
using System.IO;

namespace Saraff.DjVu.Archiver.Tests;

internal sealed class TempDirectory : IDisposable {

    public TempDirectory() {
        this.Root = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(this.Root);
    }

    public string Root { get; }

    public string CreateFile(string relativePath, string content = "x") {
        string fullPath = Path.Combine(this.Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        File.WriteAllText(fullPath, content);
        return fullPath;
    }

    public void Dispose() {
        try {
            if (Directory.Exists(this.Root)) {
                Directory.Delete(this.Root, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
