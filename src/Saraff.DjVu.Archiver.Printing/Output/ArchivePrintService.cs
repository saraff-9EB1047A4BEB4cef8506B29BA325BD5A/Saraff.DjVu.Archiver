using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Printing;

public interface IArchivePrintService {
    ISystemPrintBackend Backend { get; }

    string JobsRoot { get; }

    IReadOnlyList<PrinterInfo> ListPrinters();

    PrinterInfo? GetDefaultPrinter();

    IReadOnlyList<PaperFormat> ListPaperFormats(string printerName);

    PaperFormat GetDefaultPaperFormat(string printerName);

    ArchivePrintResult Print(
        ArchivePrintRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public sealed class ArchivePrintService : IArchivePrintService {

    public const int MinCopies = 1;
    public const int MaxCopies = 99;

    private readonly ISystemPrintBackend _backend;
    private readonly string _jobsRoot;

    public ArchivePrintService(ISystemPrintBackend backend, string? jobsRoot = null) {
        this._backend = backend ?? throw new ArgumentNullException(nameof(backend));
        this._jobsRoot = Path.GetFullPath(
            string.IsNullOrWhiteSpace(jobsRoot)
                ? ResolveDefaultJobsRoot()
                : jobsRoot!);
        TryCleanupStaleJobs(this._jobsRoot);
    }

    public ISystemPrintBackend Backend => this._backend;

    public string JobsRoot => this._jobsRoot;

    public IReadOnlyList<PrinterInfo> ListPrinters() {
        this.EnsureAvailable();
        return this._backend.ListPrinters();
    }

    public PrinterInfo? GetDefaultPrinter() {
        this.EnsureAvailable();
        return this._backend.GetDefaultPrinter();
    }

    public IReadOnlyList<PaperFormat> ListPaperFormats(string printerName) {
        this.EnsureAvailable();
        if (string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.Standard;
        }
        IReadOnlyList<PaperFormat> formats = this._backend.ListPaperFormats(printerName);
        return formats.Count == 0 ? PaperFormats.Standard : formats;
    }

    public PaperFormat GetDefaultPaperFormat(string printerName) {
        this.EnsureAvailable();
        if (string.IsNullOrWhiteSpace(printerName)) {
            return PaperFormats.A4;
        }
        PaperFormat format = this._backend.GetDefaultPaperFormat(printerName);
        return format ?? PaperFormats.A4;
    }

    public ArchivePrintResult Print(
        ArchivePrintRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (request == null) {
            throw new ArgumentNullException(nameof(request));
        }
        this.EnsureAvailable();
        string archivePath = ValidateArchivePath(request.ArchivePath);
        if (request.PageIndices == null || request.PageIndices.Count == 0) {
            throw new InvalidOperationException("Нет страниц для печати.");
        }
        if (request.Copies < MinCopies || request.Copies > MaxCopies) {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Число копий должно быть от " + MinCopies + " до " + MaxCopies + ".");
        }
        if (!PrintLayoutOptions.IsSupportedPagesPerSheet(request.PagesPerSheet)) {
            throw new ArgumentOutOfRangeException(
                nameof(request),
                "Поддерживаются 1, 2, 4, 6 или 9 страниц на листе.");
        }
        cancellationToken.ThrowIfCancellationRequested();

        ArchiveInfo archive = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndices = ArchivePageSelection.Resolve(archive.Tree, request.PageIndices);
        if (pageIndices.Count == 0) {
            throw new InvalidOperationException("Нет страниц для печати.");
        }

        PrinterInfo printer = this.ResolvePrinter(request.PrinterName);
        PaperFormat paper = request.Paper ?? this.GetDefaultPaperFormat(printer.Name);
        if (paper.WidthMm <= 0 || paper.HeightMm <= 0) {
            throw new ArgumentException("Некорректный формат бумаги.", nameof(request));
        }
        string? keptPdfPath = ValidateKeepPdfPath(request.KeepPdfPath, archivePath);
        var layoutOptions = new PrintLayoutOptions {
            Paper = paper,
            Orientation = request.Orientation,
            PagesPerSheet = request.PagesPerSheet,
        };

        CreatePrivateDirectory(this._jobsRoot);
        string jobDirectory = Path.Combine(this._jobsRoot, Guid.NewGuid().ToString("N"));
        CreatePrivateDirectory(jobDirectory);
        string pdfPath = Path.Combine(jobDirectory, "job.pdf");
        try {
            IReadOnlyList<PrintSheet> sheets;
            var streamOptions = new FileStreamOptions {
                Mode = FileMode.Create,
                Access = FileAccess.Write,
                Share = FileShare.None,
            };
            if (!OperatingSystem.IsWindows()) {
                streamOptions.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            using (FileStream stream = new FileStream(pdfPath, streamOptions)) {
                sheets = Saraff.DjVu.Archiver.Pdf.PrintSheetPdfComposer.Compose(
                    archivePath,
                    stream,
                    pageIndices,
                    layoutOptions,
                    cancellationToken,
                    progress);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (sheets.Count == 0) {
                throw new InvalidOperationException("Не удалось сформировать листы для печати.");
            }
            if (keptPdfPath != null) {
                string? keptDirectory = Path.GetDirectoryName(keptPdfPath);
                if (!string.IsNullOrEmpty(keptDirectory)) {
                    Directory.CreateDirectory(keptDirectory);
                }
                File.Copy(pdfPath, keptPdfPath, overwrite: true);
            }
            PrintSheet first = sheets[0];
            PrintOrientation effectiveOrientation = first.WidthMm > first.HeightMm
                ? PrintOrientation.Landscape
                : PrintOrientation.Portrait;
            string title = string.IsNullOrWhiteSpace(request.Title)
                ? Path.GetFileNameWithoutExtension(archivePath)
                : request.Title!.Trim();
            var job = new PrintBackendJob(
                pdfPath,
                printer.Name,
                paper,
                effectiveOrientation,
                request.Copies,
                title,
                sheets.Count,
                first.WidthMm,
                first.HeightMm);
            PrintBackendResult backendResult = this._backend.Print(job, cancellationToken, progress);
            return new ArchivePrintResult(
                pageIndices.Count,
                sheets.Count,
                printer.Name,
                paper,
                effectiveOrientation,
                request.PagesPerSheet,
                backendResult?.JobId,
                keptPdfPath);
        } finally {
            TryDeleteDirectory(jobDirectory);
        }
    }

    private PrinterInfo ResolvePrinter(string? requestedName) {
        IReadOnlyList<PrinterInfo> printers = this._backend.ListPrinters();
        if (printers.Count == 0) {
            throw new InvalidOperationException(
                "Принтеры не найдены. " + (this._backend.AvailabilityDetail ?? ""));
        }
        if (!string.IsNullOrWhiteSpace(requestedName)) {
            string name = requestedName!.Trim();
            PrinterInfo? exact = printers.FirstOrDefault(
                printer => string.Equals(printer.Name, name, StringComparison.Ordinal));
            if (exact == null) {
                exact = printers.FirstOrDefault(
                    printer => string.Equals(printer.Name, name, StringComparison.OrdinalIgnoreCase));
            }
            if (exact == null) {
                throw new InvalidOperationException("Принтер не найден: " + name);
            }
            return exact;
        }
        PrinterInfo? defaultPrinter = this._backend.GetDefaultPrinter();
        if (defaultPrinter != null) {
            PrinterInfo? matched = printers.FirstOrDefault(
                printer => string.Equals(printer.Name, defaultPrinter.Name, StringComparison.Ordinal));
            return matched ?? defaultPrinter;
        }
        PrinterInfo? flagged = printers.FirstOrDefault(printer => printer.IsDefault);
        return flagged ?? printers[0];
    }

    private void EnsureAvailable() {
        if (!this._backend.IsAvailable) {
            string detail = string.IsNullOrWhiteSpace(this._backend.AvailabilityDetail)
                ? "системная печать недоступна"
                : this._backend.AvailabilityDetail!;
            throw new InvalidOperationException("Печать недоступна (" + this._backend.Name + "): " + detail);
        }
    }

    private static string ValidateArchivePath(string? path) {
        if (string.IsNullOrWhiteSpace(path)) {
            throw new ArgumentException("Не указан путь к архиву.", nameof(path));
        }
        string fullPath = Path.GetFullPath(path!.Trim());
        if (!File.Exists(fullPath)) {
            throw new FileNotFoundException("Архив не найден: " + fullPath, fullPath);
        }
        return fullPath;
    }

    private static string? ValidateKeepPdfPath(string? value, string archivePath) {
        if (string.IsNullOrWhiteSpace(value)) {
            return null;
        }
        string keptPdfPath = Path.GetFullPath(value!.Trim());
        StringComparison comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(keptPdfPath, archivePath, comparison)) {
            throw new ArgumentException("Путь для --keep-pdf не должен совпадать с архивом.", nameof(value));
        }
        if (Directory.Exists(keptPdfPath)) {
            throw new ArgumentException("Путь для --keep-pdf указывает на каталог.", nameof(value));
        }
        return keptPdfPath;
    }

    private static string ResolveDefaultJobsRoot() {
        if (!OperatingSystem.IsWindows()) {
            string? runtimeDirectory = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            if (!string.IsNullOrWhiteSpace(runtimeDirectory)) {
                return Path.Combine(runtimeDirectory!, "Saraff.DjVuFolio", "print-jobs");
            }
        }
        return Path.Combine(Path.GetTempPath(), "Saraff.DjVuFolio", "print-jobs");
    }

    private static void CreatePrivateDirectory(string path) {
        if (OperatingSystem.IsWindows()) {
            Directory.CreateDirectory(path);
            return;
        }
        UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(path, mode);
        try {
            File.SetUnixFileMode(path, mode);
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static void TryCleanupStaleJobs(string jobsRoot) {
        try {
            if (!Directory.Exists(jobsRoot)) {
                return;
            }
            DateTime threshold = DateTime.UtcNow.AddDays(-1);
            foreach (string directory in Directory.EnumerateDirectories(jobsRoot)) {
                try {
                    if (Directory.GetLastWriteTimeUtc(directory) < threshold) {
                        Directory.Delete(directory, recursive: true);
                    }
                } catch (IOException) {
                } catch (UnauthorizedAccessException) {
                }
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static void TryDeleteDirectory(string directory) {
        try {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }
}
