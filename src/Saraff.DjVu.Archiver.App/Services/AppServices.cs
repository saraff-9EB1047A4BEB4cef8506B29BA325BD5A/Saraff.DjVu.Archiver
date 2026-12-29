using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Composition;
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

namespace Saraff.DjVu.Archiver.App.Services;

internal static class AppServices {

    public static void Register(
        ServiceContainer container,
        AppSettings? settings = null,
        IAppSettingsStore? settingsStore = null,
        ShellIntegrationOptions? integrationOptions = null) {

        settingsStore ??= new AppSettingsStore();
        settings ??= settingsStore.Load();
        integrationOptions ??= AppShellIntegration.CreateOptionsSafe();
        container.RegisterInstance<IAppSettingsStore>(settingsStore);
        container.RegisterInstance(settings);
        container.RegisterInstance(integrationOptions);
        container.Register<AppDependencies>(
            services => new AppDependencies(
                GetRequired<AppSettings>(services),
                GetRequired<IAppSettingsStore>(services),
                GetRequired<IPrintSettingsStore>(services),
                GetRequired<CompressionProfileStore>(services),
                GetRequired<IScannerProviderFactory>(services),
                GetRequired<IScanAcquisitionService>(services),
                GetRequired<VirtualPrinterManager>(services),
                GetRequired<ShellIntegration>(services),
                GetRequired<ShellIntegrationOptions>(services),
                GetRequired<IPrintJobProcessorFactory>(services),
                GetRequired<IPrintInboxWorkerFactory>(services),
                GetRequired<IArchivePrintService>(services),
                GetRequired<MountService>(services)),
            ServiceLifetime.Singleton);
        container.Register<ArchiveSession>(
            services => new ArchiveSession(
                GetRequired<IArchiveInspector>(services),
                GetRequired<IArchiveCreator>(services),
                GetRequired<IArchiveEditSessionFactory>(services),
                GetRequired<IArchiveExtractor>(services),
                GetRequired<IArchiveTextService>(services),
                GetRequired<IArchiveOcrService>(services),
                GetRequired<IPdfArchiveService>(services),
                GetRequired<IPdfExporter>(services),
                GetRequired<IMultiPageTiffExporter>(services),
                GetRequired<CompressionProfileStore>(services)),
            ServiceLifetime.Scoped);
        container.Register<JobQueue, JobQueue>(ServiceLifetime.Scoped);
        container.Register<MainWindowViewModel>(
            services => new MainWindowViewModel(
                GetRequired<ArchiveSession>(services),
                GetRequired<JobQueue>(services),
                GetRequired<IPdfArchiveService>(services),
                GetRequired<IArchiveInspector>(services),
                GetRequired<IArchiveEditor>(services),
                GetRequired<IArchivePrintService>(services)),
            ServiceLifetime.Scoped);
    }

    public static AppWindowComposition CreateDefaultMainWindow(
        AppSettings? settings = null,
        string? compressionProfilesPath = null) {
        var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = compressionProfilesPath,
        });
        var settingsStore = new AppSettingsStore();
        settings ??= settingsStore.Load();
        LocalizationManager.Initialize(settings.Language);
        Register(container, settings, settingsStore);
        IServiceScope scope = container.CreateScope();
        var dependencies = scope.Resolve<AppDependencies>()
            ?? throw new InvalidOperationException("AppDependencies is not registered.");
        var viewModel = scope.Resolve<MainWindowViewModel>()
            ?? throw new InvalidOperationException("MainWindowViewModel is not registered.");
        return new AppWindowComposition(viewModel, dependencies, scope, container);
    }

    private static T GetRequired<T>(IServiceProvider services) {
        object service = services.GetService(typeof(T))
            ?? throw new InvalidOperationException("Service is not registered: " + typeof(T).FullName);
        return (T)service;
    }
}

internal sealed class AppWindowComposition : IDisposable {

    private readonly ServiceContainer _container;
    private readonly IServiceScope _scope;
    private bool _disposed;

    public AppWindowComposition(
        MainWindowViewModel viewModel,
        AppDependencies dependencies,
        IServiceScope scope,
        ServiceContainer container) {

        this.ViewModel = viewModel;
        this.Dependencies = dependencies;
        this._scope = scope;
        this._container = container;
    }

    public MainWindowViewModel ViewModel { get; }

    public AppDependencies Dependencies { get; }

    public void Dispose() {
        if (this._disposed) {
            return;
        }
        this._disposed = true;
        this._scope.Dispose();
        this._container.Dispose();
    }
}
