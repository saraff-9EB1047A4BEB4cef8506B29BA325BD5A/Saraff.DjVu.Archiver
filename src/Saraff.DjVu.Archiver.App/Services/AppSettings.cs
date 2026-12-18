using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.App.Services;

public sealed class AppSettings {

    public string Theme { get; set; } = "system";

    public string Language { get; set; } = "ru";

    public string DefaultProfile { get; set; } = "auto";

    public bool IncludeRootFolder { get; set; } = true;

    public bool Recursive { get; set; } = true;

    public bool PreserveHierarchy { get; set; } = true;

    public ImportMode FolderImportMode { get; set; } = ImportMode.OneDocument;

    public string? LastOutputDirectory { get; set; }

    public string[] RecentArchives { get; set; } = Array.Empty<string>();

    public double TreePaneWidth { get; set; } = 260;

    public double PagesPaneWidth { get; set; } = 240;

    public int CreateDpi { get; set; }

    public int ScanDpi { get; set; } = 300;

    public string ScanPixelType { get; set; } = "color";

    public bool ScanShowUi { get; set; } = true;

    public bool ScanDuplex { get; set; }

    public bool ScanUseAdf { get; set; } = true;

    public int ScanMaxPages { get; set; }

    public string ScanPageSize { get; set; } = "auto";

    public double? ScanBrightness { get; set; }

    public double? ScanContrast { get; set; }

    public int PdfDpi { get; set; } = 300;

    public string OcrLanguage { get; set; } = "rus+eng";

    public string? OcrTessdataPath { get; set; }

    public bool OcrReplaceExisting { get; set; } = true;

    public double OcrMinConfidence { get; set; }

    public bool PdfImportMetadata { get; set; } = true;

    public bool PdfOcrOnImport { get; set; }

    public string PdfExportCompression { get; set; } = "lossless";

    public int PdfExportJpegQuality { get; set; } = 90;

    public int PdfExportRotation { get; set; }

    public bool PdfExportApplyPageRotation { get; set; }

    public bool PdfExportOcr { get; set; }
}

public static class AppSettingsService {

    private static readonly JsonSerializerOptions Options = new() {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DirectoryPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SARAFF",
        "DjVuFolio");

    public static string FilePath => Path.Combine(DirectoryPath, "settings.json");

    public static AppSettings Load() {
        try {
            if (!File.Exists(FilePath)) {
                return new AppSettings();
            }
            string json = File.ReadAllText(FilePath);
            return JsonSerializer.Deserialize<AppSettings>(json, Options) ?? new AppSettings();
        } catch (IOException) {
            return new AppSettings();
        } catch (JsonException) {
            return new AppSettings();
        } catch (UnauthorizedAccessException) {
            return new AppSettings();
        }
    }

    public static void Save(AppSettings settings) {
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }
        string json = JsonSerializer.Serialize(settings, Options);
        AtomicFile.Write(FilePath, stream => {
            using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(json);
        });
    }
}
