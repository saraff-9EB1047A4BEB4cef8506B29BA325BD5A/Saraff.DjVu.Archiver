using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.IoC;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Printing.Linux;
using Saraff.DjVu.Archiver.Printing.Windows;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class PrintingTests {

    [Fact]
    public void PrintSettingsStore_RoundTripsAndValidates() {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "printing.json");
        var settings = new PrintSettings {
            Enabled = true,
            InboxDirectory = Path.Combine(temp.Root, "inbox"),
            Mode = PrintDeliveryMode.AddToArchive,
            ArchivePath = Path.Combine(temp.Root, "target.djvu"),
            FolderPath = "Printed",
            Dpi = 200,
            Ocr = true,
            KeepProcessedSource = true,
        };
        PrintSettingsStore.Save(settings, path);
        PrintSettings loaded = PrintSettingsStore.Load(path);

        Assert.True(settings.ContentEquals(loaded));
        Assert.False(settings.ContentEquals(new PrintSettings()));
        Assert.True(loaded.Enabled);
        Assert.Equal(settings.InboxDirectory, loaded.InboxDirectory);
        Assert.Equal(PrintDeliveryMode.AddToArchive, loaded.Mode);
        Assert.Equal(settings.ArchivePath, loaded.ArchivePath);
        Assert.Equal("Printed", loaded.FolderPath);
        Assert.Equal(200, loaded.Dpi);
        Assert.True(loaded.Ocr);
        Assert.True(loaded.KeepProcessedSource);
        Assert.Null(loaded.GetValidationError());

        var create = new PrintSettings { Mode = PrintDeliveryMode.CreateArchive };
        Assert.NotNull(create.GetValidationError());
        create.OutputDirectory = Path.Combine(temp.Root, "out");
        Assert.Null(create.GetValidationError());
        Assert.Equal(300, create.CreateRenderOptions().Dpi);

        var add = new PrintSettings { Mode = PrintDeliveryMode.AddToArchive };
        Assert.NotNull(add.GetValidationError());
        add.ArchivePath = Path.Combine(temp.Root, "target.djvu");
        Assert.Null(add.GetValidationError());
    }

    [Fact]
    public void PrintSettingsValidation_RejectsMalformedInboxPath() {
        using var temp = new TempDirectory();
        var settings = new PrintSettings {
            Mode = PrintDeliveryMode.CreateArchive,
            OutputDirectory = Path.Combine(temp.Root, "out"),
            InboxDirectory = "bad\0inbox",
        };
        Assert.False(PrintPaths.TryResolveInboxDirectory(settings.InboxDirectory, out _, out _));
        Assert.NotNull(settings.GetValidationError());
        Assert.Equal(PrintSettingsIssue.InboxPathInvalid, settings.GetValidationIssue(out _));

        settings.InboxDirectory = Path.Combine(temp.Root, "bad\ninbox");
        Assert.False(PrintPaths.TryResolveInboxDirectory(settings.InboxDirectory, out _, out _));
        Assert.Throws<ArgumentException>(() => LinuxVirtualPrinterScripts.BuildBackendScript(
            settings.InboxDirectory,
            1000,
            1001));
    }

    [Fact]
    public void WindowsPrinterScripts_PassDataAsEncodedValuesAndVerifyOwnership() {
        const string printerName = "Test \u2019Printer";
        string printerBase64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(printerName));
        string query = WindowsVirtualPrinterScripts.BuildQueryScript(printerName);
        Assert.Contains("FromBase64String('" + printerBase64 + "')", query);
        Assert.DoesNotContain(printerName, query);
        Assert.Contains("Where-Object { $_.Name -eq $name }", query);
        Assert.Contains("managed", query);
        Assert.DoesNotContain("Get-Printer -Name", query);

        string port = @"C:\Users\Test\AppData\Roaming\SARAFF\DjVuFolio\PrintInbox\print.pdf";
        string install = WindowsVirtualPrinterScripts.BuildInstallScript(printerName, port);
        Assert.Contains("FromBase64String('" + printerBase64 + "')", install);
        Assert.Contains("FromBase64String('" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(port)) + "')", install);
        Assert.Contains("$driver = 'Microsoft Print To PDF'", install);
        Assert.Contains("-Comment $marker", install);
        Assert.Contains("Remove-Printer -InputObject", install);
        Assert.Contains("CreatedPort", install);
        Assert.Contains("previousPort", install);
        Assert.DoesNotContain("Remove-Printer -Name", install);

        string uninstall = WindowsVirtualPrinterScripts.BuildUninstallScript(printerName, port);
        Assert.Contains("Remove-Printer -InputObject", uninstall);
        Assert.Contains("Where-Object { $_.PortName -eq $port }", uninstall);
        Assert.Contains("Remove-PrinterPort -InputObject", uninstall);
        Assert.Contains("CreatedPort", uninstall);
        Assert.Contains("$port = $state.PortName", uninstall);
        Assert.DoesNotContain("Remove-Printer -Name", uninstall);
    }

    [Fact]
    public void LinuxPrinterScripts_BuildBackendPpdAndQueue() {
        using var temp = new TempDirectory();
        Assert.Equal("SARAFF-DjVu-Folio", LinuxVirtualPrinterScripts.ToQueueName("SARAFF DjVu Folio"));
        Assert.Equal("SARAFF-DjVuFolio", LinuxVirtualPrinterScripts.ToQueueName("!!!"));

        string inbox = Path.Combine(temp.Root, "print 'inbox #1");
        string backend = LinuxVirtualPrinterScripts.BuildBackendScript(inbox, 1000, 1001);
        Assert.Contains("# dvfolio-managed: 1", backend);
        Assert.Contains("RUN_UID='1000'", backend);
        Assert.Contains("RUN_GID='1001'", backend);
        Assert.Contains("setpriv --reuid=\"$RUN_UID\"", backend);
        Assert.Contains("mktemp \"$INBOX/.dvfolio-print-XXXXXX.tmp\"", backend);
        Assert.Contains("mv -f -- \"$STAGE\" \"$TARGET\"", backend);
        Assert.Contains("direct dvfolio", backend);

        string configuration = LinuxVirtualPrinterScripts.BuildConfiguration("SARAFF-DjVu-Folio", inbox);
        string configPath = Path.Combine(temp.Root, "install.conf");
        File.WriteAllText(configPath, configuration);
        Assert.True(LinuxVirtualPrinterScripts.TryReadConfiguration(
            configPath,
            out string configuredQueue,
            out string configuredInbox));
        Assert.Equal("SARAFF-DjVu-Folio", configuredQueue);
        Assert.Equal(Path.GetFullPath(inbox), configuredInbox);

        string install = LinuxVirtualPrinterScripts.BuildInstallScript();
        Assert.Contains("stat -c %u:%g", install);
        Assert.Contains("chmod 700", install);
        Assert.Contains("lpadmin -p \"$QUEUE\"", install);
        Assert.Contains("-v 'dvfolio:/saraff-djvufolio'", install);
        Assert.Contains("not managed by SARAFF DjVuFolio", install);
        Assert.Contains("Another SARAFF DjVuFolio print queue", install);
        Assert.DoesNotContain("chown \"$RUN_UID:$RUN_GID\"", install);

        string uninstall = LinuxVirtualPrinterScripts.BuildUninstallScript();
        Assert.Contains("lpstat -r", uninstall);
        Assert.Contains("lpadmin -x \"$QUEUE\"", uninstall);
        Assert.Contains("not managed by SARAFF DjVuFolio", uninstall);
        Assert.Contains("*cupsFilter: \"application/pdf 0 -\"", LinuxVirtualPrinterScripts.BuildPpd());
    }

    [Fact]
    public void PrintInboxWorker_SkipsEmptyAndRecentFiles() {
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        Directory.CreateDirectory(inbox);
        string empty = Path.Combine(inbox, "empty.pdf");
        File.WriteAllBytes(empty, Array.Empty<byte>());
        string recent = Path.Combine(inbox, "recent.pdf");
        File.WriteAllText(recent, "not a pdf");
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(PrintJobTarget.ToDirectory(Path.Combine(temp.Root, "out"))),
            StabilityDelay = TimeSpan.FromHours(1),
        });

        var outcomes = worker.Sweep();

        Assert.Empty(outcomes);
        Assert.True(File.Exists(empty));
        Assert.True(File.Exists(recent));
    }

    [SkippableFact]
    public void PrintInboxWorker_ConvertsFixedPrintPdfAndDeletesSource() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        Directory.CreateDirectory(inbox);
        string source = Path.Combine(inbox, PrintPaths.IncomingFileName);
        CreatePdf(source, "PRINTED", pages: 2);
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-1));
        string outputDirectory = Path.Combine(temp.Root, "out");
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(
                PrintJobTarget.ToDirectory(outputDirectory),
                new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
                CreateOptions()),
            StabilityDelay = TimeSpan.FromMilliseconds(10),
        });

        var outcomes = worker.Sweep();

        PrintJobOutcome outcome = Assert.Single(outcomes);
        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(2, outcome.PageCount);
        Assert.NotNull(outcome.OutputPath);
        Assert.True(File.Exists(outcome.OutputPath));
        Assert.StartsWith("print-", Path.GetFileName(outcome.OutputPath));
        Assert.False(File.Exists(source));
        Assert.Equal(2, ArchiveInspector.Read(outcome.OutputPath).PageCount);
    }

    [SkippableFact]
    public void PrintJobProcessor_AddsToArchiveAndCreatesWhenMissing() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string first = Path.Combine(temp.Root, "first.pdf");
        string second = Path.Combine(temp.Root, "second.pdf");
        CreatePdf(first, "ONE", pages: 1);
        CreatePdf(second, "TWO", pages: 2);
        string archive = Path.Combine(temp.Root, "target.djvu");
        var processor = new PrintJobProcessor(
            PrintJobTarget.ToArchive(archive, "Printed"),
            new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
            CreateOptions());

        PrintJobOutcome created = processor.Process(first);

        Assert.True(created.Success, created.Error);
        Assert.Equal(1, created.PageCount);
        Assert.Equal(archive, created.OutputPath);
        ArchiveFolder? folder = ArchiveInspector.Read(archive).Tree.FindFolder("Printed");
        Assert.NotNull(folder);
        Assert.Single(folder!.Children, node => node.Kind == ArchiveNodeKind.Page);

        PrintJobOutcome added = processor.Process(second);

        Assert.True(added.Success, added.Error);
        Assert.Equal(2, added.PageCount);
        Assert.Equal(3, ArchiveInspector.Read(archive).PageCount);
    }

    [SkippableFact]
    public void PrintInboxWorker_MovesInvalidPdfToFailedWithErrorFile() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        Directory.CreateDirectory(inbox);
        string source = Path.Combine(inbox, "broken.pdf");
        File.WriteAllText(source, "this is not a PDF");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-1));
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(
                PrintJobTarget.ToDirectory(Path.Combine(temp.Root, "out")),
                new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
                CreateOptions()),
            StabilityDelay = TimeSpan.FromMilliseconds(10),
        });

        var outcomes = worker.Sweep();

        PrintJobOutcome outcome = Assert.Single(outcomes);
        Assert.False(outcome.Success);
        Assert.False(File.Exists(source));
        string failed = Path.Combine(worker.FailedDirectory, "broken.pdf");
        Assert.True(File.Exists(failed));
        Assert.True(File.Exists(failed + ".error.txt"));
        Assert.Empty(Directory.GetFiles(worker.WorkDirectory, "*.pdf"));
    }

    [SkippableFact]
    public void PrintJobProcessor_CleansUpCreatedFolderWhenExistingArchiveAddFails() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string invalid = Path.Combine(temp.Root, "broken.pdf");
        File.WriteAllText(invalid, "this is not a PDF");
        var processor = new PrintJobProcessor(
            PrintJobTarget.ToArchive(archive, "Printed/ShouldNotRemain"),
            new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
            CreateOptions());

        PrintJobOutcome outcome = processor.Process(invalid);

        Assert.False(outcome.Success);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(2, info.PageCount);
        Assert.Null(info.Tree.FindFolder("Printed"));
        Assert.Null(info.Tree.FindFolder("Printed/ShouldNotRemain"));
    }

    [SkippableFact]
    public void PrintInboxWorker_IgnoresCallbackExceptions() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        Directory.CreateDirectory(inbox);
        string source = Path.Combine(inbox, "job.pdf");
        CreatePdf(source, "CALLBACK", pages: 1);
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(-1));
        var errors = new System.Collections.Generic.List<Exception>();
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(
                PrintJobTarget.ToDirectory(Path.Combine(temp.Root, "out")),
                new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
                CreateOptions()),
            StabilityDelay = TimeSpan.FromMilliseconds(10),
            JobCompleted = _ => throw new InvalidOperationException("callback failure"),
            ErrorOccurred = exception => {
                errors.Add(exception);
                throw new InvalidOperationException("error callback failure");
            },
        });

        var outcomes = worker.Sweep();

        PrintJobOutcome outcome = Assert.Single(outcomes);
        Assert.True(outcome.Success, outcome.Error);
        Assert.Contains(errors, error => error.Message == "callback failure");
        Assert.False(File.Exists(source));
    }

    [SkippableFact]
    public void PrintInboxWorker_RecoversUnfinishedJobFromWork() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        string work = Path.Combine(inbox, "work");
        Directory.CreateDirectory(work);
        string source = Path.Combine(work, "stale.pdf");
        CreatePdf(source, "RECOVERED", pages: 1);
        string outputDirectory = Path.Combine(temp.Root, "out");
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(
                PrintJobTarget.ToDirectory(outputDirectory),
                new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
                CreateOptions()),
            StabilityDelay = TimeSpan.FromMilliseconds(10),
        });

        var outcomes = worker.Sweep();

        PrintJobOutcome outcome = Assert.Single(outcomes);
        Assert.True(outcome.Success, outcome.Error);
        Assert.NotNull(outcome.OutputPath);
        Assert.True(File.Exists(outcome.OutputPath));
        Assert.False(File.Exists(source));
        Assert.Empty(Directory.GetFiles(work, "*.pdf"));
    }

    [SkippableFact]
    public void PrintInboxWorker_RecoveryUsesOutcomeMarkerWithoutReprocessing() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string inbox = Path.Combine(temp.Root, "inbox");
        string work = Path.Combine(inbox, "work");
        Directory.CreateDirectory(work);
        string source = Path.Combine(work, "completed.pdf");
        File.WriteAllText(source, "this is not a PDF");
        string output = Path.Combine(temp.Root, "completed.djvu");
        var expected = new PrintJobOutcome(source, output, 2, true, null);
        File.WriteAllText(source + ".outcome.json", JsonSerializer.Serialize(expected));
        var worker = new PrintInboxWorker(new PrintInboxWorkerOptions {
            InboxDirectory = inbox,
            Processor = new PrintJobProcessor(
                PrintJobTarget.ToDirectory(Path.Combine(temp.Root, "out")),
                new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
                CreateOptions()),
            StabilityDelay = TimeSpan.FromMilliseconds(10),
        });

        var outcomes = worker.Sweep();

        PrintJobOutcome outcome = Assert.Single(outcomes);
        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(output, outcome.OutputPath);
        Assert.False(File.Exists(source));
        Assert.Empty(Directory.GetFiles(worker.FailedDirectory, "*.pdf"));
    }

    [SkippableFact]
    public async Task ViewModel_PrintsIntoDirtyOpenArchiveWithoutLosingChanges() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string pdf = Path.Combine(temp.Root, "printed.pdf");
        CreatePdf(pdf, "PRINTED", pages: 1);
        var engine = new FakeOcrEngine("PRINTED");
        using var testContainer = TestServices.CreateContainer(
            services => services.RegisterInstance<IOcrEngine>(engine));
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archive));
            Assert.True(await viewModel.RenameAsync("input/page-1.png", "cover.png"));
            Assert.True(viewModel.IsDirty);

            PrintJobOutcome outcome = await viewModel.AddPrintedPdfAsync(
                pdf,
                PrintJobTarget.ToArchive(archive, "Printed"),
                new PdfRenderOptions {
                    Dpi = 100,
                    TextMode = PdfTextMode.None,
                    Ocr = true,
                    OcrLanguage = "eng",
                    OcrTessdataPath = Path.Combine(temp.Root, "missing-tessdata"),
                },
                CreateOptions());

            Assert.True(outcome.Success, outcome.Error);
            Assert.Equal(1, engine.Calls);
            Assert.False(viewModel.IsDirty);
            ArchiveInfo info = ArchiveInspector.Read(archive);
            Assert.Equal(3, info.PageCount);
            Assert.NotNull(info.Tree.FindPage("input/cover.png"));
            ArchiveFolder? folder = info.Tree.FindFolder("Printed");
            Assert.NotNull(folder);
            Assert.Single(folder!.Children, node => node.Kind == ArchiveNodeKind.Page);
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public void PrintJobProcessorFactory_UsesInjectedOcrEngine() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "printed.pdf");
        CreatePdf(pdf, "PRINTED", pages: 1);
        string outputDirectory = Path.Combine(temp.Root, "out");
        Directory.CreateDirectory(outputDirectory);
        var engine = new FakeOcrEngine("PRINTED");
        using var testContainer = TestServices.CreateContainer(
            services => services.RegisterInstance<IOcrEngine>(engine));
        using var testScope = testContainer.CreateScope();
        IPrintJobProcessorFactory factory = testScope.Resolve<IPrintJobProcessorFactory>()!;
        PrintJobProcessor processor = factory.Create(
            PrintJobTarget.ToDirectory(outputDirectory),
            new PdfRenderOptions {
                Dpi = 100,
                TextMode = PdfTextMode.None,
                Ocr = true,
                OcrLanguage = "eng",
                OcrTessdataPath = Path.Combine(temp.Root, "missing-tessdata"),
            },
            CreateOptions());

        PrintJobOutcome outcome = processor.Process(pdf);

        Assert.True(outcome.Success, outcome.Error);
        Assert.Equal(1, engine.Calls);
        Assert.NotNull(outcome.OutputPath);
        Assert.True(File.Exists(outcome.OutputPath));
    }

    private sealed class FakeOcrEngine : IOcrEngine {

        private readonly string _text;

        public FakeOcrEngine(string text) {
            this._text = text;
        }

        public int Calls { get; private set; }

        public OcrPage RecognizePng(
            string pngPath,
            string language = "rus+eng",
            string? tessdataPath = null) {

            this.Calls++;
            return new OcrPage(new[] {
                new OcrLine(new[] {
                    new OcrWord(this._text, 10, 10, 30, 20, 99),
                }),
            });
        }
    }

    private static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
        };
    }

    private static void CreatePdf(string path, string text, int pages, PdfMetadata? metadata = null) {
        using FileStream stream = File.Create(path);
        using SKDocument pdf = metadata == null
            ? SKDocument.CreatePdf(stream)
            : SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata {
                Title = metadata.Title ?? "",
                Author = metadata.Author ?? "",
                Subject = metadata.Subject ?? "",
                Keywords = metadata.Keywords ?? "",
                Creator = metadata.Creator ?? "",
            });
        for (int i = 0; i < pages; i++) {
            SKCanvas canvas = pdf.BeginPage(400, 220);
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint {
                Color = SKColors.Black,
                TextSize = 36,
                Typeface = SKTypeface.Default,
                IsAntialias = true,
            };
            canvas.DrawText(text + " #" + (i + 1), 30, 110, paint);
            pdf.EndPage();
        }
        pdf.Close();
    }
}
