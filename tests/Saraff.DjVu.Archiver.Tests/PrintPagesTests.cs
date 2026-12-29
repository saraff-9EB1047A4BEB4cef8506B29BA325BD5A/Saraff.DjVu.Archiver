using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Printing;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class PageSelectionAndLayoutTests {

    [Theory]
    [InlineData("1", new[] { 0 })]
    [InlineData("1-3,5", new[] { 0, 1, 2, 4 })]
    [InlineData("3,1-2,2", new[] { 0, 1, 2 })]
    [InlineData(" 2 - 4 ", new[] { 1, 2, 3 })]
    public void PageSelectionParser_ParsesValidSelections(string value, int[] expected) {
        IReadOnlyList<int>? parsed = PageSelectionParser.Parse(value);
        Assert.NotNull(parsed);
        Assert.Equal(expected, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("all")]
    [InlineData("ALL")]
    public void PageSelectionParser_MapsAllToNull(string? value) {
        Assert.Null(PageSelectionParser.Parse(value));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("5-3")]
    [InlineData("abc")]
    [InlineData("1-")]
    [InlineData("1,,x")]
    public void PageSelectionParser_RejectsInvalidValues(string value) {
        Assert.False(PageSelectionParser.TryParse(value, out _, out string? error));
        Assert.False(string.IsNullOrWhiteSpace(error));
        Assert.Throws<ArgumentException>(() => PageSelectionParser.Parse(value));
    }

    [Fact]
    public void PageSelectionParser_FormatsRanges() {
        Assert.Equal("1-3, 5-6", PageSelectionParser.Format(new[] { 0, 1, 2, 4, 5 }));
        Assert.Equal("", PageSelectionParser.Format(Array.Empty<int>()));
    }

    [Fact]
    public void ArchivePageSelection_ResolvesNodesAndRanges() {
        ArchiveTree tree = CreateTree();
        Assert.Equal(new[] { 0, 1, 2 }, ArchivePageSelection.Resolve(tree, allPages: true));
        Assert.Equal(new[] { 0, 2 }, ArchivePageSelection.Resolve(tree, pageIndices: new[] { 2, 0, 2 }));
        Assert.Equal(new[] { 0, 1 }, ArchivePageSelection.Resolve(tree, nodePaths: new[] { "folder", "folder/a.tif" }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => ArchivePageSelection.Resolve(tree, pageIndices: new[] { 99 }));
        Assert.Throws<ArgumentException>(
            () => ArchivePageSelection.Resolve(tree, pageIndices: new[] { 0 }, nodePaths: new[] { "folder" }));
    }

    [Fact]
    public void PrintLayoutEngine_FitsPageIntoSingleSheet() {
        var pages = new[] { new PrintLayoutPage(0, 100, 200) };
        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Portrait,
            PagesPerSheet = 1,
            MarginMm = 10,
        };

        IReadOnlyList<PrintSheet> sheets = PrintLayoutEngine.Calculate(pages, options);

        PrintSheet sheet = Assert.Single(sheets);
        Assert.Equal(210, sheet.WidthMm);
        Assert.Equal(297, sheet.HeightMm);
        PrintPagePlacement placement = Assert.Single(sheet.Pages);
        Assert.Equal(0, placement.PageIndex);
        Assert.Equal(138.5, placement.WidthMm, precision: 3);
        Assert.Equal(277, placement.HeightMm, precision: 3);
        Assert.Equal(35.75, placement.XMm, precision: 3);
        Assert.Equal(10, placement.YMm, precision: 3);
    }

    [Fact]
    public void PrintLayoutEngine_BuildsNUpSheetsInRowMajorOrder() {
        PrintLayoutPage[] pages = Enumerable.Range(0, 5)
            .Select(index => new PrintLayoutPage(index, 100, 141.4))
            .ToArray();
        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Portrait,
            PagesPerSheet = 4,
        };

        IReadOnlyList<PrintSheet> sheets = PrintLayoutEngine.Calculate(pages, options);

        Assert.Equal(2, sheets.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, sheets[0].Pages.Select(page => page.PageIndex));
        Assert.Equal(new[] { 4 }, sheets[1].Pages.Select(page => page.PageIndex));
        PrintPagePlacement topLeft = sheets[0].Pages[0];
        PrintPagePlacement topRight = sheets[0].Pages[1];
        PrintPagePlacement bottomLeft = sheets[0].Pages[2];
        Assert.True(topLeft.XMm < topRight.XMm);
        Assert.Equal(topLeft.YMm, topRight.YMm, precision: 3);
        Assert.True(topLeft.YMm < bottomLeft.YMm);
        Assert.Equal(topLeft.XMm, bottomLeft.XMm, precision: 3);
    }

    [Theory]
    [InlineData(1, false, 1, 1)]
    [InlineData(2, false, 1, 2)]
    [InlineData(2, true, 2, 1)]
    [InlineData(4, false, 2, 2)]
    [InlineData(6, false, 2, 3)]
    [InlineData(6, true, 3, 2)]
    [InlineData(9, true, 3, 3)]
    public void PrintLayoutEngine_UsesExpectedGrid(int pagesPerSheet, bool landscape, int columns, int rows) {
        Assert.Equal((columns, rows), PrintLayoutEngine.GetGrid(pagesPerSheet, landscape));
    }

    [Fact]
    public void PrintLayoutEngine_AutoOrientationFollowsSingleLandscapePage() {
        var pages = new[] { new PrintLayoutPage(0, 297, 210) };
        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Auto,
            PagesPerSheet = 1,
        };

        PrintSheet sheet = Assert.Single(PrintLayoutEngine.Calculate(pages, options));

        Assert.Equal(297, sheet.WidthMm);
        Assert.Equal(210, sheet.HeightMm);
    }

    [Fact]
    public void PrintLayoutEngine_AutoOrientationFollowsEachSinglePageSheet() {
        var pages = new[] {
            new PrintLayoutPage(0, 210, 297),
            new PrintLayoutPage(1, 297, 210),
        };
        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Auto,
            PagesPerSheet = 1,
        };

        IReadOnlyList<PrintSheet> sheets = PrintLayoutEngine.Calculate(pages, options);

        Assert.Equal(2, sheets.Count);
        Assert.Equal(210, sheets[0].WidthMm);
        Assert.Equal(297, sheets[0].HeightMm);
        Assert.Equal(297, sheets[1].WidthMm);
        Assert.Equal(210, sheets[1].HeightMm);
    }

    [Fact]
    public void PrintLayoutEngine_AutoOrientationForNUpDefaultsToPortrait() {
        var pages = Enumerable.Range(0, 2)
            .Select(index => new PrintLayoutPage(index, 297, 210))
            .ToArray();
        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Auto,
            PagesPerSheet = 2,
        };

        PrintSheet sheet = Assert.Single(PrintLayoutEngine.Calculate(pages, options));

        Assert.Equal(210, sheet.WidthMm);
        Assert.Equal(297, sheet.HeightMm);
    }

    [Fact]
    public void PaperFormats_FindStandardFormats() {
        Assert.True(PaperFormats.TryFind("a4", out PaperFormat a4));
        Assert.Equal("A4", a4.Id);
        Assert.True(PaperFormats.TryFind("iso_a4_210x297mm", out PaperFormat cupsA4));
        Assert.Equal("A4", cupsA4.Id);
        Assert.True(PaperFormats.TryFind("Letter", out PaperFormat letter));
        Assert.Equal("Letter", letter.Id);
        Assert.False(PaperFormats.TryFind("unknown", out _));
    }

    private static ArchiveTree CreateTree() {
        var tree = new ArchiveTree();
        ArchiveFolder folder = tree.Root.AddFolder("folder");
        folder.AddPage("a.tif", "folder/a.tif");
        ArchiveFolder nested = folder.AddFolder("nested");
        nested.AddPage("b.tif", "folder/nested/b.tif");
        tree.Root.AddPage("c.tif", "c.tif");
        tree.RefreshPageIndices();
        return tree;
    }
}

