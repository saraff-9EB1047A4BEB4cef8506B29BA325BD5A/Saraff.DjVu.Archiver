using System;
using System.IO;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Describes the destination for a printed document.
/// </summary>
public sealed record PrintJobTarget {

    public PrintDeliveryMode Mode { get; init; }

    public string? OutputDirectory { get; init; }

    public string? ExplicitOutputPath { get; init; }

    public string? ArchivePath { get; init; }

    public string? FolderPath { get; init; }

    public static PrintJobTarget ToDirectory(string directory) {
        return new PrintJobTarget {
            Mode = PrintDeliveryMode.CreateArchive,
            OutputDirectory = directory,
        };
    }

    public static PrintJobTarget ToFile(string outputPath) {
        return new PrintJobTarget {
            Mode = PrintDeliveryMode.CreateArchive,
            OutputDirectory = Path.GetDirectoryName(Path.GetFullPath(outputPath)),
            ExplicitOutputPath = Path.GetFullPath(outputPath),
        };
    }

    public static PrintJobTarget ToArchive(string archivePath, string? folderPath = null) {
        return new PrintJobTarget {
            Mode = PrintDeliveryMode.AddToArchive,
            ArchivePath = archivePath,
            FolderPath = string.IsNullOrWhiteSpace(folderPath) ? null : folderPath!.Trim(),
        };
    }
}

/// <summary>
/// Result of processing one printed document.
/// </summary>
public sealed record PrintJobOutcome(
    string SourcePath,
    string? OutputPath,
    int PageCount,
    bool Success,
    string? Error);
