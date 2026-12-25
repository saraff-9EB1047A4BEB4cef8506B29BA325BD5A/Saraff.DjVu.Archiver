using System;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Pdf;

namespace Saraff.DjVu.Archiver.Printing;

public interface IPrintSettingsStore {
    PrintSettings Load(string? path = null);

    void Save(PrintSettings settings, string? path = null);
}

public interface IPrintJobProcessorFactory {
    PrintJobProcessor Create(
        PrintJobTarget target,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        PrintArchiveDelivery? archiveDelivery = null);
}

public interface IPrintInboxWorkerFactory {
    PrintInboxWorker Create(PrintInboxWorkerOptions options);
}

public sealed class PrintSettingsStoreService : IPrintSettingsStore {
    public PrintSettings Load(string? path = null) => PrintSettingsStore.Load(path);

    public void Save(PrintSettings settings, string? path = null) => PrintSettingsStore.Save(settings, path);
}

public sealed class PrintJobProcessorFactory : IPrintJobProcessorFactory {
    private readonly IPdfArchiveService _pdfService;
    private readonly IArchiveInspector _inspector;
    private readonly IArchiveEditor _editor;

    public PrintJobProcessorFactory(
        IPdfArchiveService pdfService,
        IArchiveInspector inspector,
        IArchiveEditor editor) {

        this._pdfService = pdfService ?? throw new ArgumentNullException(nameof(pdfService));
        this._inspector = inspector ?? throw new ArgumentNullException(nameof(inspector));
        this._editor = editor ?? throw new ArgumentNullException(nameof(editor));
    }

    public PrintJobProcessor Create(
        PrintJobTarget target,
        PdfRenderOptions? renderOptions = null,
        ArchiveCreationOptions? creationOptions = null,
        PrintArchiveDelivery? archiveDelivery = null) =>
        new(target, renderOptions, creationOptions, archiveDelivery, this._pdfService, this._inspector, this._editor);
}

public sealed class PrintInboxWorkerFactory : IPrintInboxWorkerFactory {
    public PrintInboxWorker Create(PrintInboxWorkerOptions options) => new(options);
}
