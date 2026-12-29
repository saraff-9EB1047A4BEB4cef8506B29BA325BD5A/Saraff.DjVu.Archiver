using System;
using System.Collections.Generic;
using System.Threading;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Placeholder backend used when the platform printing implementation is not present in the build.
/// </summary>
public sealed class UnavailablePrintBackend : ISystemPrintBackend {

    private readonly string _detail;

    public UnavailablePrintBackend(string? detail = null) {
        this._detail = string.IsNullOrWhiteSpace(detail)
            ? "Системная печать недоступна в этой сборке."
            : detail!;
    }

    public string Name => "unavailable";

    public bool IsAvailable => false;

    public string AvailabilityDetail => this._detail;

    public IReadOnlyList<PrinterInfo> ListPrinters() => throw new InvalidOperationException(this._detail);

    public PrinterInfo? GetDefaultPrinter() => null;

    public IReadOnlyList<PaperFormat> ListPaperFormats(string printerName) => PaperFormats.Standard;

    public PaperFormat GetDefaultPaperFormat(string printerName) => PaperFormats.A4;

    public PrintBackendResult Print(
        PrintBackendJob job,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {
        throw new InvalidOperationException(this._detail);
    }
}
