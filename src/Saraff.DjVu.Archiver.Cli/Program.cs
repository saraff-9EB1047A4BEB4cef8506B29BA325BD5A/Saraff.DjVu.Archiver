using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Composition;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Paths;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Cli;

internal sealed partial class CliApplication {

    private const string ProductName = "SARAFF DjVuFolio";

    private readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly JsonSerializerOptions PrintEventJsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly object LogSync = new();
    private bool Verbose;
    private bool Quiet;
    private bool ProgressEnabled;
    private bool BackupEnabled;
    private string? LogPath;

    public static int Main(string[] args) {
        using var services = new CliServices(() => ArchiverContainer.Create());
        var application = new CliApplication(services);
        return application.MainCore(args);
    }

    private readonly CliServices _services;

    public CliApplication(CliServices services) {
        this._services = services ?? throw new ArgumentNullException(nameof(services));
    }

    internal int MainCore(string[] args) {
        ConfigureContext(args);
        if (Quiet && Verbose) {
            Console.Error.WriteLine("Опции --quiet и --verbose несовместимы.");
            return 2;
        }
        try {
            ValidateCommonOptions(args);
        } catch (ArgumentException exception) {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        if (Quiet && !HasOption(args, "--json")) {
            Console.SetOut(TextWriter.Null);
        }
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        try {
            Log("start: " + FormatCommandForLog(args));
            int code = Run(args);
            if (Verbose) {
                Console.Error.WriteLine(
                    "[verbose] Завершено за " + stopwatch.ElapsedMilliseconds.ToString(CultureInfo.InvariantCulture) + " мс, код " + code);
            }
            Log("exit: " + code);
            return code;
        } catch (OperationCanceledException) {
            Console.Error.WriteLine("Отменено.");
            Log("canceled");
            return 4;
        } catch (ImportPlanException exception) {
            Console.Error.WriteLine(exception.Message);
            foreach (string detail in exception.Details) {
                Console.Error.WriteLine("  " + detail);
            }
            LogError(exception);
            return 5;
        } catch (ArchiveManifestException exception) {
            Console.Error.WriteLine(exception.Message);
            LogError(exception);
            return 5;
        } catch (ArgumentException exception) {
            Console.Error.WriteLine(exception.Message);
            LogError(exception);
            return 2;
        } catch (ArchiveValidationException exception) {
            Console.Error.WriteLine(exception.Message);
            LogError(exception);
            return 5;
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is NotSupportedException) {
            Console.Error.WriteLine(exception.Message);
            LogError(exception);
            if (Verbose) {
                Console.Error.WriteLine(exception);
            }
            return 1;
        } catch (Exception exception) {
            Console.Error.WriteLine(exception.Message);
            LogError(exception);
            if (Verbose) {
                Console.Error.WriteLine(exception);
            }
            return 3;
        }
    }

    private void ConfigureContext(string[] args) {
        Quiet = HasOption(args, "--quiet");
        Verbose = HasOption(args, "--verbose");
        ProgressEnabled = HasOption(args, "--progress");
        BackupEnabled = HasOption(args, "--backup");
        LogPath = GetOptionValue(args, "--log");
    }

    private bool HasOption(string[] args, string option) {
        foreach (string arg in args) {
            if (string.Equals(arg, option, StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase)) {
                return true;
            }
        }
        return false;
    }

    private void ValidateCommonOptions(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Has("--jobs")) {
            string? value = parsed.GetValue("--jobs");
            if (string.IsNullOrWhiteSpace(value)) {
                throw new ArgumentException("Укажите значение --jobs: --jobs N.");
            }
            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int jobs) || jobs <= 0) {
                throw new ArgumentException("Некорректное значение --jobs: " + value);
            }
        }
        if (parsed.Has("--temp")) {
            string? value = parsed.GetValue("--temp");
            if (string.IsNullOrWhiteSpace(value)) {
                throw new ArgumentException("Укажите значение --temp: --temp <dir>.");
            }
            try {
                _ = Path.GetFullPath(value!);
            } catch (Exception exception) when (
                exception is ArgumentException
                || exception is NotSupportedException
                || exception is PathTooLongException) {
                throw new ArgumentException("Некорректный путь --temp: " + value);
            }
        }
        if (parsed.Has("--log")) {
            string? value = parsed.GetValue("--log");
            if (string.IsNullOrWhiteSpace(value)) {
                throw new ArgumentException("Укажите значение --log: --log <file>.");
            }
        }
    }

    private string? GetOptionValue(string[] args, string option) {
        for (int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if (string.Equals(arg, option, StringComparison.OrdinalIgnoreCase)) {
                return i + 1 < args.Length ? args[i + 1] : null;
            }
            if (arg.StartsWith(option + "=", StringComparison.OrdinalIgnoreCase)) {
                return arg.Substring(option.Length + 1);
            }
        }
        return null;
    }

    private string FormatCommandForLog(string[] args) {
        var parts = new List<string>(args.Length);
        bool maskNext = false;
        foreach (string arg in args) {
            if (maskNext) {
                parts.Add("***");
                maskNext = false;
                continue;
            }
            if (string.Equals(arg, "--password", StringComparison.OrdinalIgnoreCase)) {
                parts.Add(arg);
                maskNext = true;
                continue;
            }
            if (arg.StartsWith("--password=", StringComparison.OrdinalIgnoreCase)) {
                parts.Add("--password=***");
                continue;
            }
            parts.Add(arg);
        }
        return string.Join(" ", parts);
    }

    private void Log(string message) {
        if (string.IsNullOrWhiteSpace(LogPath)) {
            return;
        }
        try {
            lock (LogSync) {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(LogPath!));
                if (!string.IsNullOrEmpty(directory)) {
                    Directory.CreateDirectory(directory);
                }
                File.AppendAllText(
                    LogPath!,
                    DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
                    + " " + message + Environment.NewLine);
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException) {
            if (Verbose) {
                Console.Error.WriteLine("[verbose] Не удалось записать журнал: " + exception.Message);
            }
        }
    }

    private void LogError(Exception exception) {
        Log("error: " + exception.GetType().Name + ": " + exception.Message);
    }

    private int Run(string[] args) {
        if (args.Length == 0) {
            PrintHelp();
            return 2;
        }

        string command = args[0].ToLowerInvariant();
        if (HasOption(args, "--dry-run") && command is not ("plan" or "extract")) {
            Console.Error.WriteLine("Опция --dry-run поддерживается только для команд plan и extract.");
            return 2;
        }

        return command switch {
            "help" or "-h" or "--help" => PrintHelpAndReturn(),
            "version" or "--version" => PrintVersion(),
            "doctor" => Doctor(),
            "profiles" => Profiles(StripCommonOptions(args.Skip(1).ToArray())),
            "create" => Create(args.Skip(1).ToArray()),
            "extract" => Extract(args.Skip(1).ToArray()),
            "add" => AddPagesCommand(args.Skip(1).ToArray()),
            "mkdir" => CreateFolderCommand(args.Skip(1).ToArray()),
            "rename" => RenameCommand(args.Skip(1).ToArray()),
            "rotate" => RotateCommand(args.Skip(1).ToArray()),
            "title" or "set-title" => TitleCommand(args.Skip(1).ToArray()),
            "move" => MoveCommand(args.Skip(1).ToArray()),
            "rm" => RemoveCommand(args.Skip(1).ToArray()),
            "scan" => ScanCommand(args.Skip(1).ToArray()),
            "print" => PrintCommand(args.Skip(1).ToArray()),
            "ocr" => OcrCommand(args.Skip(1).ToArray()),
            "languages" or "ocr-languages" => LanguagesCommand(args.Skip(1).ToArray()),
            "search" or "search-text" or "find" => SearchTextCommand(args.Skip(1).ToArray()),
            "export-text" => ExportTextCommand(args.Skip(1).ToArray()),
            "export-pdf" => ExportPdfCommand(args.Skip(1).ToArray()),
            "export-tiff" => ExportTiffCommand(args.Skip(1).ToArray()),
            "integrate" => IntegrateCommand(args.Skip(1).ToArray()),
            "mount" => MountCommand(StripCommonOptions(args.Skip(1).ToArray())),
            "unmount" => UnmountCommand(StripCommonOptions(args.Skip(1).ToArray())),
            "mounts" => MountsCommand(StripCommonOptions(args.Skip(1).ToArray())),
            "tree" => Tree(args.Skip(1).ToArray()),
            "info" => InfoCommand(args.Skip(1).ToArray()),
            "test" => TestCommand(args.Skip(1).ToArray()),
            "plan" => Plan(args.Skip(1).ToArray()),
            _ => UnknownCommand(args[0]),
        };
    }

    private IProgress<ArchiveProgress>? CreateProgress() {
        return ProgressEnabled
            ? new InlineProgress<ArchiveProgress>(value => {
                lock (LogSync) {
                    Console.Error.WriteLine(
                        "[" + value.Stage + "] "
                        + value.Current.ToString(CultureInfo.InvariantCulture) + "/"
                        + value.Total.ToString(CultureInfo.InvariantCulture) + " "
                        + (value.Message ?? ""));
                }
            })
            : null;
    }

    private string[] StripCommonOptions(string[] args) {
        var result = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if (string.Equals(arg, "--jobs", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--temp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--log", StringComparison.OrdinalIgnoreCase)) {
                if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) {
                    i++;
                }
                continue;
            }
            if (arg.StartsWith("--jobs=", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--temp=", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--log=", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--verbose", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--progress", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--yes", StringComparison.OrdinalIgnoreCase)
                || string.Equals(arg, "--backup", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            result.Add(arg);
        }
        return result.ToArray();
    }

    private int ParseJobs(ParsedArguments parsed) {
        string? value = parsed.GetValue("--jobs");
        if (!parsed.Has("--jobs")) {
            return 1;
        }
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --jobs: --jobs N.");
        }
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int jobs) || jobs <= 0) {
            throw new ArgumentException("Некорректное значение --jobs: " + value);
        }
        return jobs;
    }

    private ImportSortOrder ParseSortOrder(ParsedArguments parsed) {
        string? value = parsed.GetValue("--sort");
        if (!parsed.Has("--sort")) {
            return ImportSortOrder.Natural;
        }
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --sort: name, date или size.");
        }
        string normalized = value!.Trim().ToLowerInvariant();
        switch (normalized) {
            case "name" or "natural" or "path" or "имя":
                return ImportSortOrder.Natural;
            case "date" or "time" or "modified" or "mtime" or "дата":
                return ImportSortOrder.Date;
            case "size" or "размер":
                return ImportSortOrder.Size;
            default:
                throw new ArgumentException("Некорректное значение --sort. Допустимо: name, date, size.");
        }
    }

    private ArchiveMergePolicy ParseMergePolicy(ParsedArguments parsed) {
        string? value = parsed.GetValue("--merge-policy");
        if (!parsed.Has("--merge-policy")) {
            return ArchiveMergePolicy.Suffix;
        }
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --merge-policy: merge, replace или suffix.");
        }
        string normalized = value!.Trim().ToLowerInvariant().Replace("_", "-").Replace(" ", "-");
        switch (normalized) {
            case "merge" or "объединить":
                return ArchiveMergePolicy.Merge;
            case "replace" or "заменить":
                return ArchiveMergePolicy.Replace;
            case "suffix" or "add-suffix" or "addsuffix" or "rename" or "добавить-с-суффиксом":
                return ArchiveMergePolicy.Suffix;
            default:
                throw new ArgumentException(
                    "Некорректное значение --merge-policy. Допустимо: merge, replace, suffix.");
        }
    }

    private string? GetTempRoot(ParsedArguments parsed) {
        string? value = parsed.GetValue("--temp");
        if (string.IsNullOrWhiteSpace(value)) {
            return null;
        }
        string fullPath = Path.GetFullPath(value!);
        Directory.CreateDirectory(fullPath);
        return fullPath;
    }

    private void BackupExistingFile(string path) {
        if (!BackupEnabled || !File.Exists(path)) {
            return;
        }
        string backup = path + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".bak";
        int suffix = 2;
        while (File.Exists(backup)) {
            backup = path + "." + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)
                + "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".bak";
            suffix++;
        }
        File.Copy(path, backup, overwrite: false);
        if (Verbose) {
            Console.Error.WriteLine("[verbose] Резервная копия: " + backup);
        }
    }

    private bool CanOverwrite(ParsedArguments parsed) {
        return parsed.Has("--overwrite") || parsed.Has("--yes");
    }

    private int InfoCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio info <archive.djvu> [--json]");
            return 2;
        }
        ArchiveInfo info = this._services.Inspector.Read(parsed.Positionals[0]);
        long fileSize = new FileInfo(info.Path).Length;
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                path = info.Path,
                fileSize,
                pageCount = info.PageCount,
                hasManifest = info.HasManifest,
                isIndirect = info.IsIndirect,
                metadata = info.Metadata,
                tree = ArchiveManifestSerializer.ToManifest(info.Tree),
                warnings = info.Warnings ?? Array.Empty<string>(),
            }, JsonOptions));
            return 0;
        }

        Console.Out.WriteLine("Архив: " + info.Path);
        Console.Out.WriteLine("Размер: " + fileSize.ToString(CultureInfo.InvariantCulture) + " байт");
        Console.Out.WriteLine("Страниц: " + info.PageCount.ToString(CultureInfo.InvariantCulture));
        Console.Out.WriteLine("Манифест: " + (info.HasManifest ? "да" : "нет"));
        Console.Out.WriteLine("Тип: " + (info.IsIndirect ? "indirect" : "bundled"));
        foreach (KeyValuePair<string, string> pair in info.Metadata.OrderBy(item => item.Key, StringComparer.Ordinal)) {
            Console.Out.WriteLine("  " + pair.Key + " = " + pair.Value);
        }
        TreePrinter.Print(info.Tree, Path.GetFileName(info.Path), Console.Out);
        foreach (string warning in info.Warnings ?? Array.Empty<string>()) {
            Console.Out.WriteLine("Предупреждение: " + warning);
        }
        return 0;
    }

    private int TestCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio test <archive.djvu> [--json]");
            return 2;
        }
        ArchiveTestResult result = this._services.Tester.Test(parsed.Positionals[0]);
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = result.Path,
                valid = result.IsValid,
                pages = result.PageCount,
                checkedPages = result.CheckedPages,
                hasManifest = result.HasManifest,
                indirect = result.IsIndirect,
                errors = result.Errors,
                warnings = result.Warnings,
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Проверка: " + result.Path);
            Console.Out.WriteLine("Результат: " + (result.IsValid ? "корректен" : "обнаружены ошибки"));
            Console.Out.WriteLine(
                "Проверено страниц: " + result.CheckedPages.ToString(CultureInfo.InvariantCulture)
                + "/" + result.PageCount.ToString(CultureInfo.InvariantCulture));
            Console.Out.WriteLine("Манифест: " + (result.HasManifest ? "да" : "нет"));
            foreach (string error in result.Errors) {
                Console.Error.WriteLine("Ошибка: " + error);
            }
            foreach (string warning in result.Warnings) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
        }
        return result.IsValid ? 0 : 5;
    }

    private int Plan(string[] args) {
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

    private int PlanCreate(string[] args) {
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

    private void PrintSkipped(IReadOnlyList<string> skippedItems) {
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

    private ImportRequest BuildImportRequest(
        ParsedArguments parsed,
        ImportMode mode,
        IEnumerable<string> sources) {

        var request = new ImportRequest {
            Mode = mode,
            Recursive = !parsed.Has("--no-recursive"),
            IncludeRootFolder = !parsed.Has("--no-root"),
            PreserveHierarchy = !parsed.Has("--flat"),
            SortOrder = ParseSortOrder(parsed),
            NoReencode = parsed.Has("--no-reencode"),
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }
        return request;
    }

    private bool TryParseImportMode(string value, out ImportMode mode) {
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

    private string FormatImportMode(ImportMode mode) {
        return mode switch {
            ImportMode.PerFile => "per-file",
            ImportMode.Mirror => "mirror",
            ImportMode.PerFolder => "per-folder",
            _ => "one",
        };
    }

    private int AddPagesCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string? pdf = parsed.GetValue("--pdf");
        if (parsed.Positionals.Count < (pdf == null ? 2 : 1)) {
            Console.Error.WriteLine("Использование: dvfolio add <archive.djvu> <sources...> | --pdf <file.pdf> [--at <folder>] [--pages 1-5] [--no-pdf-text] [--no-pdf-metadata] [--ocr] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--ocr-replace] [--merge-policy merge|replace|suffix] [--sort name|date|size] [--no-reencode] [--profile auto] [--dpi N] [--json]");
            return 2;
        }

        string archive = parsed.Positionals[0];
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(archive);
        if (pdf != null) {
            PdfRenderOptions renderOptions = BuildPdfRenderOptions(parsed);
            ArchiveEditResult pdfResult = this._services.Pdf.AddToArchive(
                archive,
                pdf,
                parsed.GetValue("--at"),
                renderOptions,
                options);
            PrintEditResult(pdfResult, parsed.Has("--json"));
            return 0;
        }
        List<string> sources = parsed.Positionals.Skip(1).ToList();
        ArchiveEditResult result = this._services.Editor.AddPages(
            archive,
            sources,
            parsed.GetValue("--at"),
            parsed.GetValue("--before"),
            parsed.GetValue("--after"),
            options,
            cancellationToken: default,
            progress: CreateProgress());
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private int CreateFolderCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio mkdir <archive.djvu> <folder-path> [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        ArchiveEditResult result = this._services.Editor.CreateFolder(
            parsed.Positionals[0],
            parsed.Positionals[1],
            options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private PdfRenderOptions BuildPdfRenderOptions(ParsedArguments parsed) {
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
            ImportMetadata = !parsed.Has("--no-pdf-metadata") && !parsed.Has("--no-metadata"),
            Ocr = parsed.Has("--ocr"),
            OcrLanguage = parsed.GetValue("--lang") ?? "rus+eng",
            OcrTessdataPath = parsed.GetValue("--tessdata"),
            OcrMinConfidence = ParseMinConfidence(parsed),
            OcrReplaceExisting = parsed.Has("--ocr-replace"),
        };
    }

    private PdfExportOptions BuildPdfExportOptions(ParsedArguments parsed) {
        var options = new PdfExportOptions {
            NodePath = parsed.GetValue("--node"),
            PageIndices = ParsePageSelection(parsed.GetValue("--pages")),
            IncludeTextLayer = !parsed.Has("--no-text"),
            IncludeOutline = !parsed.Has("--no-outline"),
            ImageCompression = ParsePdfCompression(parsed.GetValue("--compression")),
            JpegQuality = ParseJpegQuality(parsed),
            Ocr = parsed.Has("--ocr"),
            OcrLanguage = parsed.GetValue("--lang") ?? "rus+eng",
            OcrTessdataPath = parsed.GetValue("--tessdata"),
            OcrMinConfidence = ParseMinConfidence(parsed),
            OcrReplaceExisting = parsed.Has("--ocr-replace"),
        };
        string? rotation = parsed.GetValue("--rotate") ?? parsed.GetValue("--rotation");
        if (string.Equals(rotation, "document", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rotation, "auto", StringComparison.OrdinalIgnoreCase)) {
            options.ApplyPageRotation = true;
        } else {
            options.Rotation = ParsePdfRotation(rotation);
        }
        if (parsed.Has("--use-page-rotation")) {
            options.ApplyPageRotation = true;
        }
        string? title = GetMetadataOverride(parsed, "--title");
        string? author = GetMetadataOverride(parsed, "--author");
        string? subject = GetMetadataOverride(parsed, "--subject");
        string? keywords = GetMetadataOverride(parsed, "--keywords");
        string? creator = GetMetadataOverride(parsed, "--creator");
        string? producer = GetMetadataOverride(parsed, "--producer");
        if (title != null
            || author != null
            || subject != null
            || keywords != null
            || creator != null
            || producer != null) {
            options.Metadata = new PdfMetadata {
                Title = title,
                Author = author,
                Subject = subject,
                Keywords = keywords,
                Creator = creator,
                Producer = producer,
            };
        }
        return options;
    }

    private string? GetMetadataOverride(ParsedArguments parsed, string option) {
        return parsed.Has(option)
            ? parsed.GetValue(option) ?? ""
            : null;
    }

    private PdfImageCompression ParsePdfCompression(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            return PdfImageCompression.Lossless;
        }
        return value.Trim().ToLowerInvariant() switch {
            "lossless" or "flate" or "none" => PdfImageCompression.Lossless,
            "jpeg" or "jpg" => PdfImageCompression.Jpeg,
            _ => throw new ArgumentException(
                "Некорректное значение --compression. Допустимо: lossless, jpeg."),
        };
    }

    private int ParseJpegQuality(ParsedArguments parsed) {
        string? value = parsed.GetValue("--quality") ?? parsed.GetValue("--jpeg-quality");
        if (string.IsNullOrWhiteSpace(value)) {
            return 90;
        }
        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int quality)
            || quality < 1
            || quality > 100) {
            throw new ArgumentException("Некорректное значение --quality (1-100): " + value);
        }
        return quality;
    }

    private PdfRotation ParsePdfRotation(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            return PdfRotation.None;
        }
        return value.Trim().ToLowerInvariant() switch {
            "0" or "none" => PdfRotation.None,
            "90" => PdfRotation.Rotate90,
            "180" => PdfRotation.Rotate180,
            "270" => PdfRotation.Rotate270,
            _ => throw new ArgumentException(
                "Некорректное значение --rotate. Допустимо: 0, 90, 180, 270, document."),
        };
    }

    private int OcrCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio ocr <archive.djvu> [--node <path>] [--pages 1-5] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--no-replace] [--json]");
            return 2;
        }
        double minConfidence = ParseMinConfidence(parsed);
        var options = new OcrOptions {
            Language = parsed.GetValue("--lang") ?? "rus+eng",
            TessdataPath = parsed.GetValue("--tessdata"),
            ReplaceExisting = !parsed.Has("--no-replace"),
            MinConfidence = minConfidence,
            NodePath = parsed.GetValue("--node"),
            PageIndices = ParsePageSelection(parsed.GetValue("--pages")),
        };
        BackupExistingFile(parsed.Positionals[0]);
        int count = this._services.Ocr.Recognize(parsed.Positionals[0], options);
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = parsed.Positionals[0],
                pages = count,
                minConfidence,
            }, JsonOptions));
        } else if (minConfidence > 0) {
            Console.Out.WriteLine(
                "Распознано страниц: " + count
                + " (порог уверенности: " + minConfidence.ToString(CultureInfo.InvariantCulture) + ")");
        } else {
            Console.Out.WriteLine("Распознано страниц: " + count);
        }
        return 0;
    }

    private double ParseMinConfidence(ParsedArguments parsed) {
        string? value = parsed.GetValue("--min-confidence") ?? parsed.GetValue("--confidence");
        if (value == null) {
            return 0;
        }
        if (!double.TryParse(
            value,
            NumberStyles.Float,
            CultureInfo.InvariantCulture,
            out double confidence)
            || double.IsNaN(confidence)
            || double.IsInfinity(confidence)
            || confidence < 0
            || confidence > 100) {
            throw new ArgumentException("Некорректное значение --min-confidence (0-100): " + value);
        }
        return confidence;
    }

    private int LanguagesCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string action = parsed.Positionals.Count == 0
            ? "list"
            : parsed.Positionals[0].ToLowerInvariant();
        string? tessdata = parsed.GetValue("--tessdata");
        switch (action) {
            case "list": {
                IReadOnlyList<OcrLanguageInfo> languages = OcrLanguageManager.ListLanguages(tessdata);
                if (parsed.Has("--json")) {
                    Console.Out.WriteLine(JsonSerializer.Serialize(new {
                        product = ProductName,
                        tessdata = TesseractOcrEngine.ResolveTessdata(tessdata),
                        count = languages.Count,
                        languages = languages.Select(item => new {
                            code = item.Code,
                            name = item.Name,
                            displayName = item.DisplayName,
                            path = item.FilePath,
                            size = item.SizeBytes,
                        }).ToArray(),
                    }, JsonOptions));
                } else {
                    Console.Out.WriteLine("Каталог tessdata: " + TesseractOcrEngine.ResolveTessdata(tessdata));
                    if (languages.Count == 0) {
                        Console.Out.WriteLine("Языковые модели OCR не установлены.");
                    } else {
                        foreach (OcrLanguageInfo language in languages) {
                            Console.Out.WriteLine(
                                "  " + language.DisplayName + " — " + language.FilePath);
                        }
                    }
                }
                return 0;
            }
            case "add": {
                if (parsed.Positionals.Count != 2) {
                    Console.Error.WriteLine("Использование: dvfolio languages add <file.traineddata> [--tessdata <dir>] [--overwrite] [--json]");
                    return 2;
                }
                OcrLanguageInfo added = OcrLanguageManager.AddLanguage(
                    parsed.Positionals[1],
                    tessdata,
                    overwrite: parsed.Has("--overwrite") || parsed.Has("--yes"));
                if (parsed.Has("--json")) {
                    Console.Out.WriteLine(JsonSerializer.Serialize(new {
                        product = ProductName,
                        code = added.Code,
                        name = added.Name,
                        path = added.FilePath,
                    }, JsonOptions));
                } else {
                    Console.Out.WriteLine("Язык OCR установлен: " + added.DisplayName + " → " + added.FilePath);
                }
                return 0;
            }
            case "remove": {
                if (parsed.Positionals.Count != 2) {
                    Console.Error.WriteLine("Использование: dvfolio languages remove <code> [--tessdata <dir>] [--json]");
                    return 2;
                }
                bool removed = OcrLanguageManager.RemoveLanguage(parsed.Positionals[1], tessdata);
                if (parsed.Has("--json")) {
                    Console.Out.WriteLine(JsonSerializer.Serialize(new {
                        product = ProductName,
                        code = parsed.Positionals[1],
                        removed,
                    }, JsonOptions));
                } else {
                    Console.Out.WriteLine(removed
                        ? "Язык OCR удалён: " + parsed.Positionals[1]
                        : "Язык OCR не найден: " + parsed.Positionals[1]);
                }
                return removed ? 0 : 1;
            }
            default:
                Console.Error.WriteLine("Использование: dvfolio languages [list|add <file.traineddata>|remove <code>] [--tessdata <dir>] [--json]");
                return 2;
        }
    }

    private int SearchTextCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count < 2) {
            Console.Error.WriteLine("Использование: dvfolio search <archive.djvu> <query> [--node <path>] [--pages 1-5] [--case-sensitive] [--whole-word] [--max N] [--json]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string query = string.Join(" ", parsed.Positionals.Skip(1));
        int maxResults = 0;
        string? maxText = parsed.GetValue("--max");
        if (!string.IsNullOrWhiteSpace(maxText)
            && (!int.TryParse(maxText, NumberStyles.Integer, CultureInfo.InvariantCulture, out maxResults)
                || maxResults < 0)) {
            throw new ArgumentException("Некорректное значение --max: " + maxText);
        }
        var options = new TextSearchOptions {
            NodePath = parsed.GetValue("--node"),
            PageIndices = ParsePageSelection(parsed.GetValue("--pages")),
            CaseSensitive = parsed.Has("--case-sensitive"),
            WholeWord = parsed.Has("--whole-word"),
            MaxResults = maxResults,
        };
        IReadOnlyList<TextSearchMatch> matches = this._services.Text.Search(
            archive,
            query,
            options,
            progress: CreateProgress());
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive,
                query,
                count = matches.Count,
                matches = matches.Select(match => new {
                    page = match.PageIndex + 1,
                    pageIndex = match.PageIndex,
                    path = match.PagePath,
                    name = match.PageName,
                    line = match.LineIndex + 1,
                    snippet = match.Snippet,
                    x = match.X,
                    y = match.Y,
                    width = match.Width,
                    height = match.Height,
                }).ToArray(),
            }, JsonOptions));
        } else if (matches.Count == 0) {
            Console.Out.WriteLine("Совпадения не найдены.");
        } else {
            foreach (TextSearchMatch match in matches) {
                string location = match.PagePath.Length != 0
                    ? match.PagePath
                    : "page-" + (match.PageIndex + 1).ToString(CultureInfo.InvariantCulture);
                Console.Out.WriteLine(
                    "Страница " + (match.PageIndex + 1).ToString(CultureInfo.InvariantCulture)
                    + " (" + location + "): " + match.Snippet);
            }
            Console.Out.WriteLine("Найдено совпадений: " + matches.Count);
        }
        return 0;
    }

    private int ExportTextCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio export-text <archive.djvu> <out.txt> [--node <path>] [--pages 1-5] [--page-markers] [--overwrite] [--json]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string output = parsed.Positionals[1];
        if (File.Exists(output) && !CanOverwrite(parsed)) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }
        string fullOutput = Path.GetFullPath(output);
        if (ArchivePathSanitizer.AreSamePath(fullOutput, archive)) {
            Console.Error.WriteLine("Путь экспорта совпадает с исходным архивом: " + output);
            return 5;
        }
        try {
            IReadOnlyList<string> protectedPaths = GetProtectedOutputPaths(this._services.Inspector.Read(archive));
            if (protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(fullOutput, path))) {
                Console.Error.WriteLine("Путь экспорта совпадает с исходным архивом или его компонентом: " + output);
                return 5;
            }
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException) {
            Console.Error.WriteLine(exception.Message);
            return 5;
        }
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        BackupExistingFile(fullOutput);
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            var options = new TextExportOptions {
                NodePath = parsed.GetValue("--node"),
                PageIndices = ParsePageSelection(parsed.GetValue("--pages")),
                IncludePageHeaders = parsed.Has("--page-markers") || parsed.Has("--headers"),
            };
            TextExportResult result;
            using (var writer = new StreamWriter(temporary, append: false, new System.Text.UTF8Encoding(true))) {
                result = this._services.Text.Export(
                    archive,
                    writer,
                    options,
                    progress: CreateProgress());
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
                    pages = result.ExportedPageCount,
                    totalPages = result.PageCount,
                    characters = result.CharacterCount,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine(
                    "Экспортировано страниц: " + result.ExportedPageCount + " → " + output);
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

    private int ExportPdfCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio export-pdf <archive.djvu> <out.pdf> [--node <path>] [--pages 1-5] [--no-text] [--no-outline] [--compression lossless|jpeg] [--quality 1-100] [--rotate 0|90|180|270|document] [--use-page-rotation] [--ocr] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--ocr-replace] [--title ...] [--author ...] [--subject ...] [--keywords ...] [--creator ...] [--producer ...] [--overwrite]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string output = parsed.Positionals[1];
        if (File.Exists(output) && !CanOverwrite(parsed)) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }
        string fullOutput = Path.GetFullPath(output);
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        BackupExistingFile(fullOutput);
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            int count;
            using (FileStream stream = File.Create(temporary)) {
                count = this._services.PdfExporter.Export(
                    archive,
                    stream,
                    BuildPdfExportOptions(parsed),
                    cancellationToken: default,
                    progress: CreateProgress());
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

    private int ExportTiffCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio export-tiff <archive.djvu> <out.tif> [--node <path>] [--pages 1-5] [--overwrite] [--json]");
            return 2;
        }
        string archive = parsed.Positionals[0];
        string output = parsed.Positionals[1];
        if (File.Exists(output) && !CanOverwrite(parsed)) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + output);
            return 5;
        }
        string fullOutput = Path.GetFullPath(output);
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        BackupExistingFile(fullOutput);
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var cancellation = new ConsoleCancellation();
        try {
            int count;
            using (FileStream stream = File.Create(temporary)) {
                count = this._services.TiffExporter.Export(
                    archive,
                    stream,
                    parsed.GetValue("--node"),
                    ParsePageSelection(parsed.GetValue("--pages")),
                    cancellationToken: cancellation.Token,
                    progress: CreateProgress());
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

    private int RenameCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 3) {
            Console.Error.WriteLine("Использование: dvfolio rename <archive.djvu> <path> <new-name> [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        ArchiveEditResult result = this._services.Editor.Rename(
            parsed.Positionals[0],
            parsed.Positionals[1],
            parsed.Positionals[2],
            options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private int RotateCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio rotate <archive.djvu> <path> [--angle 0|90|180|270] [--clockwise|--counter-clockwise] [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        string? angleText = parsed.GetValue("--angle") ?? parsed.GetValue("--rotate");
        string? normalized = angleText?.Trim().ToLowerInvariant();
        bool counterClockwise = parsed.Has("--counter-clockwise");
        ArchiveEditResult result;
        if (normalized == null) {
            result = this._services.Editor.RotatePage(
                parsed.Positionals[0],
                parsed.Positionals[1],
                clockwise: !counterClockwise,
                options: options);
        } else if (normalized is "cw" or "clockwise" or "по-часовой") {
            result = this._services.Editor.RotatePage(
                parsed.Positionals[0],
                parsed.Positionals[1],
                clockwise: true,
                options: options);
        } else if (normalized is "ccw" or "counter-clockwise" or "counterclockwise" or "против-часовой") {
            result = this._services.Editor.RotatePage(
                parsed.Positionals[0],
                parsed.Positionals[1],
                clockwise: false,
                options: options);
        } else {
            if (!int.TryParse(normalized, NumberStyles.Integer, CultureInfo.InvariantCulture, out int degrees)
                || degrees % 90 != 0) {
                throw new ArgumentException(
                    "Некорректное значение --angle. Допустимо: 0, 90, 180, 270 (или кратные 90 со знаком).");
            }
            if (counterClockwise) {
                degrees = -degrees;
            }
            int clockwiseDegrees = ((degrees % 360) + 360) % 360;
            DjVuRotation rotation = clockwiseDegrees switch {
                90 => DjVuRotation.Rotate270,
                180 => DjVuRotation.Rotate180,
                270 => DjVuRotation.Rotate90,
                _ => DjVuRotation.None,
            };
            result = this._services.Editor.SetPageRotation(
                parsed.Positionals[0],
                parsed.Positionals[1],
                rotation,
                options);
        }
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private int TitleCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 3) {
            Console.Error.WriteLine("Использование: dvfolio title <archive.djvu> <path> <title> [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        ArchiveEditResult result = this._services.Editor.SetNodeTitle(
            parsed.Positionals[0],
            parsed.Positionals[1],
            parsed.Positionals[2],
            options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private int MoveCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 3) {
            Console.Error.WriteLine("Использование: dvfolio move <archive.djvu> <path> <destination-folder> [--before <path>|--after <path>] [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        string? before = parsed.GetValue("--before");
        string? after = parsed.GetValue("--after");
        ArchiveEditResult result = before != null || after != null
            ? this._services.Editor.MoveRelative(
                parsed.Positionals[0],
                parsed.Positionals[1],
                parsed.Positionals[2],
                before,
                after,
                options)
            : this._services.Editor.Move(
                parsed.Positionals[0],
                parsed.Positionals[1],
                parsed.Positionals[2],
                options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private int RemoveCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 2) {
            Console.Error.WriteLine("Использование: dvfolio rm <archive.djvu> <path> [--keep-pages] [--json]");
            return 2;
        }
        ArchiveCreationOptions options = BuildCreationOptions(parsed);
        BackupExistingFile(parsed.Positionals[0]);
        ArchiveEditResult result = this._services.Editor.Remove(
            parsed.Positionals[0],
            parsed.Positionals[1],
            parsed.Has("--keep-pages"),
            options);
        PrintEditResult(result, parsed.Has("--json"));
        return 0;
    }

    private ArchiveCreationOptions BuildCreationOptions(ParsedArguments parsed) {
        CompressionProfile profile = this._services.ProfileStore.Get(parsed.GetValue("--profile") ?? "auto");
        int dpi = 0;
        string? dpiText = parsed.GetValue("--dpi");
        if (!string.IsNullOrWhiteSpace(dpiText) && !int.TryParse(dpiText, out dpi)) {
            throw new ArgumentException("Некорректное значение --dpi: " + dpiText);
        }
        return new ArchiveCreationOptions {
            AllowOverwrite = parsed.Has("--overwrite") || parsed.Has("--yes"),
            TempDirectory = GetTempRoot(parsed),
            MergePolicy = ParseMergePolicy(parsed),
            MaxDegreeOfParallelism = ParseJobs(parsed),
            NoReencode = parsed.Has("--no-reencode"),
            SortOrder = ParseSortOrder(parsed),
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

    private void PrintEditResult(ArchiveEditResult result, bool json) {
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

    private int ScanCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string backend = parsed.GetValue("--backend") ?? (OperatingSystem.IsWindows() ? "twain-aux" : "twainx");
        ScannerBackend backendKind;
        if (string.Equals(backend, "twainx", StringComparison.OrdinalIgnoreCase)) {
            backendKind = ScannerBackend.TwainX;
        } else if (string.Equals(backend, "twain-aux", StringComparison.OrdinalIgnoreCase)) {
#if WINDOWS
            backendKind = ScannerBackend.TwainAux;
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
        IScannerProvider provider = this._services.ScannerProviderFactory.Create(new ScannerProviderOptions {
            Backend = backendKind,
            DsmPath = parsed.GetValue("--dsm"),
            HostPath = parsed.GetValue("--host"),
        });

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
        if (!string.IsNullOrWhiteSpace(output) && File.Exists(output) && !CanOverwrite(parsed)) {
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

        ScanPageSize pageSize = ScanPageSize.Auto;
        string? pageSizeText = parsed.GetValue("--page-size");
        if (!string.IsNullOrWhiteSpace(pageSizeText)
            && !ScannerCapabilityNormalizer.TryParsePageSize(pageSizeText, out pageSize)) {
            Console.Error.WriteLine("Некорректное значение --page-size: " + pageSizeText);
            return 2;
        }
        double? brightness = null;
        string? brightnessText = parsed.GetValue("--brightness");
        if (!string.IsNullOrWhiteSpace(brightnessText)) {
            if (!double.TryParse(brightnessText, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || double.IsNaN(value)
                || double.IsInfinity(value)) {
                Console.Error.WriteLine("Некорректное значение --brightness: " + brightnessText);
                return 2;
            }
            brightness = value;
        }
        double? contrast = null;
        string? contrastText = parsed.GetValue("--contrast");
        if (!string.IsNullOrWhiteSpace(contrastText)) {
            if (!double.TryParse(contrastText, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                || double.IsNaN(value)
                || double.IsInfinity(value)) {
                Console.Error.WriteLine("Некорректное значение --contrast: " + contrastText);
                return 2;
            }
            contrast = value;
        }

        var settings = new ScanSettings {
            Dpi = dpi,
            PixelType = pixelType,
            ShowUi = parsed.Has("--show-ui"),
            Duplex = parsed.Has("--duplex"),
            UseAdf = !parsed.Has("--flatbed"),
            MaxPages = maxPages,
            PageSize = pageSize,
            Brightness = brightness,
            Contrast = contrast,
        };
        ScannerDevice scanner = new(sourceIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), "");
        ArchiveCreationOptions creationOptions = BuildCreationOptions(parsed);
        string tempRoot = creationOptions.TempDirectory ?? Path.GetTempPath();
        string tempDirectory = Path.Combine(
            tempRoot,
            "dvfolio-scan-" + Guid.NewGuid().ToString("N"));
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancelHandler = (_, eventArgs) => {
            eventArgs.Cancel = true;
            cancellation.Cancel();
            Console.Error.WriteLine("Остановка сканирования...");
        };
        Console.CancelKeyPress += cancelHandler;
        try {
            ScanAcquisitionResult acquisition = this._services.ScanAcquisition.CaptureAsync(
                    provider,
                    scanner,
                    settings,
                    tempDirectory,
                    cancellation.Token,
                    CreateProgress())
                .GetAwaiter()
                .GetResult();
            if (acquisition.Files.Count == 0) {
                if (acquisition.Error != null) {
                    Console.Error.WriteLine(acquisition.Error.Message);
                } else {
                    Console.Error.WriteLine("Сканер не вернул ни одной страницы.");
                }
                return acquisition.IsCanceled ? 4 : 5;
            }
            if (acquisition.IsCanceled) {
                Console.Error.WriteLine(
                    "Сканирование отменено; получено страниц: "
                    + acquisition.Files.Count.ToString(CultureInfo.InvariantCulture) + ".");
            } else if (acquisition.Error != null) {
                Console.Error.WriteLine(
                    "Сканирование прервано; получено страниц: "
                    + acquisition.Files.Count.ToString(CultureInfo.InvariantCulture)
                    + ": " + acquisition.Error.Message);
            }
            int exitCode = acquisition.Error != null ? 5 : acquisition.IsCanceled ? 4 : 0;
            CancellationToken importToken = acquisition.IsCanceled ? CancellationToken.None : cancellation.Token;
            if (!string.IsNullOrWhiteSpace(addTo)) {
                BackupExistingFile(addTo!);
                ArchiveEditResult edit = this._services.Editor.AddPages(
                    addTo!,
                    acquisition.Files.Select(file => file.Path).ToList(),
                    parsed.GetValue("--at"),
                    options: creationOptions,
                    cancellationToken: importToken,
                    progress: CreateProgress());
                PrintEditResult(edit, parsed.Has("--json"));
                return exitCode;
            }

            var request = new ImportRequest {
                IncludeRootFolder = false,
                PreserveHierarchy = false,
                Recursive = false,
            };
            foreach (ScannedFile file in acquisition.Files) {
                request.Sources.Add(file.Path);
            }
            ImportPlan plan = ImportPlanner.Create(request);
            BackupExistingFile(output!);
            ArchiveCreationResult result = this._services.Creator.Create(
                plan,
                output!,
                creationOptions,
                cancellationToken: importToken,
                progress: CreateProgress());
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
            return exitCode;
        } finally {
            Console.CancelKeyPress -= cancelHandler;
            try {
                if (Directory.Exists(tempDirectory)) {
                    Directory.Delete(tempDirectory, recursive: true);
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    private int Extract(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio extract <archive.djvu> --out <dir> [--format djvu|tiff|png|jpeg|bmp|webp] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--keep-extension] [--multipage] [--sidecar] [--overwrite] [--dry-run] [--json]");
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
        bool multipage = parsed.Has("--multipage");
        if (multipage && format != ArchiveExtractionFormat.TiffImage) {
            throw new ArgumentException("Опция --multipage поддерживается только для формата TIFF.");
        }

        ArchiveInfo info = this._services.Inspector.Read(parsed.Positionals[0]);
        string? multipageOutput = multipage
            ? ResolveMultipageOutputPath(parsed.GetValue("--out"), info.Path)
            : null;
        string destinationRoot = multipage
            ? Path.GetDirectoryName(multipageOutput!) ?? Directory.GetCurrentDirectory()
            : parsed.GetValue("--out") ?? Directory.GetCurrentDirectory();
        if (string.IsNullOrEmpty(destinationRoot)) {
            destinationRoot = Directory.GetCurrentDirectory();
        }
        var request = new ExtractionRequest {
            Tree = info.Tree,
            DestinationRoot = destinationRoot,
            SourceArchivePath = info.Path,
            NodePath = parsed.GetValue("--node"),
            RestoreOriginalPaths = !parsed.Has("--no-restore-paths"),
            StripRoot = parsed.Has("--strip-root"),
            Flat = parsed.Has("--flat"),
            FileNamePattern = parsed.GetValue("--pattern"),
            OutputExtension = extension,
            KeepExtension = parsed.Has("--keep-extension"),
        };
        request.PageIndices = ParsePageSelection(parsed.GetValue("--pages"));

        ExtractionPlan plan = ExtractionPlanner.Create(request);
        IReadOnlyList<string> protectedPaths = GetProtectedOutputPaths(info);
        EnsureSafeExtractionOutputs(plan, multipageOutput, protectedPaths);
        string? sidecarPath = parsed.Has("--sidecar")
            ? GetSidecarPath(destinationRoot, info.Path)
            : null;
        if (sidecarPath != null) {
            ValidateSidecarPath(sidecarPath, info.Path, plan, singleOutputPath: multipageOutput, protectedPaths);
        }
        if (sidecarPath != null && Directory.Exists(sidecarPath)) {
            throw new InvalidOperationException(
                "The sidecar output path is an existing directory: " + sidecarPath);
        }
        if (parsed.Has("--dry-run")) {
            Console.Out.WriteLine("План извлечения (файлы не создаются):");
            if (multipage) {
                Console.Out.WriteLine(
                    "  multipage: " + multipageOutput
                    + "  (страниц: " + plan.Items.Count.ToString(CultureInfo.InvariantCulture) + ")");
            } else {
                foreach (ExtractionItem item in plan.Items) {
                    Console.Out.WriteLine("  #" + (item.Page.PageIndex + 1) + "  " + item.RelativeOutputPath);
                }
            }
            if (sidecarPath != null) {
                Console.Out.WriteLine("  sidecar: " + sidecarPath);
            }
            foreach (string warning in plan.Warnings) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
            return 0;
        }

        if (multipage) {
            return ExtractMultipage(parsed, info, plan, multipageOutput!, destinationRoot, sidecarPath);
        }

        if (!CanOverwrite(parsed)) {
            string? existing = plan.Items
                .Select(item => item.FullOutputPath)
                .FirstOrDefault(File.Exists)
                ?? (sidecarPath != null && File.Exists(sidecarPath) ? sidecarPath : null);
            if (existing != null) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + existing);
                return 5;
            }
        }

        var outputPaths = plan.Items.Select(item => item.FullOutputPath).ToList();
        if (sidecarPath != null) {
            outputPaths.Add(sidecarPath);
        }
        var transaction = ExtractionOutputTransaction.Capture(outputPaths);
        if (BackupEnabled) {
            foreach (string existing in outputPaths) {
                BackupExistingFile(existing);
            }
        }
        ArchiveExtractionResult result;
        using var cancellation = new ConsoleCancellation();
        try {
            result = this._services.Extractor.Extract(
                info,
                plan,
                format,
                DjVuEnvironment.CreateEncoderOptions(),
                cancellationToken: cancellation.Token,
                progress: CreateProgress());
            if (sidecarPath != null) {
                WriteSidecar(info, plan, sidecarPath);
            }
        } catch {
            transaction.Rollback();
            throw;
        } finally {
            transaction.Dispose();
        }
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = info.Path,
                files = result.FileCount,
                destination = plan.DestinationRoot,
                sidecar = sidecarPath,
                warnings = plan.Warnings.Concat(result.Warnings).ToArray(),
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Извлечено файлов: " + result.FileCount);
            Console.Out.WriteLine("Каталог: " + plan.DestinationRoot);
            if (sidecarPath != null) {
                Console.Out.WriteLine("Sidecar: " + sidecarPath);
            }
            foreach (string warning in plan.Warnings.Concat(result.Warnings)) {
                Console.Out.WriteLine("Предупреждение: " + warning);
            }
        }
        return 0;
    }

    private int ExtractMultipage(
        ParsedArguments parsed,
        ArchiveInfo info,
        ExtractionPlan plan,
        string outputPath,
        string destinationRoot,
        string? sidecarPath) {

        IReadOnlyList<string> protectedPaths = GetProtectedOutputPaths(info);
        if (protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(outputPath, path))) {
            throw new InvalidOperationException(
                "The multipage output path '" + outputPath + "' matches the source archive or one of its components. "
                + "Choose a different output path.");
        }
        if (sidecarPath != null) {
            ValidateSidecarPath(sidecarPath, info.Path, plan, outputPath, protectedPaths);
            if (Directory.Exists(sidecarPath)) {
                throw new InvalidOperationException(
                    "The sidecar output path is an existing directory: " + sidecarPath);
            }
        }
        if (File.Exists(outputPath) && !CanOverwrite(parsed)) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + outputPath);
            return 5;
        }
        if (sidecarPath != null && File.Exists(sidecarPath) && !CanOverwrite(parsed)) {
            Console.Error.WriteLine("Файл уже существует. Укажите --overwrite: " + sidecarPath);
            return 5;
        }
        Directory.CreateDirectory(destinationRoot);
        var outputPaths = new List<string> { outputPath };
        if (sidecarPath != null) {
            outputPaths.Add(sidecarPath);
        }
        var transaction = ExtractionOutputTransaction.Capture(outputPaths);
        BackupExistingFile(outputPath);
        if (sidecarPath != null) {
            BackupExistingFile(sidecarPath);
        }
        string temporary = outputPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        string? sidecarTemporary = null;
        using var cancellation = new ConsoleCancellation();
        try {
            int count;
            using (FileStream stream = File.Create(temporary)) {
                count = this._services.TiffExporter.Export(
                    info.Path,
                    stream,
                    nodePath: null,
                    pageIndices: plan.Items.Select(item => item.Page.PageIndex).ToArray(),
                    cancellationToken: cancellation.Token,
                    progress: CreateProgress());
            }
            if (sidecarPath != null) {
                string? sidecarDirectory = Path.GetDirectoryName(Path.GetFullPath(sidecarPath));
                if (!string.IsNullOrEmpty(sidecarDirectory)) {
                    Directory.CreateDirectory(sidecarDirectory);
                }
                sidecarTemporary = sidecarPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(sidecarTemporary, SerializeSidecar(info, plan, outputPath));
            }
            CommitReplacement(temporary, outputPath);
            if (sidecarPath != null && sidecarTemporary != null) {
                CommitReplacement(sidecarTemporary, sidecarPath);
                sidecarTemporary = null;
            }
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    archive = info.Path,
                    output = outputPath,
                    pages = count,
                    sidecar = sidecarPath,
                    warnings = plan.Warnings,
                }, JsonOptions));
            } else {
                Console.Out.WriteLine(
                    "Экспортировано страниц: " + count.ToString(CultureInfo.InvariantCulture)
                    + " → " + outputPath);
                if (sidecarPath != null) {
                    Console.Out.WriteLine("Sidecar: " + sidecarPath);
                }
                foreach (string warning in plan.Warnings) {
                    Console.Out.WriteLine("Предупреждение: " + warning);
                }
            }
        } catch {
            TryDeleteFile(temporary);
            if (sidecarTemporary != null) {
                TryDeleteFile(sidecarTemporary);
            }
            transaction.Rollback();
            throw;
        } finally {
            transaction.Dispose();
        }
        return 0;
    }

    private IReadOnlyList<string> GetProtectedOutputPaths(ArchiveInfo info) {
        var result = new List<string> { Path.GetFullPath(info.Path) };
        result.AddRange(
            DocumentAccess.GetIndirectDependencyPaths(info.Path).Select(Path.GetFullPath));
        return result
            .Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase
                : StringComparer.Ordinal)
            .ToArray();
    }

    private void EnsureSafeExtractionOutputs(
        ExtractionPlan plan,
        string? multipageOutput,
        IReadOnlyList<string> protectedPaths) {

        foreach (ExtractionItem item in plan.Items) {
            if (protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(item.FullOutputPath, path))) {
                throw new InvalidOperationException(
                    "The extraction output path '" + item.FullOutputPath
                    + "' matches the source archive or one of its components.");
            }
        }
        if (multipageOutput != null
            && protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(multipageOutput, path))) {
            throw new InvalidOperationException(
                "The multipage output path '" + multipageOutput
                + "' matches the source archive or one of its components.");
        }
    }

    private void ValidateSidecarPath(
        string sidecarPath,
        string archivePath,
        ExtractionPlan plan,
        string? singleOutputPath,
        IReadOnlyList<string> protectedPaths) {

        if (protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(sidecarPath, path))) {
            throw new InvalidOperationException(
                "The sidecar output path '" + sidecarPath + "' matches the source archive or its component.");
        }
        if (singleOutputPath != null
            && ArchivePathSanitizer.AreSamePath(sidecarPath, singleOutputPath)) {
            throw new InvalidOperationException(
                "The sidecar output path '" + sidecarPath + "' matches the extraction output.");
        }
        foreach (ExtractionItem item in plan.Items) {
            if (ArchivePathSanitizer.AreSamePath(sidecarPath, item.FullOutputPath)) {
                throw new InvalidOperationException(
                    "The sidecar output path '" + sidecarPath
                    + "' matches an extracted file: " + item.RelativeOutputPath);
            }
        }
    }

    private sealed class ExtractionOutputTransaction : IDisposable {

        private readonly List<(string Path, string? Backup, bool Existed)> items;

        private ExtractionOutputTransaction(List<(string Path, string? Backup, bool Existed)> items) {
            this.items = items;
        }

        public static ExtractionOutputTransaction Capture(IEnumerable<string> paths) {
            var items = new List<(string Path, string? Backup, bool Existed)>();
            try {
                StringComparer comparer = OperatingSystem.IsWindows()
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                foreach (string path in paths.Distinct(comparer)) {
                    string fullPath = Path.GetFullPath(path);
                    if (Directory.Exists(fullPath)) {
                        throw new InvalidOperationException(
                            "The output path is an existing directory: " + fullPath);
                    }
                    if (File.Exists(fullPath)) {
                        string backup = fullPath + "." + Guid.NewGuid().ToString("N") + ".rollback";
                        File.Copy(fullPath, backup, overwrite: false);
                        items.Add((fullPath, backup, true));
                    } else {
                        items.Add((fullPath, null, false));
                    }
                }
            } catch {
                foreach ((string _, string? backup, bool _) in items) {
                    if (backup != null) {
                        TryDeleteFile(backup);
                    }
                }
                throw;
            }
            return new ExtractionOutputTransaction(items);
        }

        public void Rollback() {
            foreach ((string path, string? backup, bool existed) in this.items) {
                try {
                    if (existed && backup != null && File.Exists(backup)) {
                        File.Copy(backup, path, overwrite: true);
                    } else if (!existed && File.Exists(path)) {
                        File.Delete(path);
                    }
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
            }
        }

        public void Dispose() {
            foreach ((string _, string? backup, bool _) in this.items) {
                if (backup != null) {
                    TryDeleteFile(backup);
                }
            }
        }
    }

    private void CommitReplacement(string temporary, string destination) {
        if (File.Exists(destination)) {
            File.Replace(temporary, destination, null);
        } else {
            File.Move(temporary, destination);
        }
    }

    private static void TryDeleteFile(string path) {
        try {
            File.Delete(path);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private string ResolveMultipageOutputPath(string? value, string archivePath) {
        string defaultName = Path.GetFileNameWithoutExtension(archivePath) + ".tif";
        if (string.IsNullOrWhiteSpace(value)) {
            return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), defaultName));
        }
        string fullPath = Path.GetFullPath(value!);
        if (Directory.Exists(fullPath)
            || value!.EndsWith("/", StringComparison.Ordinal)
            || value.EndsWith("\\", StringComparison.Ordinal)
            || string.IsNullOrEmpty(Path.GetExtension(fullPath))) {
            return Path.Combine(fullPath, defaultName);
        }
        return fullPath;
    }

    private string GetSidecarPath(string destinationRoot, string archivePath) {
        return Path.Combine(
            Path.GetFullPath(destinationRoot),
            Path.GetFileNameWithoutExtension(archivePath) + ".sidecar.json");
    }

    private string SerializeSidecar(
        ArchiveInfo info,
        ExtractionPlan plan,
        string? singleOutput = null) {

        var payload = new {
            product = ProductName,
            archive = info.Path,
            output = singleOutput,
            metadata = info.Metadata,
            hasManifest = info.HasManifest,
            indirect = info.IsIndirect,
            tree = ArchiveManifestSerializer.ToManifest(info.Tree),
            pages = plan.Items.Select(item => new {
                page = item.Page.PageIndex + 1,
                sourcePath = item.Page.OriginalPath,
                relativePath = singleOutput == null ? item.RelativeOutputPath : null,
                fullPath = singleOutput ?? item.FullOutputPath,
            }).ToArray(),
        };
        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    private void WriteSidecar(
        ArchiveInfo info,
        ExtractionPlan plan,
        string sidecarPath,
        string? singleOutput = null) {

        string? directory = Path.GetDirectoryName(Path.GetFullPath(sidecarPath));
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = sidecarPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temporary, SerializeSidecar(info, plan, singleOutput));
            CommitReplacement(temporary, sidecarPath);
        } catch {
            TryDeleteFile(temporary);
            throw;
        }
    }

    private int PlanExtract(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio plan extract <archive.djvu> [--out <dir>] [--format djvu|tiff|png|jpeg|bmp|webp] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--keep-extension] [--multipage] [--sidecar] [--json]");
            return 2;
        }

        bool multipage = parsed.Has("--multipage");
        string? formatValue = parsed.GetValue("--format");
        if (multipage && !string.IsNullOrWhiteSpace(formatValue)) {
            string normalizedFormat = formatValue!.Trim().TrimStart('.').ToLowerInvariant();
            if (normalizedFormat is not ("tif" or "tiff")) {
                throw new ArgumentException("Опция --multipage поддерживается только для формата TIFF.");
            }
        }

        ArchiveInfo info = this._services.Inspector.Read(parsed.Positionals[0]);
        string? multipageOutput = multipage
            ? ResolveMultipageOutputPath(parsed.GetValue("--out"), info.Path)
            : null;
        IReadOnlyList<string> protectedPaths = GetProtectedOutputPaths(info);
        if (multipageOutput != null
            && protectedPaths.Any(path => ArchivePathSanitizer.AreSamePath(multipageOutput, path))) {
            throw new InvalidOperationException(
                "The multipage output path '" + multipageOutput + "' matches the source archive or one of its components. "
                + "Choose a different output path.");
        }
        string destinationRoot = multipage
            ? Path.GetDirectoryName(multipageOutput!) ?? Directory.GetCurrentDirectory()
            : parsed.GetValue("--out") ?? Directory.GetCurrentDirectory();
        if (string.IsNullOrEmpty(destinationRoot)) {
            destinationRoot = Directory.GetCurrentDirectory();
        }
        var request = new ExtractionRequest {
            Tree = info.Tree,
            DestinationRoot = destinationRoot,
            SourceArchivePath = info.Path,
            NodePath = parsed.GetValue("--node"),
            RestoreOriginalPaths = !parsed.Has("--no-restore-paths"),
            StripRoot = parsed.Has("--strip-root"),
            Flat = parsed.Has("--flat"),
            FileNamePattern = parsed.GetValue("--pattern"),
            OutputExtension = ParseOutputExtension(
                string.IsNullOrWhiteSpace(formatValue) ? "tiff" : formatValue),
            KeepExtension = parsed.Has("--keep-extension"),
        };
        request.PageIndices = ParsePageSelection(parsed.GetValue("--pages"));

        ExtractionPlan plan = ExtractionPlanner.Create(request);
        EnsureSafeExtractionOutputs(plan, multipageOutput, protectedPaths);
        string? sidecarPath = parsed.Has("--sidecar")
            ? GetSidecarPath(destinationRoot, info.Path)
            : null;
        if (sidecarPath != null) {
            ValidateSidecarPath(sidecarPath, info.Path, plan, multipageOutput, protectedPaths);
            if (Directory.Exists(sidecarPath)) {
                throw new InvalidOperationException(
                    "The sidecar output path is an existing directory: " + sidecarPath);
            }
        }
        if (parsed.Has("--json")) {
            if (multipage) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    archive = info.Path,
                    destination = Path.GetFullPath(destinationRoot),
                    multipage = true,
                    output = multipageOutput,
                    pages = plan.Items.Select(item => item.Page.PageIndex + 1),
                    sidecar = sidecarPath,
                    warnings = plan.Warnings,
                }, JsonOptions));
                return 0;
            }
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
                sidecar = sidecarPath,
                warnings = plan.Warnings,
            }, JsonOptions));
            return 0;
        }

        Console.Out.WriteLine("План извлечения (файлы не создаются):");
        if (multipage) {
            Console.Out.WriteLine(
                "  multipage: " + multipageOutput
                + "  (страниц: " + plan.Items.Count.ToString(CultureInfo.InvariantCulture) + ")");
        } else {
            foreach (ExtractionItem item in plan.Items) {
                Console.Out.WriteLine(
                    "  #" + (item.Page.PageIndex + 1) + "  " + item.RelativeOutputPath);
            }
            foreach (string directory in plan.Directories) {
                Console.Out.WriteLine("  [dir] " + directory);
            }
        }
        if (sidecarPath != null) {
            Console.Out.WriteLine("  sidecar: " + sidecarPath);
        }
        foreach (string warning in plan.Warnings) {
            Console.Out.WriteLine("Предупреждение: " + warning);
        }
        return 0;
    }

    private IReadOnlyList<int>? ParsePageSelection(string? value) {
        return PageSelectionParser.Parse(value);
    }

    private string? ParseOutputExtension(string? format) {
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

    private int Create(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string? pdf = parsed.GetValue("--pdf");
        if (parsed.Positionals.Count < (pdf == null ? 2 : 1)) {
            Console.Error.WriteLine(
                "Использование: dvfolio create <out.djvu|out-dir> <sources...> "
                + "[--mode one|per-file|mirror|per-folder] [--profile auto] [--dpi N] "
                + "[--no-root] [--no-recursive] [--flat] [--sort name|date|size] "
                + "[--no-reencode] [--overwrite] [--json]");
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
            if (File.Exists(outputPath) && !CanOverwrite(parsed)) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + outputPath);
                return 5;
            }
            PdfRenderOptions renderOptions = BuildPdfRenderOptions(parsed);
            ArchiveCreationOptions creationOptions = BuildCreationOptions(parsed);
            BackupExistingFile(outputPath);
            ArchiveCreationResult pdfResult = this._services.Pdf.CreateArchive(
                pdf,
                outputPath,
                renderOptions,
                creationOptions);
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
            if (File.Exists(outputPath) && !CanOverwrite(parsed)) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + outputPath);
                return 5;
            }
            ImportRequest request = BuildImportRequest(parsed, mode, parsed.Positionals.Skip(1));
            ImportPlan plan = ImportPlanner.Create(request);
            ArchiveCreationOptions creationOptions = BuildCreationOptions(parsed);
            BackupExistingFile(outputPath);
            ArchiveCreationResult result = this._services.Creator.Create(
                plan,
                outputPath,
                creationOptions,
                progress: CreateProgress());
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
        string[] batchOutputs = batch.Documents
            .Select(document => batch.ResolveOutputPath(outputPath, document))
            .ToArray();
        if (!CanOverwrite(parsed)) {
            string? existing = batchOutputs.FirstOrDefault(File.Exists);
            if (existing != null) {
                Console.Error.WriteLine("Файл уже существует. Укажите --overwrite для замены: " + existing);
                return 5;
            }
        }
        ArchiveCreationOptions batchOptions = BuildCreationOptions(parsed);
        if (BackupEnabled) {
            foreach (string existing in batchOutputs.Where(File.Exists)) {
                BackupExistingFile(existing);
            }
        }
        ArchiveBatchCreationResult batchResult = this._services.Creator.CreateBatch(
            batch,
            outputPath,
            batchOptions,
            progress: CreateProgress());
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

    private int Tree(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            Console.Error.WriteLine("Использование: dvfolio tree <archive.djvu> [--json]");
            return 2;
        }

        ArchiveInfo info = this._services.Inspector.Read(parsed.Positionals[0]);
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

    private int PrintCommand(string[] args) {
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal)) {
            PrintPrintUsage();
            return 2;
        }
        string action = args[0].ToLowerInvariant();
        string[] rest = args.Skip(1).ToArray();
        return action switch {
            "convert" => PrintConvertCommand(rest),
            "watch" => PrintWatchCommand(rest),
            "printer" => PrintPrinterCommand(rest),
            "pages" => PrintPagesCommand(rest),
            _ => UnknownPrintAction(action),
        };
    }

    private int UnknownPrintAction(string action) {
        Console.Error.WriteLine("Неизвестное действие print: " + action);
        PrintPrintUsage();
        return 2;
    }

    private void PrintPrintUsage() {
        Console.Error.WriteLine(
            "Использование: dvfolio print convert <file.pdf> (--output <dir|file.djvu> | --archive <archive.djvu> [--at <folder>]) [--dpi N] [--ocr] [--profile auto] [--overwrite] [--json]\n"
            + "             dvfolio print watch (--output <dir> | --archive <archive.djvu> [--at <folder>]) [--inbox <dir>] [--dpi N] [--ocr] [--profile auto] [--keep-source] [--once] [--json]\n"
            + "             dvfolio print printer status|install|uninstall [--name \"SARAFF DjVuFolio\"] [--inbox <dir>] [--json]\n"
            + "             dvfolio print pages <archive.djvu> [--node <path>] [--pages 1-5,8] [--printer <name>] [--paper A4] [--orientation auto|portrait|landscape] [--pages-per-sheet 1|2|4|6|9] [--copies N] [--keep-pdf <file>] [--json]\n"
            + "             dvfolio print pages --list-printers [--paper-for <printer>] [--json]");
    }

    private int PrintPagesCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        bool json = parsed.Has("--json");
        if (parsed.Has("--list-printers")) {
            IArchivePrintService service = this._services.ArchivePrintService;
            string? paperFor = parsed.GetValue("--paper-for");
            if (!string.IsNullOrWhiteSpace(paperFor)) {
                IReadOnlyList<PaperFormat> formats = service.ListPaperFormats(paperFor!.Trim());
                if (json) {
                    Console.Out.WriteLine(JsonSerializer.Serialize(new {
                        product = ProductName,
                        printer = paperFor!.Trim(),
                        papers = formats.Select(format => new {
                            id = format.Id,
                            name = format.Name,
                            widthMm = format.WidthMm,
                            heightMm = format.HeightMm,
                        }).ToArray(),
                    }, JsonOptions));
                } else {
                    foreach (PaperFormat format in formats) {
                        Console.Out.WriteLine(format.Id + "\t" + format.Name + "\t"
                            + PrintLayoutEngine.FormatSize(format.WidthMm, format.HeightMm));
                    }
                }
                return 0;
            }
            IReadOnlyList<PrinterInfo> printers = service.ListPrinters();
            PrinterInfo? defaultPrinter = service.GetDefaultPrinter();
            if (json) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    backend = service.Backend.Name,
                    defaultPrinter = defaultPrinter?.Name,
                    printers = printers.Select(printer => new {
                        name = printer.Name,
                        isDefault = printer.IsDefault
                            || (defaultPrinter != null
                                && string.Equals(printer.Name, defaultPrinter.Name, StringComparison.OrdinalIgnoreCase)),
                    }).ToArray(),
                }, JsonOptions));
            } else {
                foreach (PrinterInfo printer in printers) {
                    bool isDefault = defaultPrinter != null
                        && string.Equals(printer.Name, defaultPrinter.Name, StringComparison.OrdinalIgnoreCase);
                    Console.Out.WriteLine((isDefault ? "* " : "  ") + printer.Name);
                }
            }
            return 0;
        }
        if (parsed.Positionals.Count != 1) {
            PrintPrintUsage();
            return 2;
        }
        string archivePath = parsed.Positionals[0];
        string? node = parsed.GetValue("--node");
        bool hasPages = parsed.Has("--pages");
        IReadOnlyList<int>? pageIndices = hasPages ? ParsePageSelection(parsed.GetValue("--pages")) : null;
        if (!string.IsNullOrWhiteSpace(node) && hasPages) {
            throw new ArgumentException("Нельзя одновременно указывать --pages и --node.");
        }
        ArchiveInfo archive = this._services.Inspector.Read(archivePath);
        IReadOnlyList<int> resolved;
        if (!string.IsNullOrWhiteSpace(node)) {
            resolved = ArchivePageSelection.Resolve(
                archive.Tree,
                nodePaths: new[] { node!.Trim() });
        } else if (hasPages) {
            resolved = ArchivePageSelection.Resolve(
                archive.Tree,
                pageIndices: pageIndices);
        } else {
            resolved = ArchivePageSelection.Resolve(archive.Tree, allPages: true);
        }
        if (resolved.Count == 0) {
            throw new InvalidOperationException("Нет страниц для печати.");
        }
        string? printerName = parsed.GetValue("--printer")?.Trim();
        IArchivePrintService printService = this._services.ArchivePrintService;
        PaperFormat? paper = null;
        string? paperValue = parsed.GetValue("--paper");
        if (!string.IsNullOrWhiteSpace(paperValue)) {
            string requested = paperValue!.Trim();
            if (PaperFormats.TryFind(requested, out PaperFormat standard)) {
                paper = standard;
            } else {
                string lookupPrinter = !string.IsNullOrWhiteSpace(printerName)
                    ? printerName!
                    : printService.GetDefaultPrinter()?.Name ?? "";
                paper = string.IsNullOrWhiteSpace(lookupPrinter)
                    ? null
                    : printService.ListPaperFormats(lookupPrinter)
                        .FirstOrDefault(format => format.Matches(requested));
                if (paper == null) {
                    throw new ArgumentException("Формат бумаги не поддерживается: " + requested);
                }
            }
        }
        PrintOrientation orientation = (parsed.GetValue("--orientation") ?? "auto").Trim().ToLowerInvariant() switch {
            "auto" => PrintOrientation.Auto,
            "portrait" => PrintOrientation.Portrait,
            "landscape" => PrintOrientation.Landscape,
            string other => throw new ArgumentException(
                "Некорректная ориентация: " + other + " (ожидается auto, portrait или landscape)."),
        };
        int pagesPerSheet = 1;
        string? pagesPerSheetValue = parsed.GetValue("--pages-per-sheet");
        if (!string.IsNullOrWhiteSpace(pagesPerSheetValue)
            && (!int.TryParse(pagesPerSheetValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out pagesPerSheet)
                || !PrintLayoutOptions.IsSupportedPagesPerSheet(pagesPerSheet))) {
            throw new ArgumentException(
                "Некорректное значение --pages-per-sheet: " + pagesPerSheetValue + " (ожидается 1, 2, 4, 6 или 9).");
        }
        int copies = 1;
        string? copiesValue = parsed.GetValue("--copies");
        if (!string.IsNullOrWhiteSpace(copiesValue)
            && (!int.TryParse(copiesValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out copies)
                || copies < ArchivePrintService.MinCopies
                || copies > ArchivePrintService.MaxCopies)) {
            throw new ArgumentException(
                "Некорректное значение --copies: " + copiesValue + " (ожидается 1..99).");
        }
        using var cancellation = new ConsoleCancellation();
        ArchivePrintResult result = printService.Print(
            new ArchivePrintRequest {
                ArchivePath = archivePath,
                PageIndices = resolved,
                PrinterName = string.IsNullOrWhiteSpace(printerName) ? null : printerName,
                Paper = paper,
                Orientation = orientation,
                PagesPerSheet = pagesPerSheet,
                Copies = copies,
                KeepPdfPath = parsed.GetValue("--keep-pdf"),
            },
            cancellation.Token,
            CreateProgress());
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                archive = Path.GetFullPath(archivePath),
                printer = result.PrinterName,
                paper = result.Paper.Id,
                paperName = result.Paper.Name,
                orientation = result.Orientation.ToString().ToLowerInvariant(),
                pagesPerSheet = result.PagesPerSheet,
                copies,
                pages = result.PageCount,
                sheets = result.SheetCount,
                jobId = result.JobId,
                keptPdf = result.KeptPdfPath,
            }, JsonOptions));
        } else {
            Console.Out.WriteLine("Напечатано: " + result.PageCount.ToString(CultureInfo.InvariantCulture)
                + " стр. на " + result.SheetCount.ToString(CultureInfo.InvariantCulture)
                + " листах на принтере " + result.PrinterName);
            if (!string.IsNullOrWhiteSpace(result.JobId)) {
                Console.Out.WriteLine("Задание: " + result.JobId);
            }
            if (!string.IsNullOrWhiteSpace(result.KeptPdfPath)) {
                Console.Out.WriteLine("PDF: " + result.KeptPdfPath);
            }
        }
        return 0;
    }

    private PrintJobTarget BuildPrintTarget(ParsedArguments parsed, bool allowExplicitFile) {
        string? archive = parsed.GetValue("--archive");
        string? output = parsed.GetValue("--output");
        if (!string.IsNullOrWhiteSpace(archive) && !string.IsNullOrWhiteSpace(output)) {
            throw new ArgumentException("Укажите что-то одно: --archive <archive.djvu> или --output <dir|file.djvu>.");
        }
        if (!string.IsNullOrWhiteSpace(archive)) {
            return PrintJobTarget.ToArchive(archive!.Trim(), parsed.GetValue("--at"));
        }
        if (string.IsNullOrWhiteSpace(output)) {
            throw new ArgumentException("Укажите --archive <archive.djvu> [--at <folder>] или --output <dir|file.djvu>.");
        }
        string trimmed = output!.Trim();
        string extension = Path.GetExtension(trimmed);
        if (allowExplicitFile
            && (extension.Equals(".djvu", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".djv", StringComparison.OrdinalIgnoreCase))
            && !Directory.Exists(trimmed)) {
            return PrintJobTarget.ToFile(trimmed);
        }
        return PrintJobTarget.ToDirectory(trimmed);
    }

    private PrintJobProcessor BuildPrintProcessor(ParsedArguments parsed, PrintJobTarget target) {
        PdfRenderOptions renderOptions = BuildPdfRenderOptions(parsed);
        ArchiveCreationOptions creationOptions = BuildCreationOptions(parsed);
        return this._services.PrintProcessorFactory.Create(target, renderOptions, creationOptions);
    }

    private int PrintConvertCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Positionals.Count != 1) {
            PrintPrintUsage();
            return 2;
        }
        PrintJobTarget target = BuildPrintTarget(parsed, allowExplicitFile: true);
        PrintJobProcessor processor = BuildPrintProcessor(parsed, target);
        using var cancellation = new ConsoleCancellation();
        PrintJobOutcome outcome;
        try {
            outcome = processor.Process(parsed.Positionals[0], cancellation.Token, CreateProgress());
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is ArgumentException
            || exception is NotSupportedException
            || exception is InvalidOperationException) {
            outcome = new PrintJobOutcome(parsed.Positionals[0], null, 0, false, exception.Message);
        }
        if (!outcome.Success) {
            Console.Error.WriteLine("Ошибка печати: " + (outcome.Error ?? "неизвестная ошибка"));
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    source = outcome.SourcePath,
                    success = false,
                    error = outcome.Error,
                }, JsonOptions));
            }
            return 1;
        }
        if (parsed.Has("--json")) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                source = outcome.SourcePath,
                output = outcome.OutputPath,
                pages = outcome.PageCount,
                mode = target.Mode == PrintDeliveryMode.AddToArchive ? "add" : "create",
            }, JsonOptions));
        } else {
            Console.Out.WriteLine(
                (target.Mode == PrintDeliveryMode.AddToArchive ? "Добавлено в: " : "Создан: ")
                + outcome.OutputPath);
            Console.Out.WriteLine("Страниц: " + outcome.PageCount);
        }
        return 0;
    }

    private int PrintWatchCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        PrintJobTarget target = BuildPrintTarget(parsed, allowExplicitFile: false);
        PrintJobProcessor processor = BuildPrintProcessor(parsed, target);
        string inbox = PrintPaths.ResolveInboxDirectory(parsed.GetValue("--inbox"));
        bool json = parsed.Has("--json");
        bool once = parsed.Has("--once");
        using var cancellation = new ConsoleCancellation();
        if (once) {
            var worker = this._services.PrintInboxWorkerFactory.Create(new PrintInboxWorkerOptions {
                InboxDirectory = inbox,
                Processor = processor,
                KeepProcessedSource = parsed.Has("--keep-source"),
                StabilityDelay = TimeSpan.Zero,
            });
            IReadOnlyList<PrintJobOutcome> outcomes = worker.Sweep(cancellation.Token);
            if (json) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    inbox,
                    processed = outcomes.Count,
                    failed = outcomes.Count(outcome => !outcome.Success),
                    jobs = outcomes.Select(outcome => new {
                        source = outcome.SourcePath,
                        output = outcome.OutputPath,
                        pages = outcome.PageCount,
                        success = outcome.Success,
                        error = outcome.Error,
                    }).ToArray(),
                }, JsonOptions));
            } else if (outcomes.Count == 0) {
                Console.Out.WriteLine("Нет готовых заданий печати.");
            } else {
                foreach (PrintJobOutcome outcome in outcomes) {
                    WritePrintOutcome(outcome, target, jsonLine: false);
                }
            }
            return outcomes.Any(outcome => !outcome.Success) ? 1 : 0;
        }
        if (!json) {
            Console.Out.WriteLine("Приёмник печати запущен: " + inbox);
        }
        var watchWorker = this._services.PrintInboxWorkerFactory.Create(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = processor,
            KeepProcessedSource = parsed.Has("--keep-source"),
            JobCompleted = outcome => WritePrintOutcome(outcome, target, jsonLine: json),
            ErrorOccurred = exception => Console.Error.WriteLine(
                "Ошибка приёмника печати: " + exception.Message),
        });
        watchWorker.RunAsync(cancellation.Token).GetAwaiter().GetResult();
        return 0;
    }

    private void WritePrintOutcome(PrintJobOutcome outcome, PrintJobTarget target, bool jsonLine) {
        if (jsonLine) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                source = outcome.SourcePath,
                output = outcome.OutputPath,
                pages = outcome.PageCount,
                success = outcome.Success,
                error = outcome.Error,
            }, PrintEventJsonOptions));
            return;
        }
        if (outcome.Success) {
            Console.Out.WriteLine(
                (target.Mode == PrintDeliveryMode.AddToArchive ? "Добавлено в: " : "Создан: ")
                + outcome.OutputPath
                + " (" + outcome.PageCount.ToString(CultureInfo.InvariantCulture) + " стр.)");
            return;
        }
        Console.Error.WriteLine(
            "Ошибка печати"
            + (string.IsNullOrWhiteSpace(outcome.SourcePath) ? "" : " (" + outcome.SourcePath + ")")
            + ": " + (outcome.Error ?? "неизвестная ошибка"));
    }

    private int PrintPrinterCommand(string[] args) {
        string action = args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal)
            ? "status"
            : args[0].ToLowerInvariant();
        string[] rest = action == "status" && (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
            ? args
            : args.Skip(1).ToArray();
        if (action is not ("status" or "install" or "uninstall")) {
            Console.Error.WriteLine(
                "Использование: dvfolio print printer status|install|uninstall [--name \"SARAFF DjVuFolio\"] [--inbox <dir>] [--json]");
            return 2;
        }
        ParsedArguments parsed = ParsedArguments.Parse(rest);
        VirtualPrinterManager manager = this._services.PrinterManager;
        if (!manager.IsSupported) {
            Console.Error.WriteLine("Виртуальный принтер не поддерживается на этой платформе.");
            if (parsed.Has("--json")) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    platform = manager.Platform,
                    supported = false,
                }, JsonOptions));
            }
            return 3;
        }
        string printerName = parsed.GetValue("--name") ?? PrintPaths.DefaultPrinterName;
        string inbox = PrintPaths.ResolveInboxDirectory(parsed.GetValue("--inbox"));
        string? message = null;
        if (action == "install") {
            Directory.CreateDirectory(inbox);
            manager.Install(printerName, inbox);
            message = "Виртуальный принтер установлен.";
        } else if (action == "uninstall") {
            manager.Uninstall(printerName, inbox);
            message = "Виртуальный принтер удалён.";
        }
        VirtualPrinterStatus status = manager.GetStatus(printerName, inbox);
        return PrintVirtualPrinterStatus(manager, status, inbox, parsed.Has("--json"), message, action);
    }

    private int PrintVirtualPrinterStatus(
        VirtualPrinterManager manager,
        VirtualPrinterStatus status,
        string inbox,
        bool json,
        string? message,
        string action) {

        string? expectedPort = manager.GetPortName(inbox);
        bool portMatches = status.IsInstalled
            && PrintPaths.TryGetFullPath(status.PortName, out string actualPort)
            && PrintPaths.TryGetFullPath(expectedPort, out string expectedFullPort)
            && string.Equals(
                Path.TrimEndingDirectorySeparator(actualPort),
                Path.TrimEndingDirectorySeparator(expectedFullPort),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                platform = manager.Platform,
                supported = status.IsSupported,
                installed = status.IsInstalled,
                printer = status.PrinterName,
                port = status.PortName,
                driver = status.DriverName,
                inbox,
                portMatches,
                message = string.IsNullOrWhiteSpace(status.Message) ? message : status.Message,
            }, JsonOptions));
        } else {
            if (!string.IsNullOrEmpty(message)) {
                Console.Out.WriteLine(message);
            }
            Console.Out.WriteLine("Платформа: " + manager.Platform);
            Console.Out.WriteLine("Принтер: " + status.PrinterName + (status.IsInstalled ? " (установлен)" : " (не установлен)"));
            if (!string.IsNullOrWhiteSpace(status.PortName)) {
                Console.Out.WriteLine("Порт: " + status.PortName);
            }
            if (!string.IsNullOrWhiteSpace(status.DriverName)) {
                Console.Out.WriteLine("Драйвер: " + status.DriverName);
            }
            Console.Out.WriteLine("Папка входящих: " + inbox);
            if (status.IsInstalled && !portMatches && !string.IsNullOrWhiteSpace(expectedPort)) {
                Console.Out.WriteLine("Принтер указывает на другой порт; переустановите его для текущей папки: " + expectedPort);
            }
            if (!string.IsNullOrWhiteSpace(status.Message)) {
                Console.Out.WriteLine("Сообщение: " + status.Message);
            }
        }
        if (action == "uninstall") {
            return status.IsInstalled ? 1 : 0;
        }
        return action == "install" ? (status.IsInstalled ? 0 : 1) : 0;
    }

    private int Doctor() {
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
        this.PrintMountDoctor();
        this.PrintSystemPrintDoctor();
        return 0;
    }

    private void PrintSystemPrintDoctor() {
        IArchivePrintService service = this._services.ArchivePrintService;
        Console.Out.WriteLine();
        PrintStatus(
            "print",
            service.Backend.IsAvailable,
            service.Backend.Name + ": "
                + (string.IsNullOrWhiteSpace(service.Backend.AvailabilityDetail)
                    ? "недоступно"
                    : service.Backend.AvailabilityDetail!));
        if (service.Backend.IsAvailable) {
            try {
                IReadOnlyList<PrinterInfo> printers = service.ListPrinters();
                PrinterInfo? defaultPrinter = service.GetDefaultPrinter();
                Console.Out.WriteLine("Принтеров: " + printers.Count.ToString(CultureInfo.InvariantCulture));
                foreach (PrinterInfo printer in printers) {
                    bool isDefault = defaultPrinter != null
                        && string.Equals(printer.Name, defaultPrinter.Name, StringComparison.OrdinalIgnoreCase);
                    Console.Out.WriteLine("  " + (isDefault ? "* " : "  ") + printer.Name);
                }
                if (defaultPrinter != null) {
                    IReadOnlyList<PaperFormat> formats = service.ListPaperFormats(defaultPrinter.Name);
                    Console.Out.WriteLine("Форматы бумаги (" + defaultPrinter.Name + "): "
                        + string.Join(", ", formats.Select(format => format.Id)));
                }
            } catch (Exception exception) {
                Console.Out.WriteLine("  " + exception.Message);
            }
        }
        Console.Out.WriteLine("Каталог заданий печати: " + service.JobsRoot);
    }

    private void PrintMountDoctor() {
        MountAvailability availability = this._services.MountService.GetAvailability();
        Console.Out.WriteLine();
        PrintStatus(
            "mount/" + availability.DriverName,
            availability.IsSupported,
            string.IsNullOrWhiteSpace(availability.Detail) ? "недоступно" : availability.Detail!);
        if (!availability.IsSupported && !string.IsNullOrWhiteSpace(availability.InstallHint)) {
            Console.Out.WriteLine("  " + availability.InstallHint);
        }
        Console.Out.WriteLine("Кэш монтирования: " + MountSession.GetDefaultCacheDirectory());
    }

    private int IntegrateCommand(string[] args) {
        string action = args.Length == 0 ? "status" : args[0].ToLowerInvariant();
        if (action is not ("install" or "uninstall" or "status" or "open-default-apps")) {
            Console.Error.WriteLine(
                "Использование: dvfolio integrate install|uninstall|status|open-default-apps "
                + "[--app <path>] [--context-menu|--no-context-menu] [--assoc|--no-assoc] [--json]");
            return 2;
        }

        ShellIntegration integration = this._services.ShellIntegration;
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

    private int PrintIntegrationStatus(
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

    private ShellIntegrationOptions BuildIntegrationOptions(string? appPath, bool allowMissing) {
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

    private string? ResolveApplicationPath(string? explicitPath) {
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

    private string? FindApplicationIcon(string executablePath) {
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

    private int Profiles(string[] args) {
        string command = args.Length == 0 ? "list" : args[0].ToLowerInvariant();
        if (command == "list") {
            Console.Out.WriteLine("Профили сжатия (" + this._services.ProfileStore.FilePath + "):");
            foreach (CompressionProfile profile in this._services.ProfileStore.All) {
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
                CompressionProfile profile = this._services.ProfileStore.Get(args[1]);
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
                int count = this._services.ProfileStore.Import(args[1]);
                this._services.ProfileStore.Save();
                Console.Out.WriteLine("Импортировано профилей: "
                    + count.ToString(System.Globalization.CultureInfo.InvariantCulture));
            } else {
                string? directory = Path.GetDirectoryName(Path.GetFullPath(args[1]));
                if (!string.IsNullOrEmpty(directory)) {
                    Directory.CreateDirectory(directory);
                }
                this._services.ProfileStore.Export(args[1]);
                Console.Out.WriteLine("Экспортировано: " + args[1]);
            }
            return 0;
        }
        Console.Error.WriteLine("Использование: dvfolio profiles list|show <name>|import <file>|export <file>");
        return 2;
    }

    private int PrintVersion() {
        Console.Out.WriteLine(ProductName + " " + ProductVersion.Current);
        return 0;
    }

    private int PrintHelpAndReturn() {
        PrintHelp();
        return 0;
    }

    private int UnknownCommand(string command) {
        Console.Error.WriteLine("Неизвестная команда: " + command);
        PrintHelp();
        return 2;
    }

    private void PrintHelp() {
        Console.Out.WriteLine(ProductName + " — архиватор страниц DjVu");
        Console.Out.WriteLine();
        Console.Out.WriteLine("Использование:");
        Console.Out.WriteLine("  dvfolio plan create <sources...> [--mode one|per-file|mirror|per-folder] [--sort name|date|size] [--no-root] [--no-recursive] [--flat] [--no-reencode] [--json]");
        Console.Out.WriteLine("  dvfolio plan extract <archive.djvu> [--out <dir>] [--format djvu|tiff|png|jpeg|bmp|webp] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--keep-extension] [--multipage] [--sidecar] [--json]");
        Console.Out.WriteLine("  dvfolio create <out.djvu|out-dir> <sources...> [--mode one|per-file|mirror|per-folder] [--profile auto] [--dpi N] [--no-root] [--no-recursive] [--flat] [--sort name|date|size] [--no-reencode] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio create <out.djvu> --pdf <input.pdf> [--pages 1-5,8] [--dpi N] [--password ...] [--no-pdf-text] [--no-pdf-metadata] [--ocr] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--ocr-replace] [--profile auto] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio info <archive.djvu> [--json]");
        Console.Out.WriteLine("  dvfolio test <archive.djvu> [--json]");
        Console.Out.WriteLine("  dvfolio tree <archive.djvu> [--json]");
        Console.Out.WriteLine("  dvfolio extract <archive.djvu> --out <dir> [--format djvu|tiff|png|jpeg|bmp|webp] [--node <path>] [--pages 1-5,8] [--strip-root] [--flat] [--keep-extension] [--multipage] [--sidecar] [--overwrite] [--dry-run] [--json]");
        Console.Out.WriteLine("  dvfolio export-pdf <archive.djvu> <out.pdf> [--node <path>] [--pages 1-5] [--no-text] [--no-outline] [--compression lossless|jpeg] [--quality 1-100] [--rotate 0|90|180|270|document] [--use-page-rotation] [--ocr] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--ocr-replace] [--title ...] [--author ...] [--subject ...] [--keywords ...] [--creator ...] [--producer ...] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio export-tiff <archive.djvu> <out.tif> [--node <path>] [--pages 1-5] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio ocr <archive.djvu> [--node <path>] [--pages 1-5] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--no-replace] [--json]");
        Console.Out.WriteLine("  dvfolio languages [list|add <file.traineddata>|remove <code>] [--tessdata <dir>] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio search <archive.djvu> <query> [--node <path>] [--pages 1-5] [--case-sensitive] [--whole-word] [--max N] [--json]");
        Console.Out.WriteLine("  dvfolio export-text <archive.djvu> <out.txt> [--node <path>] [--pages 1-5] [--page-markers] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio add <archive.djvu> <sources...> [--at <folder>] [--before <page>] [--after <page>] [--merge-policy merge|replace|suffix] [--sort name|date|size] [--no-reencode] [--profile auto] [--dpi N]");
        Console.Out.WriteLine("  dvfolio add <archive.djvu> --pdf <input.pdf> [--at <folder>] [--pages 1-5] [--dpi N] [--password ...] [--no-pdf-text] [--no-pdf-metadata] [--ocr] [--lang rus+eng] [--tessdata <dir>] [--min-confidence 0-100] [--ocr-replace]");
        Console.Out.WriteLine("  dvfolio mkdir <archive.djvu> <folder-path>");
        Console.Out.WriteLine("  dvfolio rename <archive.djvu> <path> <new-name>");
        Console.Out.WriteLine("  dvfolio rotate <archive.djvu> <path> [--angle 0|90|180|270] [--clockwise|--counter-clockwise] [--json]");
        Console.Out.WriteLine("  dvfolio title <archive.djvu> <path> <title> [--json]");
        Console.Out.WriteLine("  dvfolio move <archive.djvu> <path> <destination-folder> [--before <path>|--after <path>]");
        Console.Out.WriteLine("  dvfolio rm <archive.djvu> <path> [--keep-pages]");
        Console.Out.WriteLine("  dvfolio scan --list [--backend twain-aux|twainx] [--host <path>] [--json]");
        Console.Out.WriteLine("  dvfolio scan --source N --dpi 300 --pixel-type color|gray|bilevel [--page-size auto|a4|a5|letter|legal|...] [--brightness N] [--contrast N] [--show-ui] [--duplex] [--max-pages N] --output <file.djvu> | --add-to <archive.djvu> [--at <folder>]");
        Console.Out.WriteLine("  dvfolio print convert <file.pdf> (--output <dir|file.djvu> | --archive <archive.djvu> [--at <folder>]) [--dpi N] [--ocr] [--profile auto] [--overwrite] [--json]");
        Console.Out.WriteLine("  dvfolio print watch (--output <dir> | --archive <archive.djvu> [--at <folder>]) [--inbox <dir>] [--dpi N] [--ocr] [--profile auto] [--keep-source] [--once] [--json]");
        Console.Out.WriteLine("  dvfolio print printer status|install|uninstall [--name \"SARAFF DjVuFolio\"] [--inbox <dir>] [--json]");
        Console.Out.WriteLine("  dvfolio print pages <archive.djvu> [--node <path>] [--pages 1-5,8] [--printer <name>] [--paper A4] [--orientation auto|portrait|landscape] [--pages-per-sheet 1|2|4|6|9] [--copies N] [--keep-pdf <file>] [--json]");
        Console.Out.WriteLine("  dvfolio print pages --list-printers [--paper-for <printer>] [--json]");
        Console.Out.WriteLine("  dvfolio mount <archive.djvu> [X: | <dir>] [--view djvu|original|rendered] [--format png|jpeg|tiff|bmp|webp] [--dpi N] [--mountpoint <X:|dir>] [--label <text>] [--cache <dir>] [--cache-limit <bytes>] [--writable --conflict error|replace --allow-delete] [--readonly] [--json]");
        Console.Out.WriteLine("  dvfolio unmount <X:|dir|archive.djvu> [--force] [--json]");
        Console.Out.WriteLine("  dvfolio mounts [--json]");
        Console.Out.WriteLine("  dvfolio doctor");
        Console.Out.WriteLine("  dvfolio integrate install|uninstall|status|open-default-apps [--app <path>] [--context-menu|--no-context-menu] [--assoc|--no-assoc] [--json]");
        Console.Out.WriteLine("  dvfolio profiles list|show <name>|import <file>|export <file>");
        Console.Out.WriteLine("  dvfolio version");
        Console.Out.WriteLine("  dvfolio help");
        Console.Out.WriteLine();
        Console.Out.WriteLine("Общие опции: [--jobs N] [--temp <dir>] [--log <file>] [--progress] [--yes] [--backup] [--quiet] [--verbose]");
        Console.Out.WriteLine("  --dry-run поддерживается только командами plan и extract.");
        Console.Out.WriteLine();
        Console.Out.WriteLine("Сканирование: Windows — twain-aux с fallback host net10 -> net8 -> net48; Linux — twainx.");
        Console.Out.WriteLine("Виртуальный принтер: печать в PDF из любого приложения → автоматическая упаковка в DjVu (dvfolio print watch).");
    }

    private void PrintStatus(string name, bool ok, string detail) {
        Console.Out.WriteLine((ok ? "[ok] " : "[--] ") + name.PadRight(14) + detail);
    }

    private sealed class ConsoleCancellation : IDisposable {

        private readonly CancellationTokenSource _source = new();

        public ConsoleCancellation() {
            Console.CancelKeyPress += this.OnCancelKeyPress;
        }

        public CancellationToken Token => this._source.Token;

        private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs eventArgs) {
            eventArgs.Cancel = true;
            this._source.Cancel();
        }

        public void Dispose() {
            Console.CancelKeyPress -= this.OnCancelKeyPress;
            this._source.Dispose();
        }
    }

    private sealed class InlineProgress<T> : IProgress<T> {

        private readonly Action<T> _handler;

        public InlineProgress(Action<T> handler) {
            this._handler = handler;
        }

        public void Report(T value) => this._handler(value);
    }

    private sealed class ParsedArguments {

        private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase) {
            "--mode", "--profile", "--dpi", "--out", "--format",
            "--pages", "--node", "--at", "--before", "--after", "--pattern", "--include", "--exclude",
            "--backend", "--source", "--pixel-type", "--page-size", "--brightness", "--contrast",
            "--max-pages", "--output", "--add-to", "--dsm", "--host",
            "--pdf", "--password", "--lang", "--tessdata", "--app",
            "--inbox", "--archive", "--name",
            "--printer", "--paper", "--paper-for", "--orientation", "--pages-per-sheet", "--copies", "--keep-pdf",
            "--view", "--mountpoint", "--label", "--cache", "--cache-limit", "--conflict",
            "--min-confidence", "--confidence", "--max",
            "--sort", "--merge-policy", "--jobs", "--temp", "--log",
            "--compression", "--quality", "--jpeg-quality", "--rotate", "--rotation", "--angle",
            "--title", "--author", "--subject", "--keywords", "--creator", "--producer",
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
