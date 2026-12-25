using System.Text.Json;
using System.Text.Json.Serialization;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Specifies where a printed document is stored.
/// </summary>
public enum PrintDeliveryMode {
    CreateArchive,
    AddToArchive,
}

/// <summary>
/// Persistent settings of the virtual printer inbox.
/// </summary>
public sealed class PrintSettings {

    public bool Enabled { get; set; }

    public string? InboxDirectory { get; set; }

    public PrintDeliveryMode Mode { get; set; } = PrintDeliveryMode.CreateArchive;

    public string? OutputDirectory { get; set; }

    public string? ArchivePath { get; set; }

    public string? FolderPath { get; set; }

    public int Dpi { get; set; } = 300;

    public bool ImportMetadata { get; set; } = true;

    public bool Ocr { get; set; }

    public string OcrLanguage { get; set; } = "rus+eng";

    public string? OcrTessdataPath { get; set; }

    public double OcrMinConfidence { get; set; }

    public bool OcrReplaceExisting { get; set; }

    public bool KeepProcessedSource { get; set; }

    public string PrinterName { get; set; } = PrintPaths.DefaultPrinterName;

    public string ResolveInboxDirectory() => PrintPaths.ResolveInboxDirectory(this.InboxDirectory);

    public PdfRenderOptions CreateRenderOptions() {
        return new PdfRenderOptions {
            Dpi = this.Dpi > 0 ? this.Dpi : 300,
            TextMode = PdfTextMode.PdfText,
            ImportMetadata = this.ImportMetadata,
            Ocr = this.Ocr,
            OcrLanguage = string.IsNullOrWhiteSpace(this.OcrLanguage) ? "rus+eng" : this.OcrLanguage,
            OcrTessdataPath = this.OcrTessdataPath,
            OcrMinConfidence = this.OcrMinConfidence,
            OcrReplaceExisting = this.OcrReplaceExisting,
        };
    }

    public PrintJobTarget CreateTarget() {
        if (this.Mode == PrintDeliveryMode.AddToArchive) {
            string archive = this.ArchivePath?.Trim() ?? "";
            return PrintJobTarget.ToArchive(archive, string.IsNullOrWhiteSpace(this.FolderPath) ? null : this.FolderPath!.Trim());
        }
        return PrintJobTarget.ToDirectory(this.OutputDirectory?.Trim() ?? "");
    }

    public ArchiveCreationOptions CreateCreationOptions(string profileName = "auto") =>
        CreateCreationOptions(profileName, null);

    public ArchiveCreationOptions CreateCreationOptions(
        string profileName,
        CompressionProfileStore? profileStore) {
        CompressionProfile profile = (profileStore ?? CompressionProfileStore.Shared).Get(profileName);
        return new ArchiveCreationOptions {
            AllowOverwrite = true,
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions {
                Dpi = this.Dpi > 0 ? this.Dpi : 300,
                Lossless = profile.Lossless,
                Quality = profile.Quality,
                LossLevel = profile.LossLevel,
                Clean = profile.Clean,
                PaletteColors = profile.PaletteColors,
            },
            RequireOutline = true,
        };
    }

    /// <summary>
    /// Validates the settings and returns the kind of problem found.
    /// </summary>
    public PrintSettingsIssue GetValidationIssue(out string? detail) {
        detail = null;
        if (this.Dpi is < 1 or > 2400) {
            return PrintSettingsIssue.DpiOutOfRange;
        }
        if (!string.IsNullOrWhiteSpace(this.InboxDirectory)
            && !PrintPaths.TryResolveInboxDirectory(this.InboxDirectory, out _, out string? inboxError)) {
            detail = inboxError;
            return PrintSettingsIssue.InboxPathInvalid;
        }
        if (this.Mode == PrintDeliveryMode.AddToArchive) {
            if (string.IsNullOrWhiteSpace(this.ArchivePath)) {
                return PrintSettingsIssue.ArchivePathMissing;
            }
            if (!PrintPaths.TryGetFullPath(this.ArchivePath, out _)) {
                return PrintSettingsIssue.ArchivePathInvalid;
            }
        } else if (string.IsNullOrWhiteSpace(this.OutputDirectory)) {
            return PrintSettingsIssue.OutputDirectoryMissing;
        } else if (!PrintPaths.TryGetFullPath(this.OutputDirectory, out _)) {
            return PrintSettingsIssue.OutputDirectoryInvalid;
        }
        return PrintSettingsIssue.None;
    }

