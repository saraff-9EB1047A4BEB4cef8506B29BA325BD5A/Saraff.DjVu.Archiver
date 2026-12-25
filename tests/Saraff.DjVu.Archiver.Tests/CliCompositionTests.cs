using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Cli;
using Saraff.DjVu.Archiver.Composition;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Tests;

[Collection("Cli")]
public sealed class CliCompositionTests {

    [Fact]
    public void Cli_VersionAndHelp_DoNotCreateContainer() {
        using var services = new CliServices(
            () => throw new InvalidOperationException("Container must not be created for version/help."));
        var application = new CliApplication(services);

        (int versionCode, string versionOutput, _) = RunCli(application, new[] { "version" });
        (int helpCode, string helpOutput, _) = RunCli(application, new[] { "help" });

        Assert.Equal(0, versionCode);
        Assert.Contains("SARAFF DjVuFolio", versionOutput);
        Assert.Equal(0, helpCode);
        Assert.Contains("Использование:", helpOutput);
    }

    [Fact]
    public void Cli_ProfilesList_UsesInjectedProfileStore() {
        using var temp = new TempDirectory();
        string profilesPath = Path.Combine(temp.Root, "profiles.json");
        using var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = profilesPath,
        });
        using var services = new CliServices(container);
        var application = new CliApplication(services);

        (int code, string output, _) = RunCli(application, new[] { "profiles", "list" });

        Assert.Equal(0, code);
        Assert.Contains(profilesPath, output);
    }

    [Fact]
    public void Cli_Ocr_UsesInjectedOcrService() {
        using var temp = new TempDirectory();
        string profilesPath = Path.Combine(temp.Root, "profiles.json");
        using var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = profilesPath,
            OverrideServices = services => services.RegisterInstance<IArchiveOcrService>(new FakeOcrService(7)),
        });
        using var services = new CliServices(container);
        var application = new CliApplication(services);

        (int code, string output, _) = RunCli(application, new[] { "ocr", "sample.djvu", "--json" });

        Assert.Equal(0, code);
        using JsonDocument document = JsonDocument.Parse(output);
        Assert.Equal(7, document.RootElement.GetProperty("pages").GetInt32());
    }

    private static (int Code, string Output, string Error) RunCli(CliApplication application, string[] args) {
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try {
            int code = application.MainCore(args);
            return (code, output.ToString(), error.ToString());
        } finally {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    private sealed class FakeOcrService : IArchiveOcrService {

        private readonly int _count;

        public FakeOcrService(int count) {
            this._count = count;
        }

        public int Recognize(
            string archivePath,
            OcrOptions? options = null,
            CancellationToken cancellationToken = default,
            IProgress<ArchiveProgress>? progress = null) => this._count;

        public DjVuPageText MapPage(
            OcrPage page,
            int pageWidth,
            int pageHeight,
            int sourceWidth,
            int sourceHeight,
            double minConfidence = 0) => throw new NotSupportedException();
    }
}