public sealed class LinuxCupsPrintBackendTests {

    [Fact]
    public void BuildLpArguments_IncludesPrinterCopiesMediaAndPdf() {
        var job = new PrintBackendJob(
            "/tmp/job.pdf",
            "My Printer",
            PaperFormats.A4,
            PrintOrientation.Portrait,
            2,
            "Archive",
            1,
            210,
            297);

        IReadOnlyList<string> arguments = LinuxCupsPrintBackend.BuildLpArguments(job);

        Assert.Contains("-d", arguments);
        Assert.Contains("My Printer", arguments);
        Assert.Contains("-n", arguments);
        Assert.Contains("2", arguments);
        Assert.Contains("-t", arguments);
        Assert.Contains("Archive", arguments);
        Assert.Contains("media=iso_a4_210x297mm", arguments);
        Assert.DoesNotContain("fit-to-page", arguments);
        Assert.Equal("/tmp/job.pdf", arguments[arguments.Count - 1]);

        var customJob = job with {
            Paper = new PaperFormat("Custom", "Custom", 210, 297),
        };
        IReadOnlyList<string> customArguments = LinuxCupsPrintBackend.BuildLpArguments(customJob);
        Assert.Contains("fit-to-page", customArguments);
        Assert.DoesNotContain(customArguments, argument => argument.StartsWith("media=", StringComparison.Ordinal));
    }

