using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Describes a file acquired from a scanner.
/// </summary>
public sealed record ScannedFile(string Path, string ContentType, string SuggestedName, int PageNumber);

/// <summary>
/// Acquires scanner pages into temporary files.
/// </summary>
public static class ScanAcquisitionService {

    /// <summary>
    /// Acquires pages from a scanner provider into the specified directory.
    /// </summary>
    public static async Task<IReadOnlyList<ScannedFile>> CaptureAsync(
        IScannerProvider provider,
        ScannerDevice device,
        ScanSettings settings,
        string directory,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (provider == null) {
            throw new ArgumentNullException(nameof(provider));
        }
        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }
        if (string.IsNullOrWhiteSpace(directory)) {
            throw new ArgumentException("A destination directory is required.", nameof(directory));
        }

        Directory.CreateDirectory(directory);
        var files = new List<ScannedFile>();
        try {
            await using IScanSession session = await provider.OpenAsync(
                device,
                settings,
                cancellationToken).ConfigureAwait(false);
            int pageNumber = 1;
            while (settings.MaxPages <= 0 || pageNumber <= settings.MaxPages) {
                cancellationToken.ThrowIfCancellationRequested();
                ScannedPage? page = await session.AcquireNextAsync(cancellationToken).ConfigureAwait(false);
                if (page == null) {
                    break;
                }
                using (page) {
                    string name = BuildFileName(page.FileName, pageNumber);
                    string path = Path.Combine(directory, name);
                    await using (var output = new FileStream(
                        path,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        81920,
                        useAsync: true)) {
                        await page.Content.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    }
                    files.Add(new ScannedFile(path, page.ContentType, page.FileName, pageNumber));
                    progress?.Report(new ArchiveProgress(
                        "scan",
                        pageNumber,
                        settings.MaxPages > 0 ? settings.MaxPages : pageNumber,
                        page.FileName));
                    pageNumber++;
                }
            }
        } catch {
            foreach (ScannedFile file in files) {
                TryDelete(file.Path);
            }
            throw;
        }
        return files;
    }

    private static string BuildFileName(string suggestedName, int pageNumber) {
        string name = Path.GetFileName(suggestedName ?? "");
        if (string.IsNullOrWhiteSpace(name)) {
            name = "scan-" + pageNumber.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".tif";
        } else {
            name = ArchivePathSanitizer.SanitizeSegment(name);
        }
        string extension = Path.GetExtension(name);
        if (string.IsNullOrEmpty(extension)) {
            name += ".tif";
        }
        string baseName = Path.GetFileNameWithoutExtension(name);
        return baseName + "-" + pageNumber.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + Path.GetExtension(name);
    }

    private static void TryDelete(string path) {
        try {
            File.Delete(path);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
