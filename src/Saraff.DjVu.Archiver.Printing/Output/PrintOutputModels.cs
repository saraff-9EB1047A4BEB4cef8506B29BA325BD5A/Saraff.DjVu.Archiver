using System;
using System.Collections.Generic;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Printing;

public sealed record PrinterInfo(string Name, bool IsDefault);

public sealed record PrintBackendJob(
    string PdfPath,
    string PrinterName,
    PaperFormat Paper,
    PrintOrientation Orientation,
    int Copies,
    string Title,
    int SheetCount,
    double SheetWidthMm,
    double SheetHeightMm);

public sealed record PrintBackendResult(string? JobId);

public interface ISystemPrintBackend {
    string Name { get; }

    bool IsAvailable { get; }

    string AvailabilityDetail { get; }

    IReadOnlyList<PrinterInfo> ListPrinters();

    PrinterInfo? GetDefaultPrinter();

    IReadOnlyList<PaperFormat> ListPaperFormats(string printerName);

    PaperFormat GetDefaultPaperFormat(string printerName);

    PrintBackendResult Print(
        PrintBackendJob job,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress);
}

public sealed class ArchivePrintRequest {
    public string ArchivePath { get; set; } = "";

    public IReadOnlyList<int> PageIndices { get; set; } = Array.Empty<int>();

    public string? PrinterName { get; set; }

    public PaperFormat? Paper { get; set; }

    public PrintOrientation Orientation { get; set; } = PrintOrientation.Auto;

    public int PagesPerSheet { get; set; } = 1;

    public int Copies { get; set; } = 1;

    public string? Title { get; set; }

    public string? KeepPdfPath { get; set; }
}

public sealed record ArchivePrintResult(
    int PageCount,
    int SheetCount,
    string PrinterName,
    PaperFormat Paper,
    PrintOrientation Orientation,
    int PagesPerSheet,
    string? JobId,
    string? KeptPdfPath);