    [Fact]
    public void Parsers_ExtractPrintersDefaultAndJobId() {
        const string printerList = "Office accepting requests since Mon\nSecond accepting requests since Tue\n";
        IReadOnlyList<PrinterInfo> printers = LinuxCupsPrintBackend.ParsePrinters(printerList, "Office");
        Assert.Equal(2, printers.Count);
        Assert.True(printers[0].IsDefault);
        Assert.False(printers[1].IsDefault);
        Assert.Equal("Office", LinuxCupsPrintBackend.ParseDefaultPrinter("system default destination: Office\n"));
        Assert.Null(LinuxCupsPrintBackend.ParseDefaultPrinter("no system default destination\n"));
        Assert.Equal(
            "Office-42",
            LinuxCupsPrintBackend.ParseJobId("request id is Office-42 (1 file(s))"));
    }

    [Fact]
    public void Parsers_ExtractPaperFormatsAndDefault() {
        const string output =
            "PageSize/Media Size: *A4 A5 Letter iso_a5_148x210mm\n"
            + "ColorModel/Color Model: *Gray\n";
        IReadOnlyList<PaperFormat> formats = LinuxCupsPrintBackend.ParsePaperFormats(output);
        Assert.Equal(new[] { "A4", "A5", "Letter" }, formats.Select(format => format.Id));
        Assert.Equal("A4", LinuxCupsPrintBackend.ParseDefaultPaperFormat(output)?.Id);

        const string customOutput = "PageSize/Media Size: *Archive_200x300mm A4\n";
        IReadOnlyList<PaperFormat> custom = LinuxCupsPrintBackend.ParsePaperFormats(customOutput);
        Assert.Equal(new[] { "Archive_200x300mm", "A4" }, custom.Select(format => format.Id));
        Assert.Equal(200, custom[0].WidthMm);
        Assert.Equal(300, custom[0].HeightMm);
        Assert.Equal("Archive_200x300mm", custom[0].CupsMedia);
        Assert.Equal("Archive_200x300mm", LinuxCupsPrintBackend.ParseDefaultPaperFormat(customOutput)?.Id);
    }

    [Fact]
    public void Backend_UsesRunnerAndParsesSuccessAndErrors() {
        var calls = new List<string>();
        var backend = new LinuxCupsPrintBackend((file, arguments, environment, cancellationToken) => {
            calls.Add(file + " " + string.Join(" ", arguments));
            return file switch {
                "lp" => new ProcessResult(0, "request id is Office-7 (1 file(s))", ""),
                "lpstat" when arguments.Contains("-d") => new ProcessResult(0, "system default destination: Office\n", ""),
                "lpstat" => new ProcessResult(0, "Office accepting requests since Mon\n", ""),
                "lpoptions" when arguments.Contains("-l") => new ProcessResult(
                    0,
                    "PageSize/Media Size: *A4 Letter\n",
                    ""),
                _ => new ProcessResult(0, "", ""),
            };
        });

        Assert.True(backend.IsAvailable);
        Assert.Equal("Office", backend.GetDefaultPrinter()?.Name);
        PrinterInfo printer = Assert.Single(backend.ListPrinters());
        Assert.True(printer.IsDefault);
        Assert.Equal("A4", backend.GetDefaultPaperFormat("Office").Id);
        Assert.Equal(new[] { "A4", "Letter" }, backend.ListPaperFormats("Office").Select(format => format.Id));
        var job = new PrintBackendJob(
            "/tmp/job.pdf",
            "Office",
            PaperFormats.A4,
            PrintOrientation.Portrait,
            1,
            "Title",
            1,
            210,
            297);
        PrintBackendResult result = backend.Print(job, CancellationToken.None, null);
        Assert.Equal("Office-7", result.JobId);
        Assert.Contains(calls, call => call.StartsWith("lp -d Office", StringComparison.Ordinal));

        var failing = new LinuxCupsPrintBackend((_, _, _, _) =>
            new ProcessResult(1, "", "lp: The printer or class does not exist."));
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => failing.Print(job, CancellationToken.None, null));
        Assert.Contains("does not exist", exception.Message, StringComparison.Ordinal);
    }
}

