using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Stages scanner pages in a temporary directory with deterministic names.
/// </summary>
public sealed class ScanSourceStager : IDisposable {

    /// <summary>
    /// Gets the logical archive folder used for staged scan pages.
    /// </summary>
    public const string LogicalFolderName = "scans";

    private readonly string _rootDirectory;
    private readonly string _scansDirectory;
    private int _nextPageNumber = 1;
    private bool _disposed;

    /// <summary>
    /// Initializes a new stager.
    /// </summary>
    public ScanSourceStager(string? rootDirectory = null) {
        this._rootDirectory = rootDirectory ?? Path.Combine(
            Path.GetTempPath(),
            "dvfolio-create-" + Guid.NewGuid().ToString("N"));
        this._scansDirectory = Path.Combine(this._rootDirectory, LogicalFolderName);
    }

    /// <summary>
    /// Gets the root temporary directory owned by the stager.
    /// </summary>
    public string RootDirectory => this._rootDirectory;

    /// <summary>
    /// Gets the directory containing staged scan pages.
    /// </summary>
    public string ScansDirectory => this._scansDirectory;

    /// <summary>
    /// Moves captured files into the staging directory using sequential names.
    /// </summary>
    public IReadOnlyList<string> StageFiles(IEnumerable<string> sourceFiles) {
        if (sourceFiles == null) {
            throw new ArgumentNullException(nameof(sourceFiles));
        }
        if (this._disposed) {
            throw new ObjectDisposedException(nameof(ScanSourceStager));
        }

        var sources = sourceFiles.ToList();
        if (sources.Count == 0) {
            return Array.Empty<string>();
        }

        Directory.CreateDirectory(this._scansDirectory);
        var staged = new List<string>(sources.Count);
        try {
            foreach (string source in sources) {
                if (string.IsNullOrWhiteSpace(source) || !File.Exists(source)) {
                    throw new FileNotFoundException("Scanned page file was not found.", source);
                }
                string extension = Path.GetExtension(source);
                if (string.IsNullOrEmpty(extension)) {
                    extension = ".tif";
                }
                string destination = Path.Combine(
                    this._scansDirectory,
                    "scan-" + this._nextPageNumber.ToString("D4", CultureInfo.InvariantCulture) + extension);
                this._nextPageNumber++;
                MoveOrCopy(source, destination);
                staged.Add(destination);
            }
            return staged;
        } catch {
            foreach (string path in staged) {
                TryDeleteFile(path);
            }
            throw;
        }
    }

    /// <summary>
    /// Deletes staged files owned by this stager.
    /// </summary>
    public void RemoveFiles(IEnumerable<string> paths) {
        if (paths == null) {
            throw new ArgumentNullException(nameof(paths));
        }
        if (this._disposed) {
            return;
        }

        string root = Path.GetFullPath(this._scansDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (string path in paths) {
            if (string.IsNullOrWhiteSpace(path)) {
                continue;
            }
            string fullPath = Path.GetFullPath(path);
            if (!fullPath.StartsWith(root, comparison)) {
                continue;
            }
            TryDeleteFile(fullPath);
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (this._disposed) {
            return;
        }
        this._disposed = true;
        try {
            if (Directory.Exists(this._rootDirectory)) {
                Directory.Delete(this._rootDirectory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static void MoveOrCopy(string source, string destination) {
        try {
            File.Move(source, destination);
        } catch (IOException) {
            File.Copy(source, destination);
            TryDeleteFile(source);
        }
    }

    private static void TryDeleteFile(string path) {
        try {
            if (File.Exists(path)) {
                File.Delete(path);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
