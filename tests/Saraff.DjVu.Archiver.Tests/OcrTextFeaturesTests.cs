using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Ocr;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using Xunit;

namespace Saraff.DjVu.Archiver.Tests;

[Collection("Localization")]
public sealed class OcrTextFeaturesTests {

    [Fact]
    public void LanguageManager_ListsAddsAndRemovesModels() {
        using var temp = new TempDirectory();
        string tessdata = Path.Combine(temp.Root, "tessdata");
        Directory.CreateDirectory(tessdata);
        File.WriteAllBytes(Path.Combine(tessdata, "eng.traineddata"), new byte[] { 1, 2, 3 });
        File.WriteAllBytes(Path.Combine(tessdata, "rus.traineddata"), new byte[] { 4, 5 });

        IReadOnlyList<OcrLanguageInfo> languages = OcrLanguageManager.ListLanguagesFromDirectory(tessdata);

        Assert.Equal(new[] { "eng", "rus" }, Array.ConvertAll(languages.ToArray(), item => item.Code));
        Assert.Equal("English", languages[0].Name);
        Assert.Equal("Russian", languages[1].Name);
        Assert.Equal("English (eng)", languages[0].DisplayName);
        Assert.True(OcrLanguageManager.IsInstalled("eng", tessdata));
        Assert.False(OcrLanguageManager.IsInstalled("deu", tessdata));

        string source = Path.Combine(temp.Root, "deu.traineddata");
        File.WriteAllBytes(source, new byte[] { 6, 7, 8, 9 });
        OcrLanguageInfo added = OcrLanguageManager.AddLanguage(source, tessdata);

        Assert.Equal("deu", added.Code);
        Assert.Equal("German", added.Name);
        Assert.True(File.Exists(added.FilePath));
        Assert.Equal(new byte[] { 6, 7, 8, 9 }, File.ReadAllBytes(added.FilePath));
        Assert.Equal(3, OcrLanguageManager.ListLanguagesFromDirectory(tessdata).Count);

        File.WriteAllBytes(source, new byte[] { 10 });
        Assert.Throws<IOException>(() => OcrLanguageManager.AddLanguage(source, tessdata));
        OcrLanguageManager.AddLanguage(source, tessdata, overwrite: true);
        Assert.Equal(new byte[] { 10 }, File.ReadAllBytes(Path.Combine(tessdata, "deu.traineddata")));

        string invalid = Path.Combine(temp.Root, "invalid.bin");
        File.WriteAllBytes(invalid, new byte[] { 1 });
        Assert.Throws<ArgumentException>(() => OcrLanguageManager.AddLanguage(invalid, tessdata));
        Assert.True(OcrLanguageManager.RemoveLanguage("deu", tessdata));
        Assert.False(OcrLanguageManager.RemoveLanguage("deu", tessdata));

        string created = Path.Combine(temp.Root, "created-tessdata");
        OcrLanguageManager.AddLanguage(source, created);
        Assert.True(File.Exists(Path.Combine(created, "deu.traineddata")));
    }

    [Fact]
    public void Ocr_MapPage_AppliesConfidenceThreshold() {
        var page = new OcrPage(new[] {
            new OcrLine(new[] {
                new OcrWord("LOW", 10, 10, 20, 10, 35.5f),
                new OcrWord("EDGE", 40, 10, 20, 10, 50f),
                new OcrWord("HIGH", 70, 10, 25, 10, 95f),
            }),
        });

        DjVuPageText filtered = ArchiveOcrService.MapPage(page, 200, 100, 200, 100, 50.0);
        DjVuTextLine line = Assert.Single(filtered.Lines);
        Assert.Equal(new[] { "EDGE", "HIGH" }, line.Words.Select(word => word.Text).ToArray());
        Assert.Equal(40, line.X);
        Assert.Equal(55, line.Width);

        DjVuPageText all = ArchiveOcrService.MapPage(page, 200, 100, 200, 100, 0);
        Assert.Equal(3, Assert.Single(all.Lines).Words.Count);

        DjVuPageText none = ArchiveOcrService.MapPage(page, 200, 100, 200, 100, 96);
        Assert.Empty(none.Lines);
    }

