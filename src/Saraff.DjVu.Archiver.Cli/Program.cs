using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.Scanning.TwainX;
#if WINDOWS
using Saraff.DjVu.Archiver.Scanning.Twain;
#endif
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Pdf;

namespace Saraff.DjVu.Archiver.Cli;

internal static class Program {

    private const string ProductName = "SARAFF DjVuFolio";

    private static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    public static int Main(string[] args) {
        try {
            return Run(args);
        } catch (OperationCanceledException) {
            Console.Error.WriteLine("Отменено.");
            return 4;
        } catch (ImportPlanException exception) {
            Console.Error.WriteLine(exception.Message);
            foreach (string detail in exception.Details) {
                Console.Error.WriteLine("  " + detail);
            }
            return 5;
        } catch (ArchiveManifestException exception) {
            Console.Error.WriteLine(exception.Message);
            return 5;
        } catch (ArgumentException exception) {
            Console.Error.WriteLine(exception.Message);
            return 2;
        } catch (ArchiveValidationException exception) {
            Console.Error.WriteLine(exception.Message);
            return 5;
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is NotSupportedException) {
            Console.Error.WriteLine(exception.Message);
            return 1;
        } catch (Exception exception) {
            Console.Error.WriteLine(exception.Message);
            return 3;
        }
    }

    private static int Run(string[] args) {
        if (args.Length == 0) {
            PrintHelp();
            return 2;
        }

        return args[0].ToLowerInvariant() switch {
            "help" or "-h" or "--help" => PrintHelpAndReturn(),
            "version" or "--version" => PrintVersion(),
            "doctor" => Doctor(),
            "profiles" => Profiles(args.Skip(1).ToArray()),
            "create" => Create(args.Skip(1).ToArray()),
            "extract" => Extract(args.Skip(1).ToArray()),
            "add" => AddPagesCommand(args.Skip(1).ToArray()),
            "mkdir" => CreateFolderCommand(args.Skip(1).ToArray()),
            "rename" => RenameCommand(args.Skip(1).ToArray()),
            "move" => MoveCommand(args.Skip(1).ToArray()),
            "rm" => RemoveCommand(args.Skip(1).ToArray()),
            "scan" => ScanCommand(args.Skip(1).ToArray()),
            "ocr" => OcrCommand(args.Skip(1).ToArray()),
            "export-pdf" => ExportPdfCommand(args.Skip(1).ToArray()),
            "export-tiff" => ExportTiffCommand(args.Skip(1).ToArray()),
            "integrate" => IntegrateCommand(args.Skip(1).ToArray()),
            "tree" => Tree(args.Skip(1).ToArray()),
            "plan" => Plan(args.Skip(1).ToArray()),
            _ => UnknownCommand(args[0]),
        };
    }

    private static int Plan(string[] args) {
        if (args.Length == 0) {
            Console.Error.WriteLine("Использование: dvfolio plan create <sources...> | dvfolio plan extract <archive.djvu>");
            return 2;
        }
        if (string.Equals(args[0], "create", StringComparison.OrdinalIgnoreCase)) {
            return PlanCreate(args.Skip(1).ToArray());
        }
        if (string.Equals(args[0], "extract", StringComparison.OrdinalIgnoreCase)) {
            return PlanExtract(args.Skip(1).ToArray());
        }
        Console.Error.WriteLine("Неизвестная команда плана: " + args[0]);
        return 2;
    }

    private static int PlanCreate(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count == 0) {
            Console.Error.WriteLine("Укажите хотя бы один источник.");
            return 2;
        }
        if (!TryParseImportMode(parsed.GetValue("--mode") ?? "one", out ImportMode mode)) {
            Console.Error.WriteLine("Некорректное значение --mode. Допустимо: one, per-file, mirror, per-folder.");
            return 2;
        }

