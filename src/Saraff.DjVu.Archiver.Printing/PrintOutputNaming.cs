using System;
using System.Globalization;
using System.IO;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Pdf;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Builds output file names for printed documents.
/// </summary>
internal static class PrintOutputNaming {

    public static string SuggestArchivePath(string sourcePath, string outputDirectory) {
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(baseName)
            || string.Equals(baseName, Path.GetFileNameWithoutExtension(PrintPaths.IncomingFileName), StringComparison.OrdinalIgnoreCase)) {
            string? title = TryReadTitle(sourcePath);
            baseName = !string.IsNullOrWhiteSpace(title)
                ? title!
                : "print-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        }
        string safeName = ArchivePathSanitizer.SanitizeSegment(baseName);
        string fullDirectory = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(fullDirectory);
        string candidate = Path.Combine(fullDirectory, safeName + ".djvu");
        int suffix = 2;
        while (File.Exists(candidate)) {
            candidate = Path.Combine(
                fullDirectory,
                safeName + "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".djvu");
            suffix++;
        }
        return candidate;
    }

    private static string? TryReadTitle(string sourcePath) {
        try {
            PdfMetadata metadata = PdfiumRasterizer.GetMetadata(sourcePath);
            return string.IsNullOrWhiteSpace(metadata.Title) ? null : metadata.Title!.Trim();
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidDataException
            || exception is UnauthorizedAccessException) {
            return null;
        }
    }
}
