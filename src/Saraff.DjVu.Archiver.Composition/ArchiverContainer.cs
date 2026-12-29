using System;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Mounting;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
#if WINDOWS
using Saraff.DjVu.Archiver.Printing.Windows;
#endif
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.Scanning.TwainX;
using Saraff.DjVu.Archiver.VirtualFileSystem;
#if WINDOWS
using Saraff.DjVu.Archiver.Scanning.Twain;
#endif
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Composition;

public static class ArchiverContainer {

    public static ServiceContainer Create(ArchiverCompositionOptions? options = null) {
        var container = new ServiceContainer();
        RegisterServices(container, options);
        return container;
    }

    public static void RegisterServices(ServiceContainer container, ArchiverCompositionOptions? options = null) {
        if (container == null) {
            throw new ArgumentNullException(nameof(container));
        }
        options ??= new ArchiverCompositionOptions();

        CompressionProfileStore profileStore = options.CompressionProfileStore
            ?? new CompressionProfileStore(options.CompressionProfilesPath);
        container.RegisterInstance(profileStore);

        container.Register<IArchiveInspector, ArchiveInspectorAdapter>(ServiceLifetime.Singleton);
        container.Register<IArchiveCreator, ArchiveCreatorAdapter>(ServiceLifetime.Singleton);
        container.Register<IArchiveEditor, ArchiveEditorAdapter>(ServiceLifetime.Singleton);
        container.Register<IArchiveEditSessionFactory, ArchiveEditSessionFactory>(ServiceLifetime.Singleton);
        container.Register<IArchiveExtractor, ArchiveExtractorAdapter>(ServiceLifetime.Singleton);
        container.Register<IArchiveTester, ArchiveTesterAdapter>(ServiceLifetime.Singleton);
        container.Register<IMultiPageTiffExporter, MultiPageTiffExporterAdapter>(ServiceLifetime.Singleton);

        container.Register<IOcrEngine, TesseractOcrEngine>(ServiceLifetime.Singleton);
        container.Register<IArchiveTextService, ArchiveTextServiceAdapter>(ServiceLifetime.Singleton);
        container.Register<IArchiveOcrService>(
            services => new ArchiveOcrServiceAdapter(GetRequired<IOcrEngine>(services)),
            ServiceLifetime.Singleton);

        container.Register<IPdfArchiveService>(
            services => new PdfArchiveServiceAdapter(GetRequired<IOcrEngine>(services)),
            ServiceLifetime.Singleton);
        container.Register<IPdfExporter>(
            services => new SkiaPdfExporterAdapter(GetRequired<IOcrEngine>(services)),
            ServiceLifetime.Singleton);

        container.Register<IScanAcquisitionService, ScanAcquisitionServiceAdapter>(ServiceLifetime.Singleton);
        container.Register<TwainXScannerProvider>(
            services => new TwainXScannerProvider(),
            ServiceLifetime.Transient);
#if WINDOWS
        container.Register<TwainAuxScannerProvider>(
            services => new TwainAuxScannerProvider(),
            ServiceLifetime.Transient);
#endif
        container.Register<IScannerProviderFactory>(
            services => new DefaultScannerProviderFactory(services),
            ServiceLifetime.Singleton);

        container.Register<IPrintSettingsStore, PrintSettingsStoreService>(ServiceLifetime.Singleton);
        container.Register<IPrintJobProcessorFactory>(
            services => new PrintJobProcessorFactory(
                GetRequired<IPdfArchiveService>(services),
                GetRequired<IArchiveInspector>(services),
                GetRequired<IArchiveEditor>(services)),
            ServiceLifetime.Singleton);
        container.Register<IPrintInboxWorkerFactory, PrintInboxWorkerFactory>(ServiceLifetime.Singleton);
#if WINDOWS
        container.Register<ISystemPrintBackend, WinSpoolPrintBackend>(ServiceLifetime.Singleton);
#else
        container.Register<ISystemPrintBackend>(
            services => OperatingSystem.IsWindows()
                ? new UnavailablePrintBackend(
                    "Windows-печать доступна в сборке net10.0-windows (WinSpool).")
                : new LinuxCupsPrintBackend(),
            ServiceLifetime.Singleton);
#endif
        container.Register<IArchivePrintService>(
            services => new ArchivePrintService(GetRequired<ISystemPrintBackend>(services)),
            ServiceLifetime.Singleton);

        container.Register<ShellIntegration>(
            services => ShellIntegration.CreateDefault(),
            ServiceLifetime.Singleton);
        container.Register<VirtualPrinterManager>(
            services => VirtualPrinterManager.CreateDefault(),
            ServiceLifetime.Singleton);
        container.Register<IMountDriver>(
            services => MountProvider.CreateDefault(),
            ServiceLifetime.Singleton);
        container.Register<MountService>(
            services => new MountService(
                GetRequired<IMountDriver>(services),
                inspector: path => GetRequired<IArchiveInspector>(services).Read(path)),
            ServiceLifetime.Singleton);

        options.OverrideServices?.Invoke(container);
    }

    private static T GetRequired<T>(IServiceProvider services) {
        object service = services.GetService(typeof(T))
            ?? throw new InvalidOperationException("Service is not registered: " + typeof(T).FullName);
        return (T)service;
    }
}