public sealed class ArchivePrintServiceTests {

    [SkippableFact]
    public void Print_ComposesSelectedPagesAndCleansTempFiles() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 3);
        string keepPdf = Path.Combine(temp.Root, "kept.pdf");
        var backend = new FakePrintBackend();
        var service = new ArchivePrintService(backend, Path.Combine(temp.Root, "jobs"));

        ArchivePrintResult result = service.Print(new ArchivePrintRequest {
            ArchivePath = archive,
            PageIndices = new[] { 2, 0, 1 },
            PrinterName = null,
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Auto,
            PagesPerSheet = 2,
            Copies = 2,
            KeepPdfPath = keepPdf,
        });

        Assert.Equal(3, result.PageCount);
        Assert.Equal(2, result.SheetCount);
        Assert.Equal("Default Printer", result.PrinterName);
        Assert.Equal(2, result.PagesPerSheet);
        Assert.NotNull(backend.Job);
        Assert.Equal("Default Printer", backend.Job!.PrinterName);
        Assert.Equal(2, backend.Job.Copies);
        Assert.Equal(2, backend.Job.SheetCount);
        Assert.Equal(Path.GetFullPath(keepPdf), result.KeptPdfPath);
        Assert.True(File.Exists(keepPdf));
        Assert.Equal(2, PdfiumRasterizer.GetPageCount(keepPdf));
        Assert.Empty(Directory.Exists(Path.Combine(temp.Root, "jobs"))
            ? Directory.EnumerateFileSystemEntries(Path.Combine(temp.Root, "jobs"))
            : Array.Empty<string>());
        Assert.False(File.Exists(backend.Job.PdfPath));
    }

    [SkippableFact]
    public void Print_PropagatesBackendFailureAndCleansTempFiles() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 1);
        string jobs = Path.Combine(temp.Root, "jobs");
        var backend = new FakePrintBackend { Failure = "printer offline" };
        var service = new ArchivePrintService(backend, jobs);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = new[] { 0 },
                Paper = PaperFormats.A4,
            }));

        Assert.Equal("printer offline", exception.Message);
        Assert.True(Directory.Exists(jobs));
        Assert.Empty(Directory.EnumerateFileSystemEntries(jobs));
    }

    [SkippableFact]
    public void Print_RejectsUnknownPrinterAndInvalidRange() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 2);
        var service = new ArchivePrintService(new FakePrintBackend(), Path.Combine(temp.Root, "jobs"));

        Assert.Throws<InvalidOperationException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = new[] { 0 },
                PrinterName = "Missing",
            }));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = new[] { 5 },
            }));
        Assert.Throws<InvalidOperationException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = Array.Empty<int>(),
            }));
    }

    [SkippableFact]
    public void PrintSheetPdfComposer_UsesExactSheetSizesForPaperAndOrientation() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 2);

        string landscape = Path.Combine(temp.Root, "a4-landscape.pdf");
        using (FileStream stream = File.Create(landscape)) {
            IReadOnlyList<PrintSheet> sheets = PrintSheetPdfComposer.Compose(
                archive,
                stream,
                new[] { 0, 1 },
                new PrintLayoutOptions {
                    Paper = PaperFormats.A4,
                    Orientation = PrintOrientation.Landscape,
                    PagesPerSheet = 2,
                });
            PrintSheet sheet = Assert.Single(sheets);
            Assert.Equal(297, sheet.WidthMm);
            Assert.Equal(210, sheet.HeightMm);
        }
        Assert.Equal(1, PdfiumRasterizer.GetPageCount(landscape));
        (double width, double height) = PdfiumRasterizer.GetPageSize(landscape, 0);
        Assert.InRange(width, 297 / 25.4 * 72 - 1, 297 / 25.4 * 72 + 1);
        Assert.InRange(height, 210 / 25.4 * 72 - 1, 210 / 25.4 * 72 + 1);

        string letter = Path.Combine(temp.Root, "letter-portrait.pdf");
        using (FileStream stream = File.Create(letter)) {
            IReadOnlyList<PrintSheet> sheets = PrintSheetPdfComposer.Compose(
                archive,
                stream,
                new[] { 0 },
                new PrintLayoutOptions {
                    Paper = PaperFormats.Resolve("Letter"),
                    Orientation = PrintOrientation.Portrait,
                    PagesPerSheet = 1,
                });
            PrintSheet sheet = Assert.Single(sheets);
            Assert.Equal(215.9, sheet.WidthMm);
            Assert.Equal(279.4, sheet.HeightMm);
        }
        Assert.Equal(1, PdfiumRasterizer.GetPageCount(letter));
        (double letterWidth, double letterHeight) = PdfiumRasterizer.GetPageSize(letter, 0);
        Assert.Equal(612, letterWidth, precision: 2);
        Assert.Equal(792, letterHeight, precision: 2);
    }

    [SkippableFact]
    public void PrintSheetPdfComposer_AppliesStoredPageRotation() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateRotatedArchive(temp);

        IReadOnlyList<PrintLayoutPage> layoutPages = PrintSheetPdfComposer.ReadLayoutPages(
            archive,
            new[] { 0 });
        PrintLayoutPage layoutPage = Assert.Single(layoutPages);
        double expectedWidth = 100.0 / 300.0 * 25.4;
        double expectedHeight = 200.0 / 300.0 * 25.4;
        Assert.Equal(expectedWidth, layoutPage.WidthMm, precision: 3);
        Assert.Equal(expectedHeight, layoutPage.HeightMm, precision: 3);

        var options = new PrintLayoutOptions {
            Paper = PaperFormats.A4,
            Orientation = PrintOrientation.Portrait,
            PagesPerSheet = 1,
        };
        PrintSheet layoutSheet = Assert.Single(PrintLayoutEngine.Calculate(layoutPages, options));
        PrintPagePlacement placement = Assert.Single(layoutSheet.Pages);
        string pdf = Path.Combine(temp.Root, "rotated-sheet.pdf");
        using (FileStream stream = File.Create(pdf)) {
            PrintSheetPdfComposer.Compose(archive, stream, new[] { 0 }, options);
        }

        using SKBitmap bitmap = PdfiumRasterizer.RenderPage(pdf, 0, 72);
        int left = MmToPixels(placement.XMm);
        int top = MmToPixels(placement.YMm);
        int right = MmToPixels(placement.XMm + placement.WidthMm);
        int bottom = MmToPixels(placement.YMm + placement.HeightMm);
        SKColor bottomLeft = bitmap.GetPixel(
            left + Math.Max(1, (right - left) / 10),
            bottom - Math.Max(1, (bottom - top) / 10));
        Assert.True(
            bottomLeft.Red > 180 && bottomLeft.Green < 80 && bottomLeft.Blue < 80,
            "Rotated red corner is not at bottom-left: " + bottomLeft);
        SKColor topLeft = bitmap.GetPixel(
            left + Math.Max(1, (right - left) / 10),
            top + Math.Max(1, (bottom - top) / 10));
        Assert.True(
            topLeft.Red > 220 && topLeft.Green > 220 && topLeft.Blue > 220,
            "Top-left area must stay white after rotation: " + topLeft);
    }

    [SkippableFact]
    public void PrintSheetPdfComposer_RejectsEmptySelection() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 1);
        using var stream = new MemoryStream();

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => PrintSheetPdfComposer.Compose(
                archive,
                stream,
                Array.Empty<int>(),
                new PrintLayoutOptions()));

        Assert.Contains("Не выбрано ни одной страницы", exception.Message, StringComparison.Ordinal);
        Assert.Equal(0, stream.Length);
    }

    [SkippableFact]
    public void Print_EmptySelectionDoesNotCreateJobsOrCallBackend() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 2);
        string jobs = Path.Combine(temp.Root, "jobs");
        var backend = new FakePrintBackend();
        var service = new ArchivePrintService(backend, jobs);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = Array.Empty<int>(),
                Paper = PaperFormats.A4,
            }));

        Assert.Contains("Нет страниц для печати", exception.Message, StringComparison.Ordinal);
        Assert.Null(backend.Job);
        Assert.False(Directory.Exists(jobs) && Directory.EnumerateFileSystemEntries(jobs).Any());
    }

    [SkippableFact]
    public void Print_CancelDuringCompositionCleansTempFilesAndDoesNotPrint() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 3);
        string jobs = Path.Combine(temp.Root, "jobs");
        string keptPdf = Path.Combine(temp.Root, "should-not-exist.pdf");
        var backend = new FakePrintBackend();
        var service = new ArchivePrintService(backend, jobs);
        using var cancellation = new CancellationTokenSource();
        var progress = new ActionProgress<ArchiveProgress>(_ => cancellation.Cancel());

        Assert.ThrowsAny<OperationCanceledException>(
            () => service.Print(
                new ArchivePrintRequest {
                    ArchivePath = archive,
                    PageIndices = new[] { 0, 1, 2 },
                    Paper = PaperFormats.A4,
                    PagesPerSheet = 1,
                    KeepPdfPath = keptPdf,
                },
                cancellation.Token,
                progress));

        Assert.Null(backend.Job);
        Assert.False(File.Exists(keptPdf));
        Assert.True(Directory.Exists(jobs));
        Assert.Empty(Directory.EnumerateFileSystemEntries(jobs));
    }

    [SkippableFact]
    public void Print_CancelInBackendCleansTempFiles() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, pages: 2);
        string jobs = Path.Combine(temp.Root, "jobs");
        var backend = new FakePrintBackend { CancelInPrint = true };
        var service = new ArchivePrintService(backend, jobs);

        Assert.ThrowsAny<OperationCanceledException>(
            () => service.Print(new ArchivePrintRequest {
                ArchivePath = archive,
                PageIndices = new[] { 0, 1 },
                Paper = PaperFormats.A4,
            }));

        Assert.NotNull(backend.Job);
        Assert.False(File.Exists(backend.Job!.PdfPath));
        Assert.True(Directory.Exists(jobs));
        Assert.Empty(Directory.EnumerateFileSystemEntries(jobs));
    }

    private static int MmToPixels(double millimeters) {
        return (int)Math.Round(millimeters / 25.4 * 72.0);
    }

    private static string CreateRotatedArchive(TempDirectory temp) {
        string png = Path.Combine(temp.Root, "rotated.png");
        using (var bitmap = new SKBitmap(200, 100))
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 40, 30, red);
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            using FileStream stream = File.Create(png);
            data.SaveTo(stream);
        }
        string archive = Path.Combine(temp.Root, "rotated.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(png);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions {
                    Dpi = 300,
                    Lossless = true,
                    Rotation = DjVuRotation.Rotate90,
                },
            });
        return archive;
    }

    private static string CreateArchive(TempDirectory temp, int pages) {
        string pdf = Path.Combine(temp.Root, "source.pdf");
        using (var stream = File.Create(pdf)) {
            using SKDocument document = SKDocument.CreatePdf(stream)
                ?? throw new InvalidOperationException("PDF document was not created.");
            using var paint = new SKPaint { Color = SKColors.Black };
            for (int i = 0; i < pages; i++) {
                using SKCanvas canvas = document.BeginPage(300, 400);
                canvas.Clear(SKColors.White);
                canvas.DrawRect(20 + i * 10, 40, 120, 80, paint);
                document.EndPage();
            }
            document.Close();
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        PdfArchiveService.CreateArchive(
            pdf,
            archive,
            new PdfRenderOptions { Dpi = 100, TextMode = PdfTextMode.None },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });
        return archive;
    }

    private sealed class ActionProgress<T> : IProgress<T> {

        private readonly Action<T> _handler;

        public ActionProgress(Action<T> handler) {
            this._handler = handler;
        }

        public void Report(T value) => this._handler(value);
    }

    private sealed class FakePrintBackend : ISystemPrintBackend {

        public string? Failure { get; set; }

        public bool CancelInPrint { get; set; }

        public PrintBackendJob? Job { get; private set; }

        public string Name => "fake";

        public bool IsAvailable => true;

        public string AvailabilityDetail => "fake backend";

        public IReadOnlyList<PrinterInfo> ListPrinters() {
            return new[] {
                new PrinterInfo("Default Printer", true),
                new PrinterInfo("Second Printer", false),
            };
        }

        public PrinterInfo? GetDefaultPrinter() => new("Default Printer", true);

        public IReadOnlyList<PaperFormat> ListPaperFormats(string printerName) => PaperFormats.Standard;

        public PaperFormat GetDefaultPaperFormat(string printerName) => PaperFormats.A4;

        public PrintBackendResult Print(
            PrintBackendJob job,
            CancellationToken cancellationToken,
            IProgress<ArchiveProgress>? progress) {

            this.Job = job;
            if (this.CancelInPrint) {
                throw new OperationCanceledException();
            }
            if (this.Failure != null) {
                throw new InvalidOperationException(this.Failure);
            }
            return new PrintBackendResult("job-1");
        }
    }
}
