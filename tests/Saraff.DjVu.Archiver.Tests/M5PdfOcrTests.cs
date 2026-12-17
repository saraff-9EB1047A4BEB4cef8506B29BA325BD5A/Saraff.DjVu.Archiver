using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using PDFiumCore;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Pdf;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class M5PdfOcrTests {

    [SkippableFact]
    public void Pdf_ImportExport_RoundTripsPageCount() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "input.pdf");
        CreatePdf(pdf, "HELLO PDF", pages: 2);
        string archive = Path.Combine(temp.Root, "archive.djvu");

        ArchiveCreationResult imported = PdfArchiveService.CreateArchive(
            pdf,
            archive,
            new PdfRenderOptions { Dpi = 150 },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });

        Assert.Equal(2, imported.PageCount);
        Assert.Equal(2, ArchiveInspector.Read(archive).PageCount);
        using (DjVuDocument check = DjVuDocument.Open(archive)) {
            Assert.Equal(150, check.ReadPageInfo(0).Dpi);
        }

        string exported = Path.Combine(temp.Root, "export.pdf");
        using (FileStream stream = File.Create(exported)) {
            int count = SkiaPdfExporter.Export(archive, stream);
            Assert.Equal(2, count);
        }
        Assert.True(File.Exists(exported));
        Assert.Equal(2, PdfiumRasterizer.GetPageCount(exported));
    }

    [SkippableFact]
    public void Pdf_Export_PreservesDecodedPagePixels() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string png = Path.Combine(temp.Root, "page.png");
        WritePng(png, "HELLO PDF");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(png);
        const int dpi = 288; // One source pixel is exactly one quarter of a PDF point.
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Dpi = dpi, Lossless = true },
            });

        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Equal(dpi, document.ReadPageInfo(0).Dpi);
        DjVuBitmap source = document.RenderPage(0, new DjVuRenderOptions {
            PixelFormat = DjVuPixelFormat.Rgb24,
            ApplyInitialRotation = false,
        });
        using SKBitmap expected = SkiaPageImageEncoder.ToSkiaBitmap(source);

        string exported = Path.Combine(temp.Root, "export.pdf");
        using (FileStream stream = File.Create(exported)) {
            SkiaPdfExporter.Export(archive, stream, includeTextLayer: false);
        }

        using SKBitmap actual = PdfiumRasterizer.RenderPage(exported, 0, dpi);
        Assert.Equal(expected.Width, actual.Width);
        Assert.Equal(expected.Height, actual.Height);
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    [SkippableFact]
    public void Pdf_Export_WritesOutlineFromArchiveTree() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "Документы"));
        WritePng(Path.Combine(input, "Документы", "page-1.png"), "ONE");
        WritePng(Path.Combine(input, "Документы", "page-2.png"), "TWO");
        WritePng(Path.Combine(input, "cover.png"), "COVER");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });

        string exported = Path.Combine(temp.Root, "export.pdf");
        using (FileStream stream = File.Create(exported)) {
            int count = SkiaPdfExporter.Export(archive, stream);
            Assert.Equal(3, count);
        }

        IReadOnlyList<PdfBookmarkSnapshot> bookmarks = ReadPdfBookmarks(exported);
        PdfBookmarkSnapshot root = Assert.Single(bookmarks);
        Assert.Equal("input", root.Title);
        Assert.Equal(0, root.PageIndex);
        Assert.Equal(new[] { "Документы", "cover.png" }, root.Children.Select(item => item.Title));
        PdfBookmarkSnapshot documents = root.Children[0];
        Assert.Equal(0, documents.PageIndex);
        Assert.Equal(new[] { "page-1.png", "page-2.png" }, documents.Children.Select(item => item.Title));
        Assert.Equal(0, documents.Children[0].PageIndex);
        Assert.Equal(1, documents.Children[1].PageIndex);
        Assert.Equal(2, root.Children[1].PageIndex);
    }

    [SkippableFact]
    public void Pdf_Export_OutlineMapsSelectedPagesAndCanBeDisabled() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "Документы"));
        WritePng(Path.Combine(input, "Документы", "page-1.png"), "ONE");
        WritePng(Path.Combine(input, "Документы", "page-2.png"), "TWO");
        WritePng(Path.Combine(input, "cover.png"), "COVER");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });

        string subset = Path.Combine(temp.Root, "subset.pdf");
        using (FileStream stream = File.Create(subset)) {
            int count = SkiaPdfExporter.Export(archive, stream, pageIndices: new[] { 1 });
            Assert.Equal(1, count);
        }
        IReadOnlyList<PdfBookmarkSnapshot> bookmarks = ReadPdfBookmarks(subset);
        PdfBookmarkSnapshot root = Assert.Single(bookmarks);
        Assert.Null(root.PageIndex);
        PdfBookmarkSnapshot folder = Assert.Single(root.Children);
        Assert.Equal("Документы", folder.Title);
        Assert.Null(folder.PageIndex);
        PdfBookmarkSnapshot page = Assert.Single(folder.Children);
        Assert.Equal("page-2.png", page.Title);
        Assert.Equal(0, page.PageIndex);

        string withoutOutline = Path.Combine(temp.Root, "without-outline.pdf");
        using (FileStream stream = File.Create(withoutOutline)) {
            int count = SkiaPdfExporter.Export(archive, stream, includeOutline: false);
            Assert.Equal(3, count);
        }
        Assert.Empty(ReadPdfBookmarks(withoutOutline));
    }

    [SkippableFact]
    public void Pdf_Export_PreservesNestedBookmarksOfOrdinaryDjvuWithoutManifest() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "page-1.png"), "ONE");
        WritePng(Path.Combine(input, "page-2.png"), "TWO");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(input);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] bytes = File.ReadAllBytes(archive);
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            for (int i = 0; i < document.PageCount; i++) {
                var metadata = new Dictionary<string, string>(
                    document.GetPageMetadata(i),
                    StringComparer.Ordinal);
                metadata.Remove(ArchiveManifestSerializer.TreeMetadataKey);
                metadata.Remove(ArchiveManifestSerializer.PagePathMetadataKey);
                bytes = encoder.SetMetadata(bytes, i, metadata);
            }
        }
        bytes = encoder.SetBookmarks(bytes, new[] {
            new DjVuBookmark("Chapter", "#1", new[] {
                new DjVuBookmark("Section", "#2"),
            }),
            new DjVuBookmark("Site", "https://example.com/😀"),
        });
        File.WriteAllBytes(archive, bytes);
        ArchiveInfo archiveInfo = ArchiveInspector.Read(archive);
        Assert.False(archiveInfo.HasManifest);
        Assert.Equal(2, archiveInfo.OriginalBookmarks?.Count ?? 0);

        string exported = Path.Combine(temp.Root, "export.pdf");
        using (FileStream stream = File.Create(exported)) {
            int count = SkiaPdfExporter.Export(archive, stream, includeTextLayer: false);
            Assert.Equal(2, count);
        }

        IReadOnlyList<PdfBookmarkSnapshot> bookmarks = ReadPdfBookmarks(exported);
        PdfBookmarkSnapshot chapter = Assert.Single(bookmarks, item => item.Title == "Chapter");
        Assert.Equal(0, chapter.PageIndex);
        PdfBookmarkSnapshot section = Assert.Single(chapter.Children);
        Assert.Equal("Section", section.Title);
        Assert.Equal(1, section.PageIndex);
        Assert.Contains("https://example.com/%F0%9F%98%80", File.ReadAllText(exported, Encoding.Latin1));
    }

    [SkippableFact]
    public void Pdf_Export_MapsIndirectBookmarksByPageIds() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        IReadOnlyList<string> ids = DocumentAccess.GetIndirectPageIds(archive);
        Assert.Equal(2, ids.Count);

        string outline = Path.Combine(temp.Root, "outline.txt");
        File.WriteAllText(
            outline,
            "(bookmarks (\"Second\" \"#" + ids[1] + "\" (\"First\" \"#" + ids[0] + "\")) "
            + "(\"Site\" \"https://example.com/\"))");
        RunDjVuUsed(archive, temp.Root, "set-outline outline.txt");
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.True(info.IsIndirect);
        Assert.Equal(2, info.OriginalBookmarks?.Count ?? 0);

        string exported = Path.Combine(temp.Root, "export.pdf");
        using (FileStream stream = File.Create(exported)) {
            int count = SkiaPdfExporter.Export(archive, stream, includeTextLayer: false);
            Assert.Equal(2, count);
        }

        IReadOnlyList<PdfBookmarkSnapshot> bookmarks = ReadPdfBookmarks(exported);
        PdfBookmarkSnapshot second = Assert.Single(bookmarks, item => item.Title == "Second");
        Assert.Equal(1, second.PageIndex);
        PdfBookmarkSnapshot first = Assert.Single(second.Children);
        Assert.Equal("First", first.Title);
        Assert.Equal(0, first.PageIndex);
        Assert.Contains(bookmarks, item => item.Title == "Site");
    }

    [SkippableFact]
    public void Pdf_Export_OutlineInjectionHonorsCancellationBeforeCopying() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string png = Path.Combine(temp.Root, "page.png");
        WritePng(png, "PAGE");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(png);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });
        string basePdf = Path.Combine(temp.Root, "base.pdf");
        using (FileStream stream = File.Create(basePdf)) {
            SkiaPdfExporter.Export(archive, stream, includeTextLayer: false, includeOutline: false);
        }
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => PdfOutlineInjector.Apply(
            basePdf,
            output,
            new[] { new PdfOutlineEntry("Page", 0, null, Array.Empty<PdfOutlineEntry>()) },
            1,
            cancellation.Token));
        Assert.Equal(0, output.Length);
    }

    [SkippableFact]
    public void Pdf_Import_ExtractsExistingTextLayer() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "text.pdf");
        CreatePdf(pdf, "HELLO PDF", pages: 1);

        string archive = Path.Combine(temp.Root, "archive.djvu");
        PdfArchiveService.CreateArchive(
            pdf,
            archive,
            new PdfRenderOptions { Dpi = 150, TextMode = PdfTextMode.PdfText },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            string? text = document.GetPageTextInfo(0)?.Text;
            Assert.Contains("HELLO", text ?? "", StringComparison.OrdinalIgnoreCase);
        }

        string noTextArchive = Path.Combine(temp.Root, "no-text.djvu");
        PdfArchiveService.CreateArchive(
            pdf,
            noTextArchive,
            new PdfRenderOptions { Dpi = 150, TextMode = PdfTextMode.None },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });
        using (DjVuDocument document = DjVuDocument.Open(noTextArchive)) {
            Assert.True(string.IsNullOrWhiteSpace(document.GetPageTextInfo(0)?.Text));
        }
    }

    [SkippableFact]
    public void TextLayerWriter_CompatibilityMode_PreservesTextAndManifest() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "page.png"), "HELLO");
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });
        int width;
        int height;
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            DjVuPageInfo info = document.ReadPageInfo(0);
            width = info.Width;
            height = info.Height;
        }
        var text = new DjVuPageText(
            0,
            0,
            width,
            height,
            new[] {
                new DjVuTextLine(
                    10,
                    10,
                    width - 20,
                    height - 20,
                    new[] { new DjVuTextWord("HELLO", 10, 10, width - 20, height - 20) }),
            });

        ArchiveTextLayerWriteResult result = ArchiveTextLayerWriter.Apply(
            archive,
            new Dictionary<int, DjVuPageText> { [0] = text },
            forceCompatibilityMode: true);

        Assert.Equal(1, result.PageCount);
        ArchiveInfo infoAfter = ArchiveInspector.Read(archive);
        Assert.True(infoAfter.HasManifest);
        Assert.Single(infoAfter.Tree.EnumeratePages());
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            Assert.Contains("HELLO", document.GetPageTextInfo(0)?.Text ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    [SkippableFact]
    public void Pdf_ExportTextLayer_IsSearchable() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string png = Path.Combine(temp.Root, "page.png");
        using (var bitmap = new SKBitmap(600, 200))
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            using FileStream stream = File.Create(png);
            data.SaveTo(stream);
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(png);
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });
        int width;
        int height;
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            DjVuPageInfo info = document.ReadPageInfo(0);
            width = info.Width;
            height = info.Height;
        }
        var pageText = new DjVuPageText(
            0,
            0,
            width,
            height,
            new[] {
                new DjVuTextLine(
                    10,
                    10,
                    width - 20,
                    height - 20,
                    new[] { new DjVuTextWord("HELLO", 10, 10, width - 20, height - 20) }),
            });
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        File.WriteAllBytes(
            archive,
            encoder.SetPageText(File.ReadAllBytes(archive), 0, pageText));

        string withText = Path.Combine(temp.Root, "with-text.pdf");
        using (FileStream stream = File.Create(withText)) {
            SkiaPdfExporter.Export(archive, stream, includeTextLayer: true);
        }
        string noText = Path.Combine(temp.Root, "no-text.pdf");
        using (FileStream stream = File.Create(noText)) {
            SkiaPdfExporter.Export(archive, stream, includeTextLayer: false);
        }

        Assert.Contains("HELLO", PdfiumRasterizer.ExtractText(withText, 0), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("", PdfiumRasterizer.ExtractText(noText, 0));
    }

    [SkippableFact]
    public void Pdf_ImportSparsePages_RendersOnlySelected() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "input.pdf");
        CreatePdf(pdf, "PAGE", pages: 3);
        string archive = Path.Combine(temp.Root, "archive.djvu");

        ArchiveCreationResult imported = PdfArchiveService.CreateArchive(
            pdf,
            archive,
            new PdfRenderOptions { Dpi = 120, Pages = new[] { 1, 3 } },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });

        Assert.Equal(2, imported.PageCount);
    }

    [SkippableFact]
    public void Pdf_ImportUnsortedPages_KeepsTextOnMatchingPages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "input.pdf");
        CreatePdf(pdf, "PAGE", pages: 2);
        string archive = Path.Combine(temp.Root, "archive.djvu");

        PdfArchiveService.CreateArchive(
            pdf,
            archive,
            new PdfRenderOptions { Dpi = 120, Pages = new[] { 2, 1 }, TextMode = PdfTextMode.PdfText },
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
            });

        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Contains(
            "PAGE #1",
            document.GetPageTextInfo(0)?.Text ?? "",
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            "PAGE #2",
            document.GetPageTextInfo(1)?.Text ?? "",
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Pdf_RenderPage_DrawsFilledFormWidget() {
        using var temp = new TempDirectory();
        string pdf = Path.Combine(temp.Root, "form.pdf");
        CreatePdfWithFilledFormWidget(pdf);

        using SKBitmap bitmap = PdfiumRasterizer.RenderPage(pdf, 0, 72);

        Assert.Equal(400, bitmap.Width);
        Assert.Equal(220, bitmap.Height);
        SKColor widgetPixel = bitmap.GetPixel(150, 120);
        Assert.True(
            widgetPixel.Red > 200 && widgetPixel.Green < 50 && widgetPixel.Blue < 50,
            "Widget appearance was not rendered: " + widgetPixel);
        SKColor backgroundPixel = bitmap.GetPixel(10, 10);
        Assert.True(
            backgroundPixel.Red > 240 && backgroundPixel.Green > 240 && backgroundPixel.Blue > 240,
            "Page background changed: " + backgroundPixel);
    }

    [Fact]
    public void Ocr_CliStartInfo_UsesUtf8Encoding() {
        ProcessStartInfo startInfo = TesseractOcrEngine.CreateCliStartInfo(
            "page.png",
            "rus+eng",
            "tessdata");

        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.Equal(Encoding.UTF8, startInfo.StandardOutputEncoding);
        Assert.Equal(Encoding.UTF8, startInfo.StandardErrorEncoding);
    }

    [Fact]
    public void Ocr_ParseTsv_ParsesCyrillicText() {
        const string tsv =
            "level\tpage_num\tblock_num\tpar_num\tline_num\tword_num\tleft\ttop\twidth\theight\tconf\ttext\n"
            + "5\t1\t1\t1\t1\t1\t10\t20\t100\t30\t95.5\tПривет\n";

        OcrPage page = TesseractOcrEngine.ParseTsv(tsv);

        OcrLine line = Assert.Single(page.Lines);
        OcrWord word = Assert.Single(line.Words);
        Assert.Equal("Привет", word.Text);
        Assert.Equal(10, word.X);
        Assert.Equal(20, word.Y);
        Assert.Equal(100, word.Width);
        Assert.Equal(30, word.Height);
    }

    [SkippableFact]
    public void Ocr_EnsureLanguages_RejectsMissingModel() {
        string? tessdata;
        try {
            tessdata = TesseractOcrEngine.ResolveTessdata();
        } catch (DirectoryNotFoundException) {
            Skip.If(true, "tessdata is not available.");
            return;
        }
        TesseractOcrEngine.EnsureLanguages(tessdata, "eng");
        Assert.Throws<FileNotFoundException>(
            () => TesseractOcrEngine.EnsureLanguages(tessdata, "zzz_missing"));
    }

    [SkippableFact]
    public void Ocr_AddsTextLayerToArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        string? tessdata;
        try {
            tessdata = TesseractOcrEngine.ResolveTessdata();
        } catch (DirectoryNotFoundException) {
            Skip.If(true, "tessdata is not available.");
            return;
        }

        using var temp = new TempDirectory();
        string png = Path.Combine(temp.Root, "page.png");
        using (var bitmap = new SKBitmap(600, 200))
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint {
                Color = SKColors.Black,
                TextSize = 64,
                Typeface = SKTypeface.Default,
                IsAntialias = true,
            };
            canvas.DrawText("HELLO 123", 30, 120, paint);
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            using FileStream stream = File.Create(png);
            data.SaveTo(stream);
        }

        OcrPage recognized = new TesseractOcrEngine().RecognizePng(png, "eng", tessdata);
        Assert.NotEmpty(recognized.Lines);

        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(png);
        ImportPlan plan = ImportPlanner.Create(request);
        ArchiveCreator.Create(
            plan,
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });

        int count = ArchiveOcrService.Recognize(archive, new OcrOptions {
            Language = "eng",
            TessdataPath = tessdata,
            ReplaceExisting = true,
        });
        Assert.Equal(1, count);
        using DjVuDocument document = DjVuDocument.Open(archive);
        string? text = document.GetPageText(0);
        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.Contains("HELLO", text!, StringComparison.OrdinalIgnoreCase);
    }

    private sealed record PdfBookmarkSnapshot(
        string Title,
        int? PageIndex,
        IReadOnlyList<PdfBookmarkSnapshot> Children);

    private static IReadOnlyList<PdfBookmarkSnapshot> ReadPdfBookmarks(string path) {
        PdfiumRasterizer.GetPageCount(path);
        FpdfDocumentT? document = fpdfview.FPDF_LoadDocument(path, null);
        Assert.NotNull(document);
        try {
            return ReadPdfBookmarksCore(document!, null);
        } finally {
            fpdfview.FPDF_CloseDocument(document!);
        }
    }

    private static IReadOnlyList<PdfBookmarkSnapshot> ReadPdfBookmarksCore(
        FpdfDocumentT document,
        FpdfBookmarkT? parent) {

        var result = new List<PdfBookmarkSnapshot>();
        FpdfBookmarkT? bookmark = fpdf_doc.FPDFBookmarkGetFirstChild(document, parent!);
        int guard = 0;
        while (bookmark != null) {
            Assert.True(guard++ < 10000, "Bookmark hierarchy contains a cycle.");
            string title = ReadBookmarkTitle(bookmark);
            FpdfDestT? destination = fpdf_doc.FPDFBookmarkGetDest(document, bookmark);
            int? pageIndex = destination == null
                ? null
                : fpdf_doc.FPDFDestGetDestPageIndex(document, destination);
            if (pageIndex < 0) {
                pageIndex = null;
            }
            IReadOnlyList<PdfBookmarkSnapshot> children = ReadPdfBookmarksCore(document, bookmark);
            result.Add(new PdfBookmarkSnapshot(title, pageIndex, children));
            bookmark = fpdf_doc.FPDFBookmarkGetNextSibling(document, bookmark);
        }
        return result;
    }

    private static string ReadBookmarkTitle(FpdfBookmarkT bookmark) {
        ulong byteLength = fpdf_doc.FPDFBookmarkGetTitle(bookmark, IntPtr.Zero, 0);
        if (byteLength <= 2) {
            return "";
        }
        var buffer = new byte[checked((int)byteLength)];
        GCHandle handle = GCHandle.Alloc(buffer, GCHandleType.Pinned);
        try {
            fpdf_doc.FPDFBookmarkGetTitle(bookmark, handle.AddrOfPinnedObject(), byteLength);
        } finally {
            handle.Free();
        }
        int charCount = buffer.Length / 2;
        while (charCount > 0 && buffer[(charCount - 1) * 2] == 0 && buffer[(charCount - 1) * 2 + 1] == 0) {
            charCount--;
        }
        return Encoding.Unicode.GetString(buffer, 0, charCount * 2);
    }

    private static void RunDjVuUsed(string archive, string workingDirectory, params string[] commands) {
        string? tool = DjVuEnvironment.Probe().Tools
            .FirstOrDefault(item => item.Name == "djvused" && item.IsAvailable)?
            .Path;
        Assert.False(string.IsNullOrWhiteSpace(tool));
        var startInfo = new ProcessStartInfo(tool!) {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add(archive);
        startInfo.ArgumentList.Add("-s");
        startInfo.ArgumentList.Add("-e");
        startInfo.ArgumentList.Add(string.Join("; ", commands));
        using Process process = Process.Start(startInfo)!;
        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error + output);
    }

    private static string CreateIndirectArchive(TempDirectory temp, int pageCount) {
        string directory = Path.Combine(temp.Root, "archive-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[][] pages = new byte[pageCount][];
        for (int i = 0; i < pageCount; i++) {
            const int width = 64;
            const int height = 48;
            int stride = DjVuBitmap.GetStride(width, DjVuPixelFormat.BilevelMsb);
            var data = new byte[stride * height];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    if ((x / 3 + y / 2 + i) % 3 == 0) {
                        data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            pages[i] = encoder.EncodePage(
                new DjVuBitmap(width, height, stride, DjVuPixelFormat.BilevelMsb, data, 300),
                new DjVuEncodeOptions { Lossless = true });
        }
        DjVuIndirectDocumentResult result = encoder.EncodeIndirectDocument(
            directory,
            "archive.djvu",
            pages,
            new DjVuEncodeOptions());
        return result.DocumentPath;
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(600, 200);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 64,
            Typeface = SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 30, 120, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static void CreatePdfWithFilledFormWidget(string path) {
        const string appearance = "1 0 0 rg 0 0 200 100 re f";
        string[] objects = {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 220] "
                + "/Resources << /Font << /Helv 8 0 R >> >> /Contents 4 0 R /Annots [6 0 R] >>",
            "<< /Length 3 >>\nstream\nq Q\nendstream",
            "<< /Fields [6 0 R] /DR << /Font << /Helv 8 0 R >> >> /DA (/Helv 24 Tf 0 g) >>",
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Text1) /V (HELLO FIELD) "
                + "/Rect [50 50 250 150] /F 4 /P 3 0 R /DA (/Helv 24 Tf 0 g) "
                + "/AP << /N 7 0 R >> >>",
            "<< /Type /XObject /Subtype /Form /BBox [0 0 200 100] /Resources << >> /Length "
                + Encoding.ASCII.GetByteCount(appearance)
                + " >>\nstream\n" + appearance + "\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        var builder = new StringBuilder();
        builder.Append("%PDF-1.4\n");
        var offsets = new int[objects.Length];
        for (int i = 0; i < objects.Length; i++) {
            offsets[i] = Encoding.ASCII.GetByteCount(builder.ToString());
            builder.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        int xrefOffset = Encoding.ASCII.GetByteCount(builder.ToString());
        builder.Append("xref\n0 ").Append(objects.Length + 1).Append('\n');
        builder.Append("0000000000 65535 f \n");
        foreach (int offset in offsets) {
            builder.Append(offset.ToString("0000000000", CultureInfo.InvariantCulture))
                .Append(" 00000 n \n");
        }
        builder.Append("trailer\n<< /Size ").Append(objects.Length + 1)
            .Append(" /Root 1 0 R >>\nstartxref\n").Append(xrefOffset).Append("\n%%EOF\n");
        File.WriteAllText(path, builder.ToString(), Encoding.ASCII);
    }

    private static void CreatePdf(string path, string text, int pages) {
        using FileStream stream = File.Create(path);
        using SKDocument pdf = SKDocument.CreatePdf(stream);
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
