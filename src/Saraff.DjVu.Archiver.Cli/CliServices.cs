using System;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Cli;

internal sealed class CliServices : IDisposable {

    private readonly System.Lazy<ServiceContainer> _container;
    private readonly bool _ownsContainer;

    public CliServices(ServiceContainer container) {
        ServiceContainer resolved = container ?? throw new ArgumentNullException(nameof(container));
        this._container = new System.Lazy<ServiceContainer>(() => resolved);
        this._ownsContainer = false;
    }

    public CliServices(Func<ServiceContainer> containerFactory) {
        Func<ServiceContainer> factory = containerFactory
            ?? throw new ArgumentNullException(nameof(containerFactory));
        this._container = new System.Lazy<ServiceContainer>(factory);
        this._ownsContainer = true;
    }

    public IArchiveInspector Inspector => this.GetRequired<IArchiveInspector>();

    public IArchiveCreator Creator => this.GetRequired<IArchiveCreator>();

    public IArchiveEditor Editor => this.GetRequired<IArchiveEditor>();

    public IArchiveExtractor Extractor => this.GetRequired<IArchiveExtractor>();

    public IArchiveTester Tester => this.GetRequired<IArchiveTester>();

    public IArchiveTextService Text => this.GetRequired<IArchiveTextService>();

    public IArchiveOcrService Ocr => this.GetRequired<IArchiveOcrService>();

    public IPdfArchiveService Pdf => this.GetRequired<IPdfArchiveService>();

    public IPdfExporter PdfExporter => this.GetRequired<IPdfExporter>();

    public IMultiPageTiffExporter TiffExporter => this.GetRequired<IMultiPageTiffExporter>();

    public IScanAcquisitionService ScanAcquisition => this.GetRequired<IScanAcquisitionService>();

    public IScannerProviderFactory ScannerProviderFactory => this.GetRequired<IScannerProviderFactory>();

    public CompressionProfileStore ProfileStore => this.GetRequired<CompressionProfileStore>();

    public ShellIntegration ShellIntegration => this.GetRequired<ShellIntegration>();

    public VirtualPrinterManager PrinterManager => this.GetRequired<VirtualPrinterManager>();

    public IPrintJobProcessorFactory PrintProcessorFactory => this.GetRequired<IPrintJobProcessorFactory>();

    public IPrintInboxWorkerFactory PrintInboxWorkerFactory => this.GetRequired<IPrintInboxWorkerFactory>();

    public IArchivePrintService ArchivePrintService => this.GetRequired<IArchivePrintService>();

    public MountService MountService => this.GetRequired<MountService>();

    public void Dispose() {
        if (this._ownsContainer && this._container.IsValueCreated) {
            this._container.Value.Dispose();
        }
    }

    private T GetRequired<T>() {
        object service = this._container.Value.Resolve<T>()
            ?? throw new InvalidOperationException("Service is not registered: " + typeof(T).FullName);
        return (T)service;
    }
}
