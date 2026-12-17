using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;

namespace Saraff.DjVu.Archiver.App.Services;

public static class CliCommandBuilder {

    public static string Quote(string? value) {
        if (value == null) {
            value = "";
        }
        bool windows = OperatingSystem.IsWindows();
        bool safe = value.Length != 0 && value.All(character =>
            char.IsAsciiLetterOrDigit(character)
            || character is '_' or '-' or '.' or '/'
            || (windows && character is '\\' or ':'));
        if (safe) {
            return value;
        }
        // Commands are intended for PowerShell on Windows and POSIX shells on Linux.
        // Literal single-quoted strings avoid variable and escape expansion in both.
        return windows
            ? "'" + value.Replace("'", "''") + "'"
            : "'" + value.Replace("'", "'\\''") + "'";
    }

    public static string FormatCommand(string verb, IEnumerable<string?> arguments) {
        return "dvfolio " + verb + " " + string.Join(" ", arguments.Where(argument => argument != null).Select(Quote));
    }

    public static string TreeCommand(string archivePath) {
        return FormatCommand("tree", new[] { archivePath });
    }

    public static string ExtractCommand(
        string archivePath,
        string? nodePath,
        ArchiveExtractionFormat format,
        bool restorePaths,
        bool stripRoot,
        bool flat,
        bool overwrite) {

        var arguments = new List<string?> {
            archivePath,
            "--out",
            Loc.T("Cli.Placeholder.OutDir"),
            "--format",
            FormatExtraction(format),
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (!restorePaths) {
            arguments.Add("--no-restore-paths");
        }
        if (stripRoot) {
            arguments.Add("--strip-root");
        }
        if (flat) {
            arguments.Add("--flat");
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("extract", arguments);
    }

    public static string ExportPdfCommand(
        string archivePath,
        string? nodePath,
        bool includeTextLayer,
        bool includeOutline,
        string outputPath,
        bool overwrite = false) {

        var arguments = new List<string?> {
            archivePath,
            outputPath,
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (!includeTextLayer) {
            arguments.Add("--no-text");
        }
        if (!includeOutline) {
            arguments.Add("--no-outline");
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("export-pdf", arguments);
    }

    public static string ExportTiffCommand(
        string archivePath,
        string? nodePath,
        string outputPath,
        bool overwrite = false) {

        var arguments = new List<string?> {
            archivePath,
            outputPath,
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("export-tiff", arguments);
    }

    public static string OcrCommand(
        string archivePath,
        string? nodePath,
        string language,
        string? tessdataPath,
        bool replaceExisting,
        double minConfidence = 0) {

        var arguments = new List<string?> {
            archivePath,
            "--lang",
            string.IsNullOrWhiteSpace(language) ? "rus+eng" : language,
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (!string.IsNullOrWhiteSpace(tessdataPath)) {
            arguments.Add("--tessdata");
            arguments.Add(tessdataPath);
        }
        if (minConfidence > 0) {
            arguments.Add("--min-confidence");
            arguments.Add(minConfidence.ToString("0.##", CultureInfo.InvariantCulture));
        }
        if (!replaceExisting) {
            arguments.Add("--no-replace");
        }
        return FormatCommand("ocr", arguments);
    }

    public static string ExportTextCommand(
        string archivePath,
        string? nodePath,
        string outputPath,
        bool includePageMarkers = false,
        bool overwrite = false) {

        var arguments = new List<string?> {
            archivePath,
            outputPath,
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (includePageMarkers) {
            arguments.Add("--page-markers");
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("export-text", arguments);
    }

    public static string SearchTextCommand(
        string archivePath,
        string? nodePath,
        string query,
        bool caseSensitive = false,
        bool wholeWord = false) {

        var arguments = new List<string?> {
            archivePath,
            string.IsNullOrWhiteSpace(query) ? Loc.T("Cli.Placeholder.Query") : query,
        };
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            arguments.Add("--node");
            arguments.Add(nodePath);
        }
        if (caseSensitive) {
            arguments.Add("--case-sensitive");
        }
        if (wholeWord) {
            arguments.Add("--whole-word");
        }
        return FormatCommand("search", arguments);
    }

    public static string AddCommand(
        string archivePath,
        string? folderPath,
        IEnumerable<string> sources,
        string profileName = "auto",
        int dpi = 0) {

        var arguments = new List<string?> { archivePath };
        arguments.AddRange(sources);
        AddCommonCreationOptions(arguments, profileName, dpi);
        if (!string.IsNullOrWhiteSpace(folderPath)) {
            arguments.Add("--at");
            arguments.Add(folderPath);
        }
        return FormatCommand("add", arguments);
    }

    public static string AddPdfCommand(
        string archivePath,
        string? folderPath,
        string pdfPath,
        string profileName = "auto",
        int dpi = 0) {

        var arguments = new List<string?> {
            archivePath,
            "--pdf",
            pdfPath,
        };
        AddCommonCreationOptions(arguments, profileName, dpi);
        if (!string.IsNullOrWhiteSpace(folderPath)) {
            arguments.Add("--at");
            arguments.Add(folderPath);
        }
        return FormatCommand("add", arguments);
    }

    public static string CreateCommand(
        string outputPath,
        IEnumerable<string> sources,
        ArchiveCreationSettings settings,
        bool overwrite = false) {

        var arguments = new List<string?> { outputPath };
        arguments.AddRange(sources);
        if (!string.IsNullOrWhiteSpace(settings.ProfileName)) {
            arguments.Add("--profile");
            arguments.Add(settings.ProfileName);
        }
        if (settings.Dpi > 0) {
            arguments.Add("--dpi");
            arguments.Add(settings.Dpi.ToString(CultureInfo.InvariantCulture));
        }
        if (settings.Mode != ImportMode.OneDocument) {
            arguments.Add("--mode");
            arguments.Add(FormatImportMode(settings.Mode));
        }
        if (!settings.IncludeRootFolder) {
            arguments.Add("--no-root");
        }
        if (!settings.Recursive) {
            arguments.Add("--no-recursive");
        }
        if (!settings.PreserveHierarchy) {
            arguments.Add("--flat");
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("create", arguments);
    }

    public static string CreatePdfCommand(
        string outputPath,
        string pdfPath,
        ArchiveCreationSettings settings,
        bool overwrite = false) {

        var arguments = new List<string?> {
            outputPath,
            "--pdf",
            pdfPath,
        };
        if (settings.Dpi > 0) {
            arguments.Add("--dpi");
            arguments.Add(settings.Dpi.ToString(CultureInfo.InvariantCulture));
        }
        if (!string.IsNullOrWhiteSpace(settings.ProfileName)) {
            arguments.Add("--profile");
            arguments.Add(settings.ProfileName);
        }
        if (overwrite) {
            arguments.Add("--overwrite");
        }
        return FormatCommand("create", arguments);
    }

    public static string MkdirCommand(string archivePath, string folderPath) {
        return FormatCommand("mkdir", new[] { archivePath, folderPath });
    }

    public static string RenameCommand(string archivePath, string path, string? newName = null) {
        return FormatCommand("rename", new[] {
            archivePath,
            path,
            newName ?? Loc.T("Cli.Placeholder.NewName"),
        });
    }

    public static string MoveCommand(
        string archivePath,
        string path,
        string? destinationFolder = null,
        string? beforePath = null,
        string? afterPath = null) {

        string destination = string.IsNullOrWhiteSpace(destinationFolder)
            ? Loc.T("Cli.Placeholder.DestinationFolder")
            : destinationFolder!;
        var arguments = new List<string?> {
            archivePath,
            path,
            destination,
        };
        if (!string.IsNullOrWhiteSpace(beforePath)) {
            arguments.Add("--before");
            arguments.Add(beforePath);
        } else if (!string.IsNullOrWhiteSpace(afterPath)) {
            arguments.Add("--after");
            arguments.Add(afterPath);
        }
        return FormatCommand("move", arguments);
    }

    public static string RemoveCommand(string archivePath, string path, bool keepPages = false) {
        var arguments = new List<string?> { archivePath, path };
        if (keepPages) {
            arguments.Add("--keep-pages");
        }
        return FormatCommand("rm", arguments);
    }

    public static string FormatExtraction(ArchiveExtractionFormat format) {
        return format switch {
            ArchiveExtractionFormat.DjVuPage => "djvu",
            ArchiveExtractionFormat.PngImage => "png",
            ArchiveExtractionFormat.JpegImage => "jpeg",
            ArchiveExtractionFormat.BmpImage => "bmp",
            ArchiveExtractionFormat.WebPImage => "webp",
            _ => "tiff",
        };
    }

    public static string FormatImportMode(ImportMode mode) {
        return mode switch {
            ImportMode.PerFile => "per-file",
            ImportMode.Mirror => "mirror",
            ImportMode.PerFolder => "per-folder",
            _ => "one",
        };
    }

    private static void AddCommonCreationOptions(
        ICollection<string?> arguments,
        string profileName,
        int dpi) {

        if (!string.IsNullOrWhiteSpace(profileName)) {
            arguments.Add("--profile");
            arguments.Add(profileName);
        }
        if (dpi > 0) {
            arguments.Add("--dpi");
            arguments.Add(dpi.ToString(CultureInfo.InvariantCulture));
        }
    }
}