        ImportRequest request = BuildImportRequest(parsed, mode, parsed.Positionals);
        if (mode == ImportMode.OneDocument) {
            ImportPlan plan = ImportPlanner.Create(request);
            if (parsed.Has("--json")) {
                var payload = new {
                    product = ProductName,
                    mode = "one",
                    rootName = plan.RootName,
                    tree = ArchiveManifestSerializer.ToManifest(plan.Tree),
                    files = plan.Files.Select(file => new {
                        source = file.FullPath,
                        relativePath = file.RelativePath,
                        size = file.Length,
                    }),
                    skipped = plan.Skipped,
                };
                Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
                return 0;
            }

            string label = string.IsNullOrWhiteSpace(plan.RootName)
                ? "archive.djvu"
                : plan.RootName + ".djvu";
            TreePrinter.Print(plan.Tree, label, Console.Out);
            Console.Out.WriteLine();
            Console.Out.WriteLine($"Файлов: {plan.Files.Count}; страниц в плане: {plan.Tree.EnumeratePages().Count()}.");
            PrintSkipped(plan.Skipped);
            return 0;
        }

        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);
        if (parsed.Has("--json")) {
            var payload = new {
                product = ProductName,
                mode = FormatImportMode(mode),
                rootName = batch.RootName,
                documents = batch.Documents.Select(document => new {
                    output = document.RelativeOutputPath,
                    tree = ArchiveManifestSerializer.ToManifest(document.Plan.Tree),
                    files = document.Plan.Files.Select(file => new {
                        source = file.FullPath,
                        relativePath = file.RelativePath,
                        size = file.Length,
                    }),
                }),
                skipped = batch.Skipped,
            };
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            return 0;
        }

        foreach (ImportDocumentPlan document in batch.Documents) {
            TreePrinter.Print(document.Plan.Tree, document.RelativeOutputPath, Console.Out);
            Console.Out.WriteLine();
        }
        int fileCount = batch.Documents.Sum(document => document.Plan.Files.Count);
        int pageCount = batch.Documents.Sum(document => document.Plan.Tree.EnumeratePages().Count());
        Console.Out.WriteLine(
            $"Документов: {batch.Documents.Count}; файлов: {fileCount}; страниц в плане: {pageCount}.");
        PrintSkipped(batch.Skipped);
        return 0;
    }

    private static void PrintSkipped(IReadOnlyList<string> skippedItems) {
        if (skippedItems.Count == 0) {
            return;
        }
        Console.Out.WriteLine($"Пропущено: {skippedItems.Count}.");
        foreach (string skipped in skippedItems.Take(20)) {
            Console.Out.WriteLine("  " + skipped);
        }
        if (skippedItems.Count > 20) {
            Console.Out.WriteLine("  ...");
        }
    }

    private static ImportRequest BuildImportRequest(
        ParsedArguments parsed,
        ImportMode mode,
        IEnumerable<string> sources) {

        var request = new ImportRequest {
            Mode = mode,
            Recursive = !parsed.Has("--no-recursive"),
            IncludeRootFolder = !parsed.Has("--no-root"),
            PreserveHierarchy = !parsed.Has("--flat"),
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }
        return request;
    }

    private static bool TryParseImportMode(string value, out ImportMode mode) {
        string normalized = value.Trim().ToLowerInvariant().Replace("-", "").Replace("_", "");
        switch (normalized) {
            case "one" or "single" or "onedocument":
                mode = ImportMode.OneDocument;
                return true;
            case "perfile":
                mode = ImportMode.PerFile;
                return true;
            case "mirror":
                mode = ImportMode.Mirror;
                return true;
            case "perfolder":
                mode = ImportMode.PerFolder;
                return true;
            default:
                mode = ImportMode.OneDocument;
                return false;
        }
    }

    private static string FormatImportMode(ImportMode mode) {
        return mode switch {
            ImportMode.PerFile => "per-file",
            ImportMode.Mirror => "mirror",
            ImportMode.PerFolder => "per-folder",
            _ => "one",
        };
    }

    private static int AddPagesCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string? pdf = parsed.GetValue("--pdf");
        if (parsed.Positionals.Count < (pdf == null ? 2 : 1)) {
            Console.Error.WriteLine("Использование: dvfolio add <archive.djvu> <sources...> | --pdf <file.pdf> [--at <folder>] [--pages 1-5] [--profile auto] [--dpi N] [--json]");
            return 2;
        }

        string archive = parsed.Positionals[0];
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        if (pdf != null) {
            PdfRenderOptions renderOptions = BuildPdfRenderOptions(parsed);
            ArchiveEditResult pdfResult = PdfArchiveService.AddToArchive(
                archive,
                pdf,
                parsed.GetValue("--at"),
                renderOptions,
                options);
            PrintEditResult(pdfResult, parsed.Has("--json"));
            return 0;
        }
        List<string> sources = parsed.Positionals.Skip(1).ToList();
        ArchiveEditResult result = ArchiveEditor.AddPages(
            archive,
            sources,
            parsed.GetValue("--at"),
            parsed.GetValue("--before"),
            parsed.GetValue("--after"),
            options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private static int CreateFolderCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio mkdir <archive.djvu> <folder-path> [--json]");
            return 2;
        }
        ArchiveEditResult result = ArchiveEditor.CreateFolder(
            parsed.Positionals[0],
            parsed.Positionals[1],
            BuildCreationOptions(parsed));
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private static PdfRenderOptions BuildPdfRenderOptions(ParsedArguments parsed) {
        int dpi = 300;
        string? dpiText = parsed.GetValue("--dpi");
        if (!string.IsNullOrWhiteSpace(dpiText)) {
            if (!int.TryParse(dpiText, out dpi) || dpi <= 0) {
                throw new ArgumentException("Некорректное значение --dpi: " + dpiText);
            }
        }
        IReadOnlyList<int>? pages = ParsePageSelection(parsed.GetValue("--pages"));
        return new PdfRenderOptions {
            Dpi = dpi,
            Password = parsed.GetValue("--password"),
            Pages = pages == null || pages.Count == 0
                ? null
                : pages.Select(index => index + 1).OrderBy(page => page).ToArray(),
            TextMode = parsed.Has("--no-pdf-text") ? PdfTextMode.None : PdfTextMode.PdfText,
        };
    }

    private static int OcrCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio ocr <archive.djvu> [--node <path>] [--pages 1-5] [--lang rus+eng] [--tessdata <dir>] [--no-replace] [--json]");
            return 2;
        }
        var options = new OcrOptions {
            Language = parsed.GetValue("--lang") ?? "rus+eng",
            TessdataPath = parsed.GetValue("--tessdata"),
            ReplaceExisting = !parsed.Has("--no-replace"),
            NodePath = parsed.GetValue("--node"),
            PageIndices = ParsePageSelection(parsed.GetValue("--pages")),
        };
        int count = ArchiveOcrService.Recognize(parsed.Positionals[0], options);
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = parsed.Positionals[0],
                pages = count,
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Распознано страниц: " + count);
        }
        return 0;
    }

    private static int ExportPdfCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio export-pdf <archive.djvu> <out.pdf> [--node <path>] [--pages 1-5] [--no-text] [--no-outline] [--overwrite]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string output = parsed.Positionals[1];
        if (File.Exists(output) && !parsed.Has("--overwrite")) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }
        string fullOutput = Path.GetFullPath(output);
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            int count;
            using (FileStream stream = File.Create(temporary)) {
                count = SkiaPdfExporter.Export(
                    archive,
                    stream,
                    parsed.GetValue("--node"),
                    ParsePageSelection(parsed.GetValue("--pages")),
                    includeTextLayer: !parsed.Has("--no-text"),
                    includeOutline: !parsed.Has("--no-outline"));
            }
            if (File.Exists(fullOutput)) {
                File.Replace(temporary, fullOutput, null);
            } else {
                File.Move(temporary, fullOutput);
            }
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    archive,
                    output = fullOutput,
                    pages = count,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Экспортировано страниц: " + count + " → " + output);
            }
        } catch {
            try {
                File.Delete(temporary);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
            throw;
        }
        return 0;
    }

    private static int ExportTiffCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio export-tiff <archive.djvu> <out.tif> [--node <path>] [--pages 1-5] [--overwrite] [--json]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string output = parsed.Positionals[1];
        if (File.Exists(output) && !parsed.Has("--overwrite")) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }
        string fullOutput = Path.GetFullPath(output);
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            int count;
            using (FileStream stream = File.Create(temporary)) {
                count = MultiPageTiffExporter.Export(
                    archive,
                    stream,
                    parsed.GetValue("--node"),
                    ParsePageSelection(parsed.GetValue("--pages")));
            }
            if (File.Exists(fullOutput)) {
                File.Replace(temporary, fullOutput, null);
            } else {
                File.Move(temporary, fullOutput);
            }
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    archive,
                    output = fullOutput,
                    pages = count,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Экспортировано страниц: " + count + " → " + output);
            }
        } catch {
            try {
                File.Delete(temporary);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
            throw;
        }
        return 0;
    }

    private static int RenameCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 3) {
            Console.Error.WriteLine("Использование: dvfolio rename <archive.djvu> <path> <new-name> [--json]");
            return 2;
        }
        ArchiveEditResult result = ArchiveEditor.Rename(
            parsed.Positionals[0],
            parsed.Positionals[1],
            parsed.Positionals[2],
            BuildCreationOptions(parsed));
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private static int MoveCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 3) {
            Console.Error.WriteLine("Использование: dvfolio move <archive.djvu> <path> <destination-folder> [--before <path>|--after <path>] [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        string? before = parsed.GetValue("--before");
        string? after = parsed.GetValue("--after");
        ArchiveEditResult result = before != null || after != null
            ? ArchiveEditor.MoveRelative(
                parsed.Positionals[0],
                parsed.Positionals[1],
                parsed.Positionals[2],
                before,
                after,
                options)
            : ArchiveEditor.Move(
                parsed.Positionals[0],
                parsed.Positionals[1],
                parsed.Positionals[2],
                options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private static int RemoveCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio rm <archive.djvu> <path> [--keep-pages] [--json]");
            return 2;
        }
        ArchiveEditResult result = ArchiveEditor.Remove(
            parsed.Positionals[0],
            parsed.Positionals[1],
            parsed.Has("--keep-pages"),
            BuildCreationOptions(parsed));
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private static ArchiveCreationOptions BuildCreationOptions(ParsedArguments parsed) {
        CompressionProfile profile = CompressionProfileStore.Shared.Get(parsed.GetValue("--profile") ?? "auto");
        int dpi = 0;
        string? dpiText = parsed.GetValue("--dpi");
        if (!string.IsNullOrWhiteSpace(dpiText) && !int.TryParse(dpiText, out dpi)) {
            throw new ArgumentException("Некорректное значение --dpi: " + dpiText);
        }
        return new ArchiveCreationOptions {
            AllowOverwrite = parsed.Has("--overwrite"),
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions {
                Dpi = dpi,
                Lossless = profile.Lossless,
                Quality = profile.Quality,
                LossLevel = profile.LossLevel,
                Clean = profile.Clean,
                PaletteColors = profile.PaletteColors,
            },
            RequireOutline = true,
        };
    }

    private static void PrintEditResult(ArchiveEditResult result, bool json) {
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = result.ArchivePath,
                pages = result.PageCount,
                warnings = result.Warnings,
            }, JsonOptions));
            return;
        }
        Console.Out.WriteLine("Изменён: " + result.ArchivePath);
        Console.Out.WriteLine("Страниц: " + result.PageCount);
        foreach (string warning in result.Warnings) {
            Console.Out.WriteLine("Предупреждение: " + warning);
        }
    }

    private static int ScanCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string backend = parsed.GetValue("--backend") ?? (OperatingSystem.IsWindows() ? "twain-aux" : "twainx");
        IScannerProvider provider;
        if (string.Equals(backend, "twainx", StringComparison.OrdinalIgnoreCase)) {
            provider = new TwainXScannerProvider(new TwainXScannerProviderOptions {
                DsmPath = parsed.GetValue("--dsm"),
            });
        } else if (string.Equals(backend, "twain-aux", StringComparison.OrdinalIgnoreCase)) {
#if WINDOWS
            provider = new TwainAuxScannerProvider(new TwainAuxScannerProviderOptions {
                HostPath = parsed.GetValue("--host"),
            });
#else
            Console.Error.WriteLine(
                "Бэкенд twain-aux доступен только в Windows-сборке CLI: "
                + "dotnet run -f net10.0-windows -- scan --backend twain-aux ...");
            return 2;
#endif
        } else {
            Console.Error.WriteLine("Неизвестный --backend: " + backend);
            return 2;
        }

        if (!provider.IsAvailable) {
            Console.Error.WriteLine(
                "Бэкенд " + backend + " недоступен или отключён после ошибки. "
                + "Проверьте DSM/драйвер сканера; на Windows можно использовать --backend twain-aux.");
            return 3;
        }

        if (parsed.Has("--list")) {
            IReadOnlyList<ScannerDevice> devices = provider
                .GetDevicesAsync()
                .GetAwaiter()
                .GetResult();
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    backend,
                    devices,
                }, JsonOptions));
            } else if (devices.Count == 0) {
                Console.Out.WriteLine("Устройства не найдены.");
            } else {
                Console.Out.WriteLine("Доступные сканеры:");
                foreach (ScannerDevice device in devices) {
                    Console.Out.WriteLine("  [" + device.Id + "] " + device.Name);
                }
            }
            return 0;
        }

        string? sourceText = parsed.GetValue("--source");
        if (!int.TryParse(sourceText, out int sourceIndex) || sourceIndex < 0) {
            Console.Error.WriteLine("Укажите --source <index> (см. dvfolio scan --list).");
            return 2;
        }
        string? output = parsed.GetValue("--output");
        string? addTo = parsed.GetValue("--add-to");
        if (string.IsNullOrWhiteSpace(output) == string.IsNullOrWhiteSpace(addTo)) {
            Console.Error.WriteLine("Укажите ровно один параметр: --output <file.djvu> или --add-to <archive.djvu>.");
            return 2;
        }
        if (!string.IsNullOrWhiteSpace(output) && File.Exists(output) && !parsed.Has("--overwrite")) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }

        int dpi = 300;
        string? dpiText = parsed.GetValue("--dpi");
        if (!string.IsNullOrWhiteSpace(dpiText) && !int.TryParse(dpiText, out dpi)) {
            Console.Error.WriteLine("Некорректное значение --dpi: " + dpiText);
            return 2;
        }
        int maxPages = 0;
        string? maxPagesText = parsed.GetValue("--max-pages");
        if (!string.IsNullOrWhiteSpace(maxPagesText) && !int.TryParse(maxPagesText, out maxPages)) {
            Console.Error.WriteLine("Некорректное значение --max-pages: " + maxPagesText);
            return 2;
        }
        ScanPixelType pixelType = (parsed.GetValue("--pixel-type") ?? "color").ToLowerInvariant() switch {
            "color" or "colour" => ScanPixelType.Color,
            "gray" or "grey" => ScanPixelType.Gray,
            "bilevel" or "bw" or "binary" => ScanPixelType.Bilevel,
            _ => throw new ArgumentException("Неизвестный --pixel-type: " + parsed.GetValue("--pixel-type")),
        };

        var settings = new ScanSettings {
            Dpi = dpi,
            PixelType = pixelType,
            ShowUi = parsed.Has("--show-ui"),
            Duplex = parsed.Has("--duplex"),
            UseAdf = !parsed.Has("--flatbed"),
            MaxPages = maxPages,
        };
        ScannerDevice scanner = new(sourceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), "");
        string tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-scan-" + Guid.NewGuid().ToString("N"));
        try {
            IReadOnlyList<ScannedFile> files = ScanAcquisitionService
                .CaptureAsync(provider, scanner, settings, tempDirectory)
                .GetAwaiter()
                .GetResult();
            if (files.Count == 0) {
                Console.Error.WriteLine("Сканер не вернул ни одной страницы.");
                return 5;
            }
            if (!string.IsNullOrWhiteSpace(addTo)) {
                ArchiveEditResult edit = ArchiveEditor.AddPages(
                    addTo!,
                    files.Select(file => file.Path).ToList(),
                    parsed.GetValue("--at"),
                    options: BuildCreationOptions(parsed));
                PrintEditResult(edit, parsed.Has("--json"));
                return 0;
            }

            var request = new ImportRequest {
                IncludeRootFolder = false,
                PreserveHierarchy = false,
                Recursive = false,
            };
            foreach (ScannedFile file in files) {
                request.Sources.Add(file.Path);
            }
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationResult result = ArchiveCreator.Create(
                plan,
                output!,
                BuildCreationOptions(parsed));
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    output = result.OutputPath,
                    pages = result.PageCount,
                    warnings = result.Warnings,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Создан: " + result.OutputPath);
                Console.Out.WriteLine("Страниц: " + result.PageCount);
            }
            return 0;
        } finally {
            try {
                if (Directory.Exists(tempDirectory)) {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    private static int Extract(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio extract <archive.djvu> --out <dir> [--format djvu|tiff] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--overwrite] [--dry-run] [--json]");
            return 2;
        }

        string formatName = (parsed.GetValue("--format") ?? "tiff").ToLowerInvariant();
        ArchiveExtractionFormat format = formatName switch {
            "djvu" or "djv" => ArchiveExtractionFormat.DjVuPage,
            "tif" or "tiff" => ArchiveExtractionFormat.TiffImage,
            "png" => ArchiveExtractionFormat.PngImage,
            "jpg" or "jpeg" => ArchiveExtractionFormat.JpegImage,
            "bmp" => ArchiveExtractionFormat.BmpImage,
            "webp" => ArchiveExtractionFormat.WebPImage,
            _ => throw new ArgumentException("Неподдерживаемый формат: " + formatName),
        };
        string extension = format switch {
            ArchiveExtractionFormat.DjVuPage => ".djvu",
            ArchiveExtractionFormat.TiffImage => ".tif",
            ArchiveExtractionFormat.PngImage => ".png",
            ArchiveExtractionFormat.JpegImage => ".jpg",
            ArchiveExtractionFormat.BmpImage => ".bmp",
            ArchiveExtractionFormat.WebPImage => ".webp",
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        ArchiveInfo info = ArchiveInspector.Read(parsed.Positionals[0]);
        var request = new ExtractionRequest {
            Tree = info.Tree,
            DestinationRoot = parsed.GetValue("--out") ?? Directory.GetCurrentDirectory(),
            SourceArchivePath = info.Path,
            NodePath = parsed.GetValue("--node"),
            RestoreOriginalPaths = !parsed.Has("--no-restore-paths"),
            StripRoot = parsed.Has("--strip-root"),
            Flat = parsed.Has("--flat"),
            FileNamePattern = parsed.GetValue("--pattern"),
            OutputExtension = extension,
        };
        request.PageIndices = ParsePageSelection(parsed.GetValue("--pages"));

        ExtractionPlan plan = ExtractionPlanner.Create(request);
        if (parsed.Has("--dry-run")) {
            Console.Out.WriteLine("План извлечения (файлы не создаются):");
            foreach (ExtractionItem item in plan.Items) {
                Console.Out.WriteLine("  #" + (item.Page.PageIndex + 1) + "  " + item.RelativeOutputPath);
            }
            foreach (string warning in plan.Warnings) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
            return 0;
        }

        if (!parsed.Has("--overwrite")) {
            string? existing = plan.Items
                .Select(item => item.FullOutputPath)
                .FirstOrDefault(File.Exists);
            if (existing != null) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + existing);
                return 5;
            }
        }

        string[] preexisting = plan.Items
            .Select(item => item.FullOutputPath)
            .Where(File.Exists)
            .ToArray();
        ArchiveExtractionResult result;
        try {
            result = ArchiveExtractor.Extract(
                info,
                plan,
                format,
                DjVuEnvironment.CreateEncoderOptions());
        } catch {
            foreach (ExtractionItem item in plan.Items) {
                if (!ArchivePathSanitizer.AreSamePath(item.FullOutputPath, info.Path)
                    && !preexisting.Contains(item.FullOutputPath, StringComparer.OrdinalIgnoreCase)
                    && File.Exists(item.FullOutputPath)) {
                    try {
                        File.Delete(item.FullOutputPath);
                    } catch (IOException) {
                    } catch (UnauthorizedAccessException) {
                    }
                }
            }
            throw;
        }
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = info.Path,
                files = result.FileCount,
                destination = plan.DestinationRoot,
                warnings = plan.Warnings.Concat(result.Warnings).ToArray(),
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Извлечено файлов: " + result.FileCount);
            Console.Out.WriteLine("Каталог: " + plan.DestinationRoot);
            foreach (string warning in plan.Warnings.Concat(result.Warnings)) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
        }
        return 0;
    }

    private static int PlanExtract(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio plan extract <archive.djvu> [--out <dir>] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--json]");
            return 2;
        }

        ArchiveInfo info = ArchiveInspector.Read(parsed.Positionals[0]);
        var request = new ExtractionRequest {
            Tree = info.Tree,
            DestinationRoot = parsed.GetValue("--out") ?? Directory.GetCurrentDirectory(),
            SourceArchivePath = info.Path,
            NodePath = parsed.GetValue("--node"),
            RestoreOriginalPaths = !parsed.Has("--no-restore-paths"),
            StripRoot = parsed.Has("--strip-root"),
            Flat = parsed.Has("--flat"),
            FileNamePattern = parsed.GetValue("--pattern"),
            OutputExtension = ParseOutputExtension(parsed.GetValue("--format")),
        };
        request.PageIndices = ParsePageSelection(parsed.GetValue("--pages"));

        ExtractionPlan plan = ExtractionPlanner.Create(request);
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = info.Path,
                destination = plan.DestinationRoot,
                files = plan.Items.Select(item => new {
                    page = item.Page.PageIndex + 1,
                    relativePath = item.RelativeOutputPath,
                    fullPath = item.FullOutputPath,
                }),
                directories = plan.Directories,
                warnings = plan.Warnings,
            }, JsonOptions));
            return 0;
        }

        Console.Out.WriteLine("План извлечения (файлы не создаются):");
        foreach (ExtractionItem item in plan.Items) {
            Console.Out.WriteLine(
                "  #" + (item.Page.PageIndex + 1) + "  " + item.RelativeOutputPath);
        }
        foreach (string directory in plan.Directories) {
            Console.Out.WriteLine("  [dir] " + directory);
        }
        foreach (string warning in plan.Warnings) {
            Console.Out.WriteLine("Предупреждение: " + warning);
        }
        return 0;
    }

    private static IReadOnlyList<int>? ParsePageSelection(string? value) {
        if (string.IsNullOrWhiteSpace(value) || string.Equals(value, "all", StringComparison.OrdinalIgnoreCase)) {
            return null;
        }

        var pages = new List<int>();
        foreach (string part in value!.Split(',', StringSplitOptions.RemoveEmptyEntries)) {
            string range = part.Trim();
            int dash = range.IndexOf('-');
            if (dash > 0) {
                if (!int.TryParse(range.Substring(0, dash), out int start)
                    || !int.TryParse(range.Substring(dash + 1), out int end)
                    || start <= 0
                    || end < start) {
                    throw new ArgumentException("Некорректный диапазон страниц: " + part);
                }
                for (int page = start; page <= end; page++) {
                    pages.Add(page - 1);
                }
            } else {
                if (!int.TryParse(range, out int page) || page <= 0) {
                    throw new ArgumentException("Некорректный номер страницы: " + part);
                }
                pages.Add(page - 1);
            }
        }
        return pages.Distinct().ToList();
    }

    private static string? ParseOutputExtension(string? format) {
        if (string.IsNullOrWhiteSpace(format)) {
            return null;
        }
        return format!.TrimStart('.').ToLowerInvariant() switch {
            "tif" or "tiff" => ".tif",
            "png" => ".png",
            "jpg" or "jpeg" => ".jpg",
            "bmp" => ".bmp",
            "webp" => ".webp",
            "djvu" or "djv" => ".djvu",
            _ => throw new ArgumentException("Неизвестный формат: " + format),
        };
    }

    private static int Create(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string? pdf = parsed.GetValue("--pdf");
        if (parsed.Positionals.Count < (pdf == null ? 2 : 1)) {
            Console.Error.WriteLine(
                "Использование: dvfolio create <out.djvu|out-dir> <sources...> "
                + "[--mode one|per-file|mirror|per-folder] [--profile auto] [--dpi N] "
                + "[--no-root] [--no-recursive] [--flat] [--overwrite] [--json]");
            return 2;
        }
        if (!TryParseImportMode(parsed.GetValue("--mode") ?? "one", out ImportMode mode)) {
            Console.Error.WriteLine("Некорректное значение --mode. Допустимо: one, per-file, mirror, per-folder.");
            return 2;
        }

        string outputPath = parsed.Positionals[0];
        if (pdf != null) {
            if (mode != ImportMode.OneDocument) {
                Console.Error.WriteLine("Режимы импорта папки нельзя использовать с --pdf.");
                return 2;
            }
            if (File.Exists(outputPath) && !parsed.Has("--overwrite")) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + outputPath);
                return 5;
            }
            PdfRenderOptions renderOptions = BuildPdfRenderOptions(parsed);
            ArchiveCreationResult pdfResult = PdfArchiveService.CreateArchive(
                pdf,
                outputPath,
                renderOptions,
                BuildCreationOptions(parsed));
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    output = pdfResult.OutputPath,
                    pages = pdfResult.PageCount,
                    warnings = pdfResult.Warnings,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Создан: " + pdfResult.OutputPath);
                Console.Out.WriteLine("Страниц: " + pdfResult.PageCount);
            }
            return 0;
        }

        if (mode == ImportMode.OneDocument) {
            if (File.Exists(outputPath) && !parsed.Has("--overwrite")) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + outputPath);
                return 5;
            }
            ImportRequest request = BuildImportRequest(parsed, mode, parsed.Positionals.Skip(1));
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationResult result = ArchiveCreator.Create(
                plan,
                outputPath,
                BuildCreationOptions(parsed));
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    output = result.OutputPath,
                    pages = result.PageCount,
                    warnings = result.Warnings,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Создан: " + result.OutputPath);
                Console.Out.WriteLine("Страниц: " + result.PageCount);
                foreach (string warning in result.Warnings) {
                    Console.Out.WriteLine("Предупреждение: " + warning);
                }
            }
            return 0;
        }

        if (File.Exists(outputPath)) {
            Console.Error.WriteLine("Выходной путь должен быть папкой, а не файлом: " + outputPath);
            return 5;
        }
        ImportRequest batchRequest = BuildImportRequest(parsed, mode, parsed.Positionals.Skip(1));
        ImportBatchPlan batch = ImportPlanner.CreateBatch(batchRequest);
        if (!parsed.Has("--overwrite")) {
            string? existing = batch.Documents
                .Select(document => batch.ResolveOutputPath(outputPath, document))
                .FirstOrDefault(File.Exists);
            if (existing != null) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + existing);
                return 5;
            }
        }
        ArchiveBatchCreationResult batchResult = ArchiveCreator.CreateBatch(
            batch,
            outputPath,
            BuildCreationOptions(parsed));
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                output = Path.GetFullPath(outputPath),
                mode = FormatImportMode(mode),
                documents = batchResult.Documents.Select(document => new {
                    output = document.RelativeOutputPath,
                    file = document.Result.OutputPath,
                    pages = document.Result.PageCount,
                }),
                pages = batchResult.PageCount,
                warnings = batchResult.Warnings,
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Создано документов: " + batchResult.Documents.Count);
            Console.Out.WriteLine("Страниц: " + batchResult.PageCount);
            Console.Out.WriteLine("Каталог: " + Path.GetFullPath(outputPath));
            foreach (string warning in batchResult.Warnings) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
        }
        return 0;
    }

    private static int Tree(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio tree <archive.djvu> [--json]");
            return 2;
        }

        ArchiveInfo info = ArchiveInspector.Read(parsed.Positionals[0]);
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                path = info.Path,
                pageCount = info.PageCount,
                hasManifest = info.HasManifest,
                tree = ArchiveManifestSerializer.ToManifest(info.Tree),
                metadata = info.Metadata,
                warnings = info.Warnings ?? Array.Empty<string>(),
            }, JsonOptions));
            return 0;
        }

        TreePrinter.Print(info.Tree, Path.GetFileName(info.Path), Console.Out);
        Console.Out.WriteLine();
        Console.Out.WriteLine(
            "Страниц: " + info.PageCount
            + "; манифест: " + (info.HasManifest ? "да" : "нет (дерево восстановлено из метаданных/оглавления)"));
        foreach (string warning in info.Warnings ?? Array.Empty<string>()) {
            Console.Out.WriteLine("Предупреждение: " + warning);
        }
        return 0;
    }

    private static int Doctor() {
        EnvironmentReport report = DjVuEnvironment.Probe();
        Console.Out.WriteLine(ProductName + " — диагностика");
        Console.Out.WriteLine();
        PrintStatus("libdjvulibre", report.IsDjVuLibreAvailable, report.DjVuLibreVersion ?? "не найдена");
        PrintStatus("native shim", report.IsShimAvailable, report.ShimAbiVersion == 0 ? "не найден" : "ABI " + report.ShimAbiVersion);
        string? pdfium = Directory.EnumerateFiles(
            AppContext.BaseDirectory,
            "*pdfium*",
            SearchOption.AllDirectories).FirstOrDefault();
        string tessdata = Path.Combine(AppContext.BaseDirectory, "tessdata");
        PrintStatus("PDFium", pdfium != null, pdfium ?? "не найден");
        PrintStatus("tessdata", Directory.Exists(tessdata), Directory.Exists(tessdata) ? tessdata : "не найден");
        if (!string.IsNullOrEmpty(report.LibraryDirectory)) {
            Console.Out.WriteLine("  library dir: " + report.LibraryDirectory);
        }
        if (!string.IsNullOrEmpty(report.ToolDirectory)) {
            Console.Out.WriteLine("  tool dir:    " + report.ToolDirectory);
        }
        Console.Out.WriteLine();
        foreach (ToolStatus tool in report.Tools) {
            PrintStatus(tool.Name, tool.IsAvailable, tool.Path ?? "не найден");
        }
        Console.Out.WriteLine();
        Console.Out.WriteLine("Предпросмотр/рендер: " + (report.CanRender ? "да" : "нет"));
        Console.Out.WriteLine("Извлечение страниц: " + (report.CanExtractPages ? "да" : "нет"));
        Console.Out.WriteLine("Native-сборка: " + (report.CanUseNativeComposition ? "да" : "нет"));
        return 0;
    }

    private static int IntegrateCommand(string[] args) {
        string action = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
        if (action is not ("install" or "uninstall" or "status" or "open-default-apps")) {
            Console.Error.WriteLine(
                "Использование: dvfolio integrate install|uninstall|status|open-default-apps "
                + "[--app <path>] [--context-menu|--no-context-menu] [--assoc|--no-assoc] [--json]");
            return 2;
        }

        ShellIntegration integration = ShellIntegration.CreateDefault();
        if (!integration.IsSupported) {
            Console.Error.WriteLine("Интеграция с системой не поддерживается на этой платформе.");
            return 3;
        }

        ParsedArguments parsed = ParsedArguments.Parse(args.Skip(1).ToArray());
        bool json = parsed.Has("--json");
        if (action == "open-default-apps") {
            if (!integration.OpenDefaultAppsSettings()) {
                Console.Error.WriteLine("Не удалось открыть параметры приложений по умолчанию.");
                return 3;
            }
            if (json) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    platform = integration.Platform,
                    opened = true,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine("Открыты параметры приложений по умолчанию.");
            }
            return 0;
        }

        string? appPath = parsed.GetValue("--app");
        if (action == "uninstall") {
            ShellIntegrationOptions uninstallOptions = BuildIntegrationOptions(appPath, allowMissing: true);
            integration.Uninstall(uninstallOptions);
            return PrintIntegrationStatus(integration, uninstallOptions, json, "Интеграция удалена.");
        }
        if (action == "install") {
            ShellIntegrationOptions installOptions = BuildIntegrationOptions(appPath, allowMissing: false);
            bool contextMenu = parsed.Has("--context-menu") || !parsed.Has("--no-context-menu");
            bool fileAssociation = parsed.Has("--assoc")
                || parsed.Has("--file-association")
                || !parsed.Has("--no-assoc");
            integration.Install(installOptions, contextMenu, fileAssociation);
            return PrintIntegrationStatus(integration, installOptions, json, "Интеграция обновлена.");
        }

        ShellIntegrationOptions statusOptions = BuildIntegrationOptions(appPath, allowMissing: true);
        return PrintIntegrationStatus(integration, statusOptions, json, null);
    }

    private static int PrintIntegrationStatus(
        ShellIntegration integration,
        ShellIntegrationOptions options,
        bool json,
        string? message) {

        ShellIntegrationStatus status = integration.GetStatus(options);
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                platform = integration.Platform,
                supported = status.IsSupported,
                contextMenu = status.ContextMenuInstalled,
                fileAssociation = status.FileAssociationInstalled,
                matchesCurrentExecutable = status.MatchesCurrentExecutable,
                registeredExecutable = status.RegisteredExecutablePath,
                executable = string.IsNullOrWhiteSpace(options.ExecutablePath) ? null : options.ExecutablePath,
                message,
            }, JsonOptions));
            return status.IsSupported ? 0 : 3;
        }

        if (!string.IsNullOrEmpty(message)) {
            Console.Out.WriteLine(message);
        }
        Console.Out.WriteLine("Платформа: " + integration.Platform);
        Console.Out.WriteLine("Контекстное меню: " + (status.ContextMenuInstalled ? "установлено" : "не установлено"));
        Console.Out.WriteLine("Ассоциация .djvu: " + (status.FileAssociationInstalled ? "установлена" : "не установлена"));
        if (!string.IsNullOrWhiteSpace(status.RegisteredExecutablePath)) {
            Console.Out.WriteLine("Зарегистрированное приложение: " + status.RegisteredExecutablePath);
        }
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath)) {
            Console.Out.WriteLine("Текущее приложение: " + options.ExecutablePath);
            if (!status.MatchesCurrentExecutable) {
                Console.Out.WriteLine(
                    "Записи указывают на другой путь — выполните integrate install для обновления.");
            }
        }
        return status.IsSupported ? 0 : 3;
    }

    private static ShellIntegrationOptions BuildIntegrationOptions(string? appPath, bool allowMissing) {
        string? executable = ResolveApplicationPath(appPath);
        if (executable == null) {
            if (allowMissing) {
                return new ShellIntegrationOptions();
            }
            throw new ArgumentException(
                "Не найдено приложение DjVuFolio рядом с dvfolio. "
                + "Укажите путь: dvfolio integrate install --app <DjVuFolio.exe>.");
        }
        string? iconPath = FindApplicationIcon(executable);
        return new ShellIntegrationOptions {
            ExecutablePath = executable,
            IconPath = iconPath,
        };
    }

    private static string? ResolveApplicationPath(string? explicitPath) {
        if (!string.IsNullOrWhiteSpace(explicitPath)) {
            string fullPath = Path.GetFullPath(explicitPath!);
            if (Directory.Exists(fullPath)) {
                fullPath = Path.Combine(
                    fullPath,
                    OperatingSystem.IsWindows()
                        ? ShellIntegrationOptions.ApplicationFileName
                        : "DjVuFolio");
            }
            if (!File.Exists(fullPath)) {
                throw new ArgumentException("Приложение не найдено: " + fullPath);
            }
            return fullPath;
        }

        string baseDirectory = AppContext.BaseDirectory;
        string[] fileNames = OperatingSystem.IsWindows()
            ? new[] { ShellIntegrationOptions.ApplicationFileName, "DjVuFolio.exe" }
            : new[] { "DjVuFolio", "djvufolio" };
        var candidates = new List<string>();
        foreach (string fileName in fileNames) {
            candidates.Add(Path.Combine(baseDirectory, fileName));
            candidates.Add(Path.GetFullPath(Path.Combine(baseDirectory, "..", "DjVuFolio", fileName)));
            candidates.Add(Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", "DjVuFolio", fileName)));
        }
        foreach (string candidate in candidates) {
            if (File.Exists(candidate)) {
                return Path.GetFullPath(candidate);
            }
        }

        string? pathVariable = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVariable)) {
            string[] searchNames = OperatingSystem.IsWindows()
                ? new[] { "djvufolio.exe", "DjVuFolio.exe" }
                : new[] { "djvufolio", "DjVuFolio" };
            foreach (string directory in pathVariable!.Split(Path.PathSeparator)) {
                if (string.IsNullOrWhiteSpace(directory)) {
                    continue;
                }
                foreach (string name in searchNames) {
                    string candidate = Path.Combine(directory.Trim(), name);
                    if (File.Exists(candidate)) {
                        return Path.GetFullPath(candidate);
                    }
                }
            }
        }
        return null;
    }

    private static string? FindApplicationIcon(string executablePath) {
        string? directory = Path.GetDirectoryName(executablePath);
        if (string.IsNullOrEmpty(directory)) {
            return null;
        }
        string[] candidates = {
            Path.Combine(directory, "Assets", "DjVuFolio.svg"),
            Path.Combine(directory, "DjVuFolio.svg"),
            Path.Combine(directory, "Assets", "DjVuFolio.ico"),
        };
        foreach (string candidate in candidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }

    private static int Profiles(string[] args) {
        string command = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
        if (command == "list") {
            Console.Out.WriteLine("Профили сжатия (" + CompressionProfileStore.Shared.FilePath + "):");
            foreach (CompressionProfile profile in CompressionProfileStore.Shared.All) {
                bool custom = !CompressionProfiles.All.Any(
                    item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
                Console.Out.WriteLine(
                    (custom ? "  * " : "    ")
                    + profile.Name.PadRight(16) + profile.DisplayName + " — " + profile.Description);
            }
            return 0;
        }
        if (command == "show") {
            if (args.Length != 2) {
                Console.Error.WriteLine("Использование: dvfolio profiles show <name>");
                return 2;
            }
            try {
                CompressionProfile profile = CompressionProfileStore.Shared.Get(args[1]);
                Console.Out.WriteLine("name:          " + profile.Name);
                Console.Out.WriteLine("displayName:   " + profile.DisplayName);
                Console.Out.WriteLine("description:   " + profile.Description);
                Console.Out.WriteLine("lossless:      " + profile.Lossless);
                Console.Out.WriteLine("quality:       " + profile.Quality);
                Console.Out.WriteLine("lossLevel:     " + profile.LossLevel);
                Console.Out.WriteLine("clean:         " + profile.Clean);
                Console.Out.WriteLine("paletteColors: " + profile.PaletteColors);
                return 0;
            } catch (ArgumentException exception) {
                Console.Error.WriteLine(exception.Message);
                return 5;
            }
        }
        if (command is "import" or "export") {
            if (args.Length != 2) {
                Console.Error.WriteLine("Использование: dvfolio profiles " + command + " <file.json>");
                return 2;
            }
            if (command == "import") {
                int count = CompressionProfileStore.Shared.Import(args[1]);
                CompressionProfileStore.Shared.Save();
                Console.Out.WriteLine("Импортировано профилей: "
                    + count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            } else {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(args[1]));
                if (!string.IsNullOrEmpty(directory)) {
                    Directory.CreateDirectory(directory);
                }
                CompressionProfileStore.Shared.Export(args[1]);
                Console.Out.WriteLine("Экспортировано: " + args[1]);
            }
            return 0;
        }
        Console.Error.WriteLine("Использование: dvfolio profiles list|show <name>|import <file>|export <file>");
        return 2;
    }

    private static int PrintVersion() {
        Console.Out.WriteLine(ProductName + " " + ProductVersion.Current);
        return 0;
    }

    private static int PrintHelpAndReturn() {
        PrintHelp();
        return 0;
    }

    private static int UnknownCommand(string command) {
        Console.Error.WriteLine("Неизвестная команда: " + command);
        PrintHelp();
        return 2;
    }

    private static void PrintHelp() {
        Console.Out.WriteLine(ProductName + " — архиватор страниц DjVu");
        Console.Out.WriteLine();
        Console.Out.WriteLine("Использование:");
        Console.Out.WriteLine("  dvfolio plan create <sources...> [--mode one|per-file|mirror|per-folder] [--no-root] [--no-recursive] [--flat] [--json]");
        Console.Out.WriteLine("  dvfolio plan extract <archive.djvu> [--out <dir>] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--json]");
        Console.Out.WriteLine("  dvfolio create <out.djvu|out-dir> <sources...> [--mode one|per-file|mirror|per-folder] [--profile auto] [--dpi N] [--no-root] [--no-recursive] [--flat] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio tree <archive.djvu> [--json]");
        Console.Out.WriteLine("  dvfolio extract <archive.djvu> --out <dir> [--format djvu|tiff|png|jpeg|bmp|webp] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--overwrite] [--dry-run] [--json]");
        Console.Out.WriteLine("  dvfolio export-tiff <archive.djvu> <out.tif> [--node <path>] [--pages 1-5] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio add <archive.djvu> <sources...> [--at <folder>] [--before <page>] [--after <page>] [--profile auto] [--dpi N]");
        Console.Out.WriteLine("  dvfolio mkdir <archive.djvu> <folder-path>");
        Console.Out.WriteLine("  dvfolio rename <archive.djvu> <path> <new-name>");
        Console.Out.WriteLine("  dvfolio move <archive.djvu> <path> <destination-folder> [--before <path>|--after <path>]");
        Console.Out.WriteLine("  dvfolio rm <archive.djvu> <path> [--keep-pages]");
        Console.Out.WriteLine("  dvfolio scan --list [--backend twain-aux|twainx] [--host <path>] [--json]");
        Console.Out.WriteLine("  dvfolio scan --source N --dpi 300 --pixel-type color|gray|bilevel [--show-ui] [--duplex] [--max-pages N] --output <file.djvu> | --add-to <archive.djvu> [--at <folder>]");
        Console.Out.WriteLine("  dvfolio doctor");
        Console.Out.WriteLine("  dvfolio integrate install|uninstall|status|open-default-apps [--app <path>] [--context-menu|--no-context-menu] [--assoc|--no-assoc] [--json]");
        Console.Out.WriteLine("  dvfolio profiles list|show <name>|import <file>|export <file>");
        Console.Out.WriteLine("  dvfolio version");
        Console.Out.WriteLine("  dvfolio help");
        Console.Out.WriteLine();
        Console.Out.WriteLine("Сканирование: Windows — twain-aux с fallback host net10 -> net8 -> net48; Linux — twainx.");
    }

    private static void PrintStatus(string name, bool ok, string detail) {
        Console.Out.WriteLine((ok ? "[ok] " : "[--] ") + name.PadRight(14) + detail);
    }

    private sealed class ParsedArguments {

        private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase) {
            "--mode", "--profile", "--dpi", "--out", "--format",
            "--pages", "--node", "--at", "--before", "--after", "--pattern", "--include", "--exclude",
            "--backend", "--source", "--pixel-type", "--max-pages", "--output", "--add-to", "--dsm", "--host",
            "--pdf", "--password", "--lang", "--tessdata", "--app",
        };

        private readonly Dictionary<string, string?> _options;

        private ParsedArguments(List<string> positionals, Dictionary<string, string?> options) {
            this.Positionals = positionals;
            this._options = options;
        }

        public IReadOnlyList<string> Positionals { get; }

        public static ParsedArguments Parse(string[] args) {
            var positionals = new List<string>();
            var options = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++) {
                string arg = args[i];
                if (!arg.StartsWith("--", StringComparison.Ordinal)) {
                    positionals.Add(arg);
                    continue;
                }
                int equals = arg.IndexOf('=');
                if (equals >= 0) {
                    options[arg.Substring(0, equals)] = arg.Substring(equals + 1);
                } else if (ValueOptions.Contains(arg)
                    && i + 1 < args.Length
                    && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) {
                    options[arg] = args[++i];
                } else {
                    options[arg] = null;
                }
            }
            return new ParsedArguments(positionals, options);
        }

        public bool Has(string name) => this._options.ContainsKey(name);

        public string? GetValue(string name) => this._options.TryGetValue(name, out string? value) ? value : null;
    }
}