    /// <summary>
    /// Returns a user-facing validation error, or <see langword="null"/> when the settings are usable.
    /// </summary>
    public string? GetValidationError() {
        PrintSettingsIssue issue = this.GetValidationIssue(out string? detail);
        return issue switch {
            PrintSettingsIssue.DpiOutOfRange => "Print DPI must be between 1 and 2400.",
            PrintSettingsIssue.InboxPathInvalid => "Invalid print inbox path: " + (detail ?? ""),
            PrintSettingsIssue.ArchivePathMissing => "Specify an archive path for printed pages.",
            PrintSettingsIssue.ArchivePathInvalid => "Invalid archive path for printed pages.",
            PrintSettingsIssue.OutputDirectoryMissing => "Specify an output folder for printed archives.",
            PrintSettingsIssue.OutputDirectoryInvalid => "Invalid output folder for printed archives.",
            _ => null,
        };
    }

    /// <summary>
    /// Compares settings values without reference equality.
    /// </summary>
    public bool ContentEquals(PrintSettings? other) {
        if (other == null) {
            return false;
        }
        return this.Enabled == other.Enabled
            && string.Equals(this.InboxDirectory, other.InboxDirectory, StringComparison.Ordinal)
            && this.Mode == other.Mode
            && string.Equals(this.OutputDirectory, other.OutputDirectory, StringComparison.Ordinal)
            && string.Equals(this.ArchivePath, other.ArchivePath, StringComparison.Ordinal)
            && string.Equals(this.FolderPath, other.FolderPath, StringComparison.Ordinal)
            && this.Dpi == other.Dpi
            && this.ImportMetadata == other.ImportMetadata
            && this.Ocr == other.Ocr
            && string.Equals(this.OcrLanguage, other.OcrLanguage, StringComparison.Ordinal)
            && string.Equals(this.OcrTessdataPath, other.OcrTessdataPath, StringComparison.Ordinal)
            && this.OcrMinConfidence.Equals(other.OcrMinConfidence)
            && this.OcrReplaceExisting == other.OcrReplaceExisting
            && this.KeepProcessedSource == other.KeepProcessedSource
            && string.Equals(this.PrinterName, other.PrinterName, StringComparison.Ordinal);
    }
}

/// <summary>
/// Describes a validation problem in <see cref="PrintSettings"/>.
/// </summary>
public enum PrintSettingsIssue {
    None,
    DpiOutOfRange,
    InboxPathInvalid,
    ArchivePathMissing,
    ArchivePathInvalid,
    OutputDirectoryMissing,
    OutputDirectoryInvalid,
}

/// <summary>
/// Loads and saves virtual printer settings.
/// </summary>
public static class PrintSettingsStore {

    private static readonly JsonSerializerOptions Options = new() {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static PrintSettings Load(string? path = null) {
        string filePath = Path.GetFullPath(path ?? PrintPaths.SettingsFilePath);
        try {
            if (!File.Exists(filePath)) {
                return new PrintSettings();
            }
            string json = File.ReadAllText(filePath);
            return JsonSerializer.Deserialize<PrintSettings>(json, Options) ?? new PrintSettings();
        } catch (IOException) {
            return new PrintSettings();
        } catch (JsonException) {
            return new PrintSettings();
        } catch (UnauthorizedAccessException) {
            return new PrintSettings();
        }
    }

    public static void Save(PrintSettings settings, string? path = null) {
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }
        string filePath = Path.GetFullPath(path ?? PrintPaths.SettingsFilePath);
        string? directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string json = JsonSerializer.Serialize(settings, Options);
        AtomicFile.Write(filePath, stream => {
            using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(json);
        });
    }
}
