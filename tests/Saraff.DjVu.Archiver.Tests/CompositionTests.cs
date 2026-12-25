using System;
using System.IO;
using System.Threading;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Compression;
using Saraff.DjVu.Archiver.Composition;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Tests;

[Collection("Localization")]
public sealed class CompositionTests {

    [Fact]
    public void Container_ResolvesCoreServicesAsSingletons() {
        using var container = ArchiverContainer.Create();

        IArchiveInspector? first = container.Resolve<IArchiveInspector>();
        IArchiveInspector? second = container.Resolve<IArchiveInspector>();

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.NotNull(container.Resolve<IArchiveCreator>());
        Assert.NotNull(container.Resolve<IArchiveEditor>());
        Assert.NotNull(container.Resolve<IArchiveExtractor>());
        Assert.NotNull(container.Resolve<IArchiveTextService>());
        Assert.NotNull(container.Resolve<IArchiveOcrService>());
        Assert.NotNull(container.Resolve<IPdfArchiveService>());
        Assert.NotNull(container.Resolve<IPdfExporter>());
        Assert.NotNull(container.Resolve<IOcrEngine>());
    }

    [Fact]
    public void Container_ScopedServicesAreIsolatedBetweenScopes() {
        using var container = TestServices.CreateContainer();
        using IServiceScope firstScope = container.CreateScope();
        using IServiceScope secondScope = container.CreateScope();

        MainWindowViewModel first = firstScope.Resolve<MainWindowViewModel>()!;
        MainWindowViewModel repeated = firstScope.Resolve<MainWindowViewModel>()!;
        MainWindowViewModel other = secondScope.Resolve<MainWindowViewModel>()!;

        Assert.Same(first, repeated);
        Assert.NotSame(first, other);
        first.Dispose();
        other.Dispose();
    }

    [Fact]
    public void Container_UsesServiceOverride() {
        var fake = new FakeArchiveInspector();
        using var container = TestServices.CreateContainer(
            services => services.RegisterInstance<IArchiveInspector>(fake));

        IArchiveInspector? resolved = container.Resolve<IArchiveInspector>();

        Assert.Same(fake, resolved);
    }

    [Fact]
    public void PublicApi_PreservesLegacySignatures() {
        Assert.NotNull(typeof(PrintSettings).GetMethod(
            nameof(PrintSettings.CreateCreationOptions),
            new[] { typeof(string) }));
        Assert.NotNull(typeof(PrintSettings).GetMethod(
            nameof(PrintSettings.CreateCreationOptions),
            new[] { typeof(string), typeof(CompressionProfileStore) }));
        Assert.NotNull(typeof(ArchiveOcrService).GetMethod(
            nameof(ArchiveOcrService.Recognize),
            new[] { typeof(string), typeof(OcrOptions), typeof(CancellationToken), typeof(IProgress<ArchiveProgress>) }));
        Assert.Null(typeof(ArchiveOcrService).GetMethod(
            nameof(ArchiveOcrService.RecognizeWithEngine),
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static));

        Action legacyOcr = () => ArchiveOcrService.Recognize("missing.djvu", new OcrOptions(), default);
        Func<string, ArchiveCreationOptions> legacyPrint = new PrintSettings().CreateCreationOptions;
        Assert.NotNull(legacyOcr);
        Assert.NotNull(legacyPrint);
    }

    [Fact]
    public void DefaultMainWindow_InitializesEnglishBeforeViewModelAndUsesSingleContainer() {
        using var temp = new TempDirectory();
        string profilesPath = Path.Combine(temp.Root, "profiles.json");
        string previousLanguage = LocalizationManager.CurrentLanguage;
        try {
            using AppWindowComposition composition = AppServices.CreateDefaultMainWindow(
                new AppSettings { Language = "en" },
                profilesPath);

            Assert.Equal("en", LocalizationManager.CurrentLanguage);
            Assert.Equal(LocalizationManager.Get("Status.Initial"), composition.ViewModel.Status);
            Assert.Equal(profilesPath, composition.Dependencies.ProfileStore.FilePath);
        } finally {
            LocalizationManager.SetLanguage(previousLanguage, notify: false);
        }
    }

    [Fact]
    public void Container_ArchiveSessionIsScoped() {
        using var container = TestServices.CreateContainer();
        using IServiceScope firstScope = container.CreateScope();
        using IServiceScope secondScope = container.CreateScope();

        ArchiveSession first = firstScope.Resolve<ArchiveSession>()!;
        ArchiveSession repeated = firstScope.Resolve<ArchiveSession>()!;
        ArchiveSession other = secondScope.Resolve<ArchiveSession>()!;

        Assert.Same(first, repeated);
        Assert.NotSame(first, other);
    }

    [Fact]
    public void Container_ScannerProvidersAreTransient() {
        using var container = TestServices.CreateContainer();
        IScannerProviderFactory factory = container.Resolve<IScannerProviderFactory>()!;

        IScannerProvider first = factory.CreateTwainX();
        IScannerProvider second = factory.CreateTwainX();

        Assert.NotNull(factory.Create());
        Assert.NotSame(first, second);
    }

    [Fact]
    public void Container_SelectsServiceRequiredConstructor() {
        var fakeFactory = new FakeScannerProviderFactory();
        using var container = TestServices.CreateContainer(
            services => {
                services.RegisterInstance<IScannerProviderFactory>(fakeFactory);
                services.Register<ScanViewModel, ScanViewModel>(ServiceLifetime.Transient);
            });
        ScanViewModel viewModel = container.Resolve<ScanViewModel>()!;
        try {
            Assert.Equal(fakeFactory.Auto.Id, viewModel.BackendName);
        } finally {
            viewModel.CancelPendingOperations();
        }
    }

    [Fact]
    public void RegisterServices_AppliesOverrides() {
        var fake = new FakeArchiveInspector();
        using var container = new ServiceContainer();
        ArchiverContainer.RegisterServices(
            container,
            new ArchiverCompositionOptions {
                OverrideServices = services => services.RegisterInstance<IArchiveInspector>(fake),
            });

        Assert.Same(fake, container.Resolve<IArchiveInspector>());
    }

    [Fact]
    public void ScannerProviderOptions_UsesFactoryOverrides() {
        var fakeFactory = new FakeScannerProviderFactory();
        IScannerProviderFactory factory = fakeFactory;

        Assert.Same(
            fakeFactory.Auto,
            factory.Create(new ScannerProviderOptions { Backend = ScannerBackend.TwainAux }));
        Assert.Same(
            fakeFactory.TwainX,
            factory.Create(new ScannerProviderOptions { Backend = ScannerBackend.TwainX }));
        Assert.Same(
            fakeFactory.Auto,
            factory.Create(new ScannerProviderOptions()));
    }

    private sealed class FakeArchiveInspector : IArchiveInspector {
        public ArchiveInfo Read(string path) {
            throw new NotSupportedException();
        }
    }

    private sealed class FakeScannerProviderFactory : IScannerProviderFactory {
        public FakeScannerProvider Auto { get; } = new FakeScannerProvider(Array.Empty<byte[]>());

        public FakeScannerProvider TwainX { get; } = new FakeScannerProvider(Array.Empty<byte[]>());

        public IScannerProvider Create() => this.Auto;

        public IScannerProvider CreateTwainX() => this.TwainX;
    }
}