    [Fact]
    public void Ocr_Options_RejectsOutOfRangeConfidence() {
        Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveOcrService.Recognize(
            "missing.djvu",
            new OcrOptions { MinConfidence = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveOcrService.Recognize(
            "missing.djvu",
            new OcrOptions { MinConfidence = 101 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => ArchiveOcrService.Recognize(
            "missing.djvu",
            new OcrOptions { MinConfidence = double.NaN }));
    }

    [SkippableFact]
    public void ArchiveTextService_SearchesTextWithCoordinatesAndScope() {
        RequireTextEnvironment();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        ApplyTestText(archive, 0, "Hello world", "alpha");
        ApplyTestText(archive, 1, "HELLO beta", "gamma");

        IReadOnlyList<TextSearchMatch> matches = ArchiveTextService.Search(archive, "hello");
        Assert.Equal(2, matches.Count);
        TextSearchMatch first = matches[0];
        Assert.Equal(0, first.PageIndex);
        Assert.Equal("input/page-1.png", first.PagePath);
        Assert.Equal(0, first.LineIndex);
        Assert.Contains("Hello", first.Snippet);
        Assert.Equal(10, first.X);
        Assert.Equal(20, first.Y);
        Assert.Equal(40, first.Width);
        Assert.Equal(10, first.Height);
        Assert.Equal(1, matches[1].PageIndex);

        IReadOnlyList<TextSearchMatch> caseSensitive = ArchiveTextService.Search(
            archive,
            "Hello",
            new TextSearchOptions { CaseSensitive = true });
        TextSearchMatch onlyFirst = Assert.Single(caseSensitive);
        Assert.Equal(0, onlyFirst.PageIndex);

        Assert.Empty(ArchiveTextService.Search(
            archive,
            "ell",
            new TextSearchOptions { WholeWord = true }));
        Assert.Single(ArchiveTextService.Search(
            archive,
            "world",
            new TextSearchOptions { WholeWord = true }));

        IReadOnlyList<TextSearchMatch> secondPage = ArchiveTextService.Search(
            archive,
            "hello",
            new TextSearchOptions { PageIndices = new[] { 1 } });
        Assert.Equal(1, Assert.Single(secondPage).PageIndex);

        IReadOnlyList<TextSearchMatch> nodeOnly = ArchiveTextService.Search(
            archive,
            "beta",
            new TextSearchOptions { NodePath = "input/page-2.png" });
        Assert.Equal(1, Assert.Single(nodeOnly).PageIndex);

        Assert.Single(ArchiveTextService.Search(
            archive,
            "hello",
            new TextSearchOptions { MaxResults = 1 }));

        Assert.Throws<ArgumentException>(() => ArchiveTextService.Search(archive, " "));
        Assert.Throws<InvalidOperationException>(() => ArchiveTextService.Search(
            archive,
            "hello",
            new TextSearchOptions { NodePath = "missing" }));
    }

    [SkippableFact]
    public void ArchiveTextService_ExportsAndReadsPlainText() {
        RequireTextEnvironment();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        ApplyTestText(archive, 0, "Hello world", "alpha");
        ApplyTestText(archive, 1, "HELLO beta", "gamma");

        IReadOnlyList<ArchivePageText> pages = ArchiveTextService.ReadPages(archive);
        Assert.Equal(2, pages.Count);
        Assert.True(pages[0].HasTextLayer);
        Assert.Contains("Hello world", pages[0].Text);
        Assert.Equal("input/page-2.png", pages[1].PagePath);

        using var writer = new StringWriter();
        TextExportResult result = ArchiveTextService.Export(archive, writer);
        Assert.Equal(2, result.PageCount);
        Assert.Equal(2, result.ExportedPageCount);
        string text = writer.ToString();
        Assert.Contains("Hello world", text);
        Assert.Contains("HELLO beta", text);
        Assert.True(
            text.IndexOf("Hello world", StringComparison.Ordinal)
            < text.IndexOf("HELLO beta", StringComparison.Ordinal));

        using var headerWriter = new StringWriter();
        ArchiveTextService.Export(archive, headerWriter, new TextExportOptions {
            IncludePageHeaders = true,
        });
        string withHeaders = headerWriter.ToString();
        Assert.Contains("=== Страница 1: input/page-1.png ===", withHeaders);
        Assert.Contains("=== Страница 2: input/page-2.png ===", withHeaders);

        using var nodeWriter = new StringWriter();
        TextExportResult nodeResult = ArchiveTextService.Export(
            archive,
            nodeWriter,
            new TextExportOptions { NodePath = "input/page-2.png" });
        Assert.Equal(1, nodeResult.ExportedPageCount);
        Assert.DoesNotContain("Hello world", nodeWriter.ToString());
        Assert.Contains("HELLO beta", nodeWriter.ToString());

        using var multiNodeWriter = new StringWriter();
        TextExportResult multiNodeResult = ArchiveTextService.Export(
            archive,
            multiNodeWriter,
            new TextExportOptions {
                NodePaths = new[] { "input/page-2.png", "input/page-1.png" },
            });
        Assert.Equal(2, multiNodeResult.ExportedPageCount);
        string multiNodeText = multiNodeWriter.ToString();
        Assert.Contains("Hello world", multiNodeText);
        Assert.Contains("HELLO beta", multiNodeText);
        Assert.True(
            multiNodeText.IndexOf("Hello world", StringComparison.Ordinal)
            < multiNodeText.IndexOf("HELLO beta", StringComparison.Ordinal));

        string output = Path.Combine(temp.Root, "out", "text.txt");
        ArchiveTextService.ExportToFile(archive, output);
        Assert.True(File.Exists(output));
        string exported = File.ReadAllText(output, Encoding.UTF8);
        Assert.Contains("Hello world", exported);
        Assert.Contains("HELLO beta", exported);
    }

    [Fact]
    public void ArchiveTextService_ExportToFile_PreservesExistingOutputOnFailure() {
        using var temp = new TempDirectory();
        string output = Path.Combine(temp.Root, "existing.txt");
        File.WriteAllText(output, "original");
        string missingArchive = Path.Combine(temp.Root, "missing.djvu");

        Assert.ThrowsAny<Exception>(() => ArchiveTextService.ExportToFile(missingArchive, output));

        Assert.Equal("original", File.ReadAllText(output));
        Assert.Empty(Directory.EnumerateFiles(temp.Root, "*.tmp"));
    }

    [Fact]
    public void CliCommandBuilder_IncludesConfidenceAndTextCommands() {
        LocalizationManager.SetLanguage("ru", notify: false);
        string ocr = CliCommandBuilder.OcrCommand(
            "book.djvu",
            "input",
            "eng",
            null,
            replaceExisting: true,
            minConfidence: 72.5);
        Assert.Contains("--min-confidence 72.5", ocr);
        Assert.DoesNotContain("--no-replace", ocr);

        string export = CliCommandBuilder.ExportTextCommand("book.djvu", "input", "out.txt", includePageMarkers: true);
        Assert.Contains("dvfolio export-text book.djvu out.txt", export);
        Assert.Contains("--node input", export);
        Assert.Contains("--page-markers", export);

        string search = CliCommandBuilder.SearchTextCommand(
            "book.djvu",
            "input",
            "hello world",
            caseSensitive: true,
            wholeWord: true);
        Assert.Contains("dvfolio search book.djvu 'hello world'", search);
        Assert.Contains("--case-sensitive", search);
        Assert.Contains("--whole-word", search);
    }

    private static void RequireTextEnvironment() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
    }

    private static void ApplyTestText(string archive, int pageIndex, string firstLine, string secondLine) {
        int width;
        int height;
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            DjVuPageInfo info = document.ReadPageInfo(pageIndex);
            width = info.Width;
            height = info.Height;
        }
        var firstWords = new List<DjVuTextWord>();
        int x = 10;
        foreach (string word in firstLine.Split(' ')) {
            firstWords.Add(new DjVuTextWord(word, x, 20, 40, 10));
            x += 45;
        }
        var secondWords = new List<DjVuTextWord>();
        x = 10;
        foreach (string word in secondLine.Split(' ')) {
            secondWords.Add(new DjVuTextWord(word, x, 40, 40, 10));
            x += 45;
        }
        var text = new DjVuPageText(
            0,
            0,
            width,
            height,
            new[] {
                new DjVuTextLine(10, 20, Math.Max(1, width - 20), 10, firstWords),
                new DjVuTextLine(10, 40, Math.Max(1, width - 20), 10, secondWords),
            });
        ArchiveTextLayerWriter.Apply(
            archive,
            new Dictionary<int, DjVuPageText> { [pageIndex] = text });
    }
}
