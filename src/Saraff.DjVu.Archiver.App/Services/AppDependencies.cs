using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.VirtualFileSystem;

namespace Saraff.DjVu.Archiver.App.Services;

public sealed record AppDependencies(
    AppSettings Settings,
    IAppSettingsStore SettingsStore,
    IPrintSettingsStore PrintSettingsStore,
    CompressionProfileStore ProfileStore,
    IScannerProviderFactory ScannerProviderFactory,
    IScanAcquisitionService ScanAcquisition,
    VirtualPrinterManager PrinterManager,
    ShellIntegration ShellIntegration,
    ShellIntegrationOptions IntegrationOptions,
    IPrintJobProcessorFactory PrintJobProcessorFactory,
    IPrintInboxWorkerFactory PrintInboxWorkerFactory,
    IArchivePrintService ArchivePrintService,
    MountService MountService);
