using System;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using Saraff.DjVu.Tiff;
using Saraff.Tiff;
using Saraff.Tiff.Core;
using SkiaSharp;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ArchiveCreatorTests {

    [SkippableFact]
    public void Create_TwoTiffSources_ProducesTreeAndManifest() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "2024"));
        WriteBilevelTiff(Path.Combine(input, "2024", "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "2024", "page-10.tif"), 64, 48);
        string output = Path.Combine(temp.Root, "archive.djvu");

        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };

        ArchiveCreationResult result = ArchiveCreator.Create(plan, output, options);

        Assert.True(File.Exists(output));
        Assert.Equal(2, result.PageCount);
        ArchiveInfo info = ArchiveInspector.Read(output);
        Assert.True(info.HasManifest);
        Assert.Equal(2, info.PageCount);
        ArchiveFolder root = Assert.Single(info.Tree.Root.Children.OfType<ArchiveFolder>());
        Assert.Equal("input", root.Name);
        ArchiveFolder year = Assert.Single(root.Children.OfType<ArchiveFolder>());
        Assert.Equal("2024", year.Name);
        Assert.Equal(
            new[] { "page-2.tif", "page-10.tif" },
            year.Children.OfType<ArchivePage>().Select(page => page.Name));
        Assert.All(info.Tree.EnumeratePages(), page => Assert.False(string.IsNullOrEmpty(page.OriginalPath)));
    }

    [SkippableFact]
    public void Create_PngSource_ProducesPage() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string image = Path.Combine(temp.Root, "image.png");
        using (var bitmap = new SKBitmap(64, 48))
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black };
            canvas.DrawRect(8, 8, 48, 32, paint);
            using SKImage? encoded = SKImage.FromBitmap(bitmap);
            using SKData? data = encoded.Encode(SKEncodedImageFormat.Png, 100);
            using FileStream stream = File.Create(image);
            data.SaveTo(stream);
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(image);
        ImportPlan plan = ImportPlanner.Create(request);
        ArchiveCreationResult result = ArchiveCreator.Create(plan, archive, new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        });

        Assert.Equal(1, result.PageCount);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(1, info.PageCount);
        Assert.Equal("image.png", info.Tree.EnumeratePages().Single().Name);
    }

    [SkippableFact]
    public void Create_SkipsUnreadableImageAndRemovesItsEmptyFolders() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string input = Directory.CreateDirectory(Path.Combine(temp.Root, "input")).FullName;
        string badFolder = Directory.CreateDirectory(Path.Combine(input, "empty", "nested")).FullName;
        string badPath = Path.Combine(badFolder, "bad.jpg");
        File.WriteAllBytes(badPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
        string goodPath = Path.Combine(input, "good.png");
        using (var bitmap = new SKBitmap(32, 32)) {
            bitmap.Erase(SKColors.White);
            using SKImage image = SKImage.FromBitmap(bitmap);
            using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(goodPath, data.ToArray());
        }
        string output = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true, Recursive = true, PreserveHierarchy = true };
        request.Sources.Add(input);
        var prompted = new List<string>();

        ArchiveCreationResult result = ArchiveCreator.Create(ImportPlanner.Create(request), output,
            new ArchiveCreationOptions {
                ConfirmSkipImage = (path, _) => {
                    prompted.Add(path);
                    return true;
                },
            });

        Assert.Equal(badPath, Assert.Single(prompted));
        Assert.Equal(1, result.PageCount);
        Assert.Equal(1, result.SkippedSourceCount);
        Assert.Contains(result.Warnings, warning => warning.Contains(badPath, StringComparison.Ordinal));
        ArchiveInfo archive = ArchiveInspector.Read(output);
        Assert.Null(archive.Tree.FindFolder("input/empty"));
        ArchivePage page = Assert.Single(archive.Tree.EnumeratePages());
        Assert.Equal("input/good.png", page.Path);
        Assert.Equal(0, page.PageIndex);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void Create_UnreadableOnlySource_DoesNotOverwriteOutput(bool? skip) {
        using var temp = new TempDirectory();
        string badPath = Path.Combine(temp.Root, "bad.jpg");
        File.WriteAllBytes(badPath, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
        string output = Path.Combine(temp.Root, "archive.djvu");
        File.WriteAllText(output, "existing archive");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(badPath);
        var options = new ArchiveCreationOptions {
            ConfirmSkipImage = skip.HasValue ? (_, _) => skip.Value : null,
        };

        Exception? error = Record.Exception(() => ArchiveCreator.Create(ImportPlanner.Create(request), output, options));

        if (skip == null) {
            Assert.IsAssignableFrom<NotSupportedException>(error);
        } else if (skip.Value) {
            Assert.IsType<InvalidDataException>(error);
        } else {
            Assert.IsType<OperationCanceledException>(error);
        }
        Assert.Equal("existing archive", File.ReadAllText(output));
    }

    [SkippableFact]
    public void Create_ColorPngSource_ProducesPage() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string image = Path.Combine(temp.Root, "color.png");
        using (var bitmap = new SKBitmap(64, 48))
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using var red = new SKPaint { Color = SKColors.Red };
            using var blue = new SKPaint { Color = SKColors.Blue };
            canvas.DrawRect(8, 8, 20, 32, red);
            canvas.DrawRect(36, 8, 20, 32, blue);
            using SKImage? encoded = SKImage.FromBitmap(bitmap);
            using SKData? data = encoded.Encode(SKEncodedImageFormat.Png, 100);
            using FileStream stream = File.Create(image);
            data.SaveTo(stream);
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(image);
        ImportPlan plan = ImportPlanner.Create(request);
        ArchiveCreationResult result = ArchiveCreator.Create(plan, archive, new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = false, Quality = 75 },
        });

        Assert.Equal(1, result.PageCount);
        Assert.Equal(1, ArchiveInspector.Read(archive).PageCount);
    }

    [SkippableFact]
    public void CreateBatch_PerFolder_CreatesDocumentsInOutputDirectory() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "scans");
        Directory.CreateDirectory(Path.Combine(input, "2024", "01"));
        WriteBilevelTiff(Path.Combine(input, "root.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "2024", "cover.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "2024", "01", "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "2024", "01", "page-10.tif"), 64, 48);
        var request = new ImportRequest {
            Mode = ImportMode.PerFolder,
            IncludeRootFolder = true,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);
        string outputDirectory = Path.Combine(temp.Root, "out");
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };

        ArchiveBatchCreationResult result = ArchiveCreator.CreateBatch(
            batch,
            outputDirectory,
            options);

        Assert.Equal(3, result.Documents.Count);
        Assert.Equal(4, result.PageCount);
        Assert.True(File.Exists(Path.Combine(outputDirectory, "scans.djvu")));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "2024.djvu")));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "01.djvu")));
        ArchiveInfo month = ArchiveInspector.Read(Path.Combine(outputDirectory, "01.djvu"));
        Assert.Equal(2, month.PageCount);
        Assert.True(month.HasManifest);
        Assert.Equal(
            new[] { "scans/2024/01/page-2.tif", "scans/2024/01/page-10.tif" },
            month.Tree.EnumeratePages().Select(page => page.OriginalPath).ToArray());
    }

    [SkippableFact]
    public void CreateBatch_ExistingOutput_IsNotOverwrittenWithoutPermission() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "page.png"), "PAGE");
        string outputDirectory = Path.Combine(temp.Root, "out");
        Directory.CreateDirectory(outputDirectory);
        string existing = Path.Combine(outputDirectory, "page.djvu");
        File.WriteAllText(existing, "existing archive");
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.ThrowsAny<IOException>(() => ArchiveCreator.CreateBatch(
            batch,
            outputDirectory,
            new ArchiveCreationOptions {
                AllowOverwrite = false,
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            }));
        Assert.Equal("existing archive", File.ReadAllText(existing));
    }

    [SkippableFact]
    public void CreateBatch_SkipsUnreadableDocumentAndContinues() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "good.png"), "GOOD");
        string bad = Path.Combine(input, "bad.jpg");
        File.WriteAllBytes(bad, new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
        string outputDirectory = Path.Combine(temp.Root, "out");
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        ArchiveBatchCreationResult result = ArchiveCreator.CreateBatch(
            batch,
            outputDirectory,
            new ArchiveCreationOptions {
                AllowOverwrite = false,
                ConfirmSkipImage = (_, _) => true,
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            });

        Assert.Single(result.Documents);
        Assert.Equal(1, result.PageCount);
        Assert.Equal(1, result.SkippedSourceCount);
        Assert.Contains(result.Warnings, warning => warning.Contains(bad, StringComparison.Ordinal));
        Assert.True(File.Exists(Path.Combine(outputDirectory, "good.djvu")));
        Assert.False(File.Exists(Path.Combine(outputDirectory, "bad.djvu")));
    }

    [SkippableFact]
    public void CreateBatch_FailedDocument_RestoresReplacedOutput() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WritePng(Path.Combine(input, "a.png"), "A");
        File.WriteAllBytes(Path.Combine(input, "b.jpg"), new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 });
        string outputDirectory = Path.Combine(temp.Root, "out");
        Directory.CreateDirectory(outputDirectory);
        string existing = Path.Combine(outputDirectory, "a.djvu");
        File.WriteAllText(existing, "original archive");
        var request = new ImportRequest {
            Mode = ImportMode.PerFile,
            IncludeRootFolder = false,
            Recursive = true,
        };
        request.Sources.Add(input);
        ImportBatchPlan batch = ImportPlanner.CreateBatch(request);

        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveCreator.CreateBatch(
            batch,
            outputDirectory,
            new ArchiveCreationOptions {
                AllowOverwrite = true,
                ConfirmSkipImage = (_, _) => false,
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            }));
        Assert.Equal("original archive", File.ReadAllText(existing));
        Assert.Empty(Directory.GetFiles(outputDirectory, "*.bak"));
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(300, 100);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 48,
            Typeface = SKTypeface.Default,
        };
        canvas.DrawText(text, 20, 70, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    [SkippableFact]
    public void Create_PreCancelled_LeavesNoOutput() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page.tif"), 64, 48);
        string output = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => ArchiveCreator.Create(
            plan,
            output,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            },
            cancellation.Token));

        Assert.False(File.Exists(output));
    }

    [SkippableFact]
    public void Create_ReportsProgress() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        string output = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        var reports = new List<ArchiveProgress>();

        ArchiveCreator.Create(
            plan,
            output,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Lossless = true },
            },
            progress: new ListProgress<ArchiveProgress>(reports));

        Assert.NotEmpty(reports);
        Assert.All(reports, report => Assert.True(report.Current <= report.Total || report.Total == 0));
        Assert.Contains(reports, report => report.Stage == "pages" && report.Current == report.Total);
    }

    [SkippableFact]
    public void Create_MultiPageTiff_ExpandsTreePages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "book.tif"), 64, 48, pages: 2);
        string output = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);

        ArchiveCreationResult result = ArchiveCreator.Create(plan, output, new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        });

        Assert.Equal(2, result.PageCount);
        ArchiveInfo info = ArchiveInspector.Read(output);
        ArchiveFolder root = Assert.Single(info.Tree.Root.Children.OfType<ArchiveFolder>());
        ArchivePage[] pages = root.Children.OfType<ArchivePage>().ToArray();
        Assert.Equal(new[] { "book.tif", "book (2).tif" }, pages.Select(page => page.Name));
    }

    [SkippableFact]
    public void Editor_CreatesFolderAddsRenamesMovesAndRemovesPages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "2024"));
        WriteBilevelTiff(Path.Combine(input, "2024", "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "2024", "page-2.tif"), 64, 48);
        string newPage = Path.Combine(temp.Root, "new-page.tif");
        WriteBilevelTiff(newPage, 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(plan, archive, options);

        ArchiveEditor.CreateFolder(archive, "input/2024/extra", options);
        ArchiveInfo afterFolder = ArchiveInspector.Read(archive);
        Assert.NotNull(afterFolder.Tree.FindFolder("input/2024/extra"));
        Assert.Equal(2, afterFolder.PageCount);

        ArchiveEditor.AddPages(archive, new[] { newPage }, "input/2024/extra", options: options);
        ArchiveInfo afterAdd = ArchiveInspector.Read(archive);
        Assert.Equal(3, afterAdd.PageCount);
        Assert.NotNull(afterAdd.Tree.FindPage("input/2024/extra/new-page.tif"));

        ArchiveEditor.Rename(archive, "input/2024/extra/new-page.tif", "renamed.tif", options);
        ArchiveInfo afterRename = ArchiveInspector.Read(archive);
        Assert.NotNull(afterRename.Tree.FindPage("input/2024/extra/renamed.tif"));
        ExtractionPlan renamedPlan = ExtractionPlanner.Create(new ExtractionRequest {
            Tree = afterRename.Tree,
            DestinationRoot = Path.Combine(temp.Root, "renamed"),
            RestoreOriginalPaths = true,
        });
        Assert.Contains(renamedPlan.Items, item => item.RelativeOutputPath == "input/2024/extra/renamed.tif");

        ArchiveEditor.Move(archive, "input/2024/extra/renamed.tif", "input/2024", options);
        ArchiveInfo afterMove = ArchiveInspector.Read(archive);
        Assert.NotNull(afterMove.Tree.FindPage("input/2024/renamed.tif"));

        ArchiveEditor.MoveRelative(
            archive,
            "input/2024/renamed.tif",
            "input/2024",
            beforePath: "input/2024/page-1.tif",
            afterPath: null,
            options);
        ArchiveInfo afterReorder = ArchiveInspector.Read(archive);
        Assert.Equal("renamed.tif", afterReorder.Tree.EnumeratePages().First().Name);

        ArchiveEditor.Remove(archive, "input/2024/extra", options: options);
        ArchiveInfo afterRemoveFolder = ArchiveInspector.Read(archive);
        Assert.Null(afterRemoveFolder.Tree.FindFolder("input/2024/extra"));

        ArchiveEditor.Remove(archive, "input/2024/renamed.tif", options: options);
        ArchiveInfo afterRemovePage = ArchiveInspector.Read(archive);
        Assert.Equal(2, afterRemovePage.PageCount);
    }

    [SkippableFact]
    public void Editor_CreateFolderPlacesFoldersBeforePages_AndMoveManyMovesPagesTogether() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-3.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false, PreserveHierarchy = false };
        request.Sources.Add(Path.Combine(input, "page-1.tif"));
        request.Sources.Add(Path.Combine(input, "page-2.tif"));
        request.Sources.Add(Path.Combine(input, "page-3.tif"));
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        ArchiveEditor.CreateFolder(archive, "root-folder", options);
        ArchiveInfo afterRootFolder = ArchiveInspector.Read(archive);
        Assert.Equal(ArchiveNodeKind.Folder, afterRootFolder.Tree.Root.Children[0].Kind);
        Assert.Equal("root-folder", afterRootFolder.Tree.Root.Children[0].Name);
        Assert.All(
            afterRootFolder.Tree.Root.Children.Skip(1),
            child => Assert.Equal(ArchiveNodeKind.Page, child.Kind));

        ArchiveEditor.MoveMany(
            archive,
            new[] { "page-1.tif", "page-3.tif" },
            "root-folder",
            options: options);
        ArchiveInfo afterMove = ArchiveInspector.Read(archive);
        ArchiveFolder folder = Assert.IsType<ArchiveFolder>(afterMove.Tree.FindFolder("root-folder"));
        Assert.Equal(
            new[] { "page-1.tif", "page-3.tif" },
            folder.Children.Select(child => child.Name));
        Assert.Equal(new[] { "page-2.tif" }, afterMove.Tree.Root.Children.OfType<ArchivePage>().Select(page => page.Name));
        Assert.Equal(3, afterMove.PageCount);
    }

    [SkippableFact]
    public void Editor_MoveFolderIntoFolderWithPages_PlacesFolderBeforePages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-3.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false, PreserveHierarchy = false };
        request.Sources.Add(Path.Combine(input, "page-1.tif"));
        request.Sources.Add(Path.Combine(input, "page-2.tif"));
        request.Sources.Add(Path.Combine(input, "page-3.tif"));
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        ArchiveEditor.CreateFolder(archive, "dest", options);
        ArchiveEditor.CreateFolder(archive, "source", options);
        ArchiveEditor.Move(archive, "page-1.tif", "dest", options);
        ArchiveEditor.Move(archive, "source", "dest", options);

        ArchiveInfo afterMove = ArchiveInspector.Read(archive);
        ArchiveFolder dest = Assert.IsType<ArchiveFolder>(afterMove.Tree.FindFolder("dest"));
        Assert.Equal(
            new[] { "source", "page-1.tif" },
            dest.Children.Select(child => child.Name));
        Assert.Equal(ArchiveNodeKind.Folder, dest.Children[0].Kind);
        Assert.Equal(ArchiveNodeKind.Page, dest.Children[1].Kind);

        ArchiveEditor.MoveRelative(
            archive,
            "dest/source",
            "",
            beforePath: null,
            afterPath: "page-2.tif",
            options);
        ArchiveInfo afterRootMove = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "dest", "source", "page-2.tif", "page-3.tif" },
            afterRootMove.Tree.Root.Children.Select(child => child.Name));
        Assert.Equal(ArchiveNodeKind.Folder, afterRootMove.Tree.Root.Children[1].Kind);
    }

    [SkippableFact]
    public void Editor_MoveManyFoldersAndPages_PlacesFoldersBeforePages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-3.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false, PreserveHierarchy = false };
        request.Sources.Add(Path.Combine(input, "page-1.tif"));
        request.Sources.Add(Path.Combine(input, "page-2.tif"));
        request.Sources.Add(Path.Combine(input, "page-3.tif"));
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        ArchiveEditor.CreateFolder(archive, "dest", options);
        ArchiveEditor.CreateFolder(archive, "dest/source", options);
        ArchiveEditor.MoveMany(
            archive,
            new[] { "dest/source", "page-3.tif" },
            "",
            beforePath: null,
            afterPath: "page-1.tif",
            options);

        ArchiveInfo afterMove = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "dest", "source", "page-1.tif", "page-3.tif", "page-2.tif" },
            afterMove.Tree.Root.Children.Select(child => child.Name));
        Assert.Equal(ArchiveNodeKind.Folder, afterMove.Tree.Root.Children[1].Kind);
        Assert.Equal(3, afterMove.PageCount);
    }

    [SkippableFact]
    public void Editor_AddPagesFromFolderIntoFolderWithPages_PlacesFolderBeforePages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        string extraFolder = Path.Combine(temp.Root, "extra");
        Directory.CreateDirectory(Path.Combine(extraFolder, "nested"));
        WriteBilevelTiff(Path.Combine(extraFolder, "nested", "added.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false, PreserveHierarchy = false };
        request.Sources.Add(Path.Combine(input, "page-1.tif"));
        request.Sources.Add(Path.Combine(input, "page-2.tif"));
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        ArchiveEditor.CreateFolder(archive, "dest", options);
        ArchiveEditor.Move(archive, "page-1.tif", "dest", options);
        ArchiveEditor.AddPages(archive, new[] { extraFolder }, "dest", options: options);

        ArchiveInfo afterAdd = ArchiveInspector.Read(archive);
        ArchiveFolder dest = Assert.IsType<ArchiveFolder>(afterAdd.Tree.FindFolder("dest"));
        Assert.Equal(
            new[] { "nested", "page-1.tif" },
            dest.Children.Select(child => child.Name));
        Assert.Equal(ArchiveNodeKind.Folder, dest.Children[0].Kind);
        ArchiveFolder nested = Assert.IsType<ArchiveFolder>(dest.Children[0]);
        Assert.Equal(new[] { "added.tif" }, nested.Children.Select(child => child.Name));
        Assert.Equal(3, afterAdd.PageCount);
    }

    [SkippableFact]
    public void Editor_RemoveFolderKeepPages_HandlesNestedFolders() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "a", "b"));
        WriteBilevelTiff(Path.Combine(input, "a", "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "a", "b", "page-2.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        ArchiveEditor.Remove(archive, "input/a", keepPages: true, options: options);

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Equal(2, info.PageCount);
        Assert.Null(info.Tree.FindFolder("input/a"));
        Assert.NotNull(info.Tree.FindPage("input/page-1.tif"));
        Assert.NotNull(info.Tree.FindPage("input/page-2.tif"));
    }

    [SkippableFact]
    public void Editor_PreservesExternalBookmarks() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] bytes = encoder.SetBookmarks(
            File.ReadAllBytes(archive),
            new[] {
                new DjVuBookmark("Page 1", "#1"),
                new DjVuBookmark("External", "https://example.com", new[] {
                    new DjVuBookmark("Child", "https://example.com/child"),
                }),
            });
        File.WriteAllBytes(archive, bytes);

        ArchiveEditor.Rename(archive, "input/page.tif", "renamed.tif", options);

        using DjVuDocument document = DjVuDocument.Open(archive);
        IReadOnlyList<DjVuBookmark> bookmarks = document.GetBookmarks();
        DjVuBookmark preserved = Assert.Single(
            bookmarks,
            bookmark => bookmark.Title == ArchiveOutlineBuilder.PreservedBookmarksTitle);
        Assert.Contains(preserved.Children, bookmark => bookmark.Title == "External");
        Assert.Contains(
            preserved.Children,
            bookmark => bookmark.Children.Any(child => child.Title == "Child"));
    }

    [SkippableFact]
    public void Inspector_FallsBackToPagePathsWhenManifestIsInvalid() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        Dictionary<string, string> pageMetadata;
        byte[] bytes;
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            pageMetadata = new Dictionary<string, string>(
                document.GetPageMetadata(0),
                StringComparer.Ordinal);
            bytes = File.ReadAllBytes(archive);
        }
        pageMetadata[ArchiveManifestSerializer.TreeMetadataKey] = "{not-json";
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        File.WriteAllBytes(archive, encoder.SetMetadata(bytes, 0, pageMetadata));

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.False(info.HasManifest);
        Assert.Equal(2, info.PageCount);
        Assert.NotEmpty(info.Warnings ?? Array.Empty<string>());
        Assert.NotNull(info.Tree.FindPage("input/page-1.tif"));
        Assert.NotNull(info.Tree.FindPage("input/page-2.tif"));
    }

    [SkippableFact]
    public void Editor_AddFolderPreservesHierarchy() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "2024"));
        WriteBilevelTiff(Path.Combine(input, "2024", "base.tif"), 64, 48);
        string added = Path.Combine(temp.Root, "added");
        Directory.CreateDirectory(Path.Combine(added, "sub"));
        WriteBilevelTiff(Path.Combine(added, "sub", "child.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(plan, archive, options);

        ArchiveEditor.AddPages(archive, new[] { added }, "input/2024", options: options);

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.NotNull(info.Tree.FindFolder("input/2024/sub"));
        Assert.NotNull(info.Tree.FindPage("input/2024/sub/child.tif"));
        Assert.Equal(2, info.PageCount);
    }

    [SkippableFact]
    public void Extract_RasterFormats_ProduceImages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(plan, archive, options);
        ArchiveInfo info = ArchiveInspector.Read(archive);

        (ArchiveExtractionFormat Format, string Extension)[] formats = {
            (ArchiveExtractionFormat.PngImage, ".png"),
            (ArchiveExtractionFormat.JpegImage, ".jpg"),
            (ArchiveExtractionFormat.BmpImage, ".bmp"),
            (ArchiveExtractionFormat.WebPImage, ".webp"),
        };
        foreach ((ArchiveExtractionFormat format, string extension) in formats) {
            string destination = Path.Combine(temp.Root, format.ToString());
            ExtractionPlan extraction = ExtractionPlanner.Create(new ExtractionRequest {
                Tree = info.Tree,
                DestinationRoot = destination,
                OutputExtension = extension,
            });
            ArchiveExtractionResult result = ArchiveExtractor.Extract(
                info,
                extraction,
                format,
                DjVuEnvironment.CreateEncoderOptions());
            Assert.Equal(1, result.FileCount);
            string file = Path.Combine(destination, "page" + extension);
            Assert.True(File.Exists(file));
            using SKBitmap? bitmap = SKBitmap.Decode(file);
            Assert.NotNull(bitmap);
            Assert.True(bitmap!.Width > 0 && bitmap.Height > 0);
        }
    }

    [SkippableFact]
    public void Extract_DjVuPages_RestoresPaths() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(Path.Combine(input, "2024"));
        WriteBilevelTiff(Path.Combine(input, "2024", "page.tif"), 64, 48);
        string output = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true };
        request.Sources.Add(input);
        ImportPlan plan = ImportPlanner.Create(request);
        ArchiveCreator.Create(plan, output, new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        });

        ArchiveInfo info = ArchiveInspector.Read(output);
        string destination = Path.Combine(temp.Root, "restore");
        ExtractionPlan extraction = ExtractionPlanner.Create(new ExtractionRequest {
            Tree = info.Tree,
            DestinationRoot = destination,
            NodePath = "input/2024",
            OutputExtension = ".djvu",
        });
        ArchiveExtractionResult result = ArchiveExtractor.Extract(
            info,
            extraction,
            ArchiveExtractionFormat.DjVuPage,
            DjVuEnvironment.CreateEncoderOptions());

        Assert.Equal(1, result.FileCount);
        string extracted = Path.Combine(destination, "input", "2024", "page.djvu");
        Assert.True(File.Exists(extracted));
        using DjVuDocument page = DjVuDocument.Open(extracted);
        Assert.Equal(1, page.PageCount);
    }

    [SkippableFact]
    public void Inspector_InterleavedPathsFallback_PreservesPhysicalOrderAndSurvivesEditing() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "book.tif"), 64, 48, pages: 3);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = false };
        request.Sources.Add(input);
        var options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);

        byte[][] before = RenderAllPages(archive);

        var pageMetadata = new List<Dictionary<string, string>>();
        using (DjVuDocument document = DjVuDocument.Open(archive)) {
            for (int i = 0; i < document.PageCount; i++) {
                pageMetadata.Add(new Dictionary<string, string>(
                    document.GetPageMetadata(i),
                    StringComparer.Ordinal));
            }
        }
        string[] paths = { "A/1.tif", "B/2.tif", "A/3.tif" };
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] bytes = File.ReadAllBytes(archive);
        for (int i = 0; i < paths.Length; i++) {
            pageMetadata[i][ArchiveManifestSerializer.PagePathMetadataKey] = paths[i];
            if (i == 0) {
                pageMetadata[i][ArchiveManifestSerializer.TreeMetadataKey] = "{not-json";
            }
            bytes = encoder.SetMetadata(bytes, i, pageMetadata[i]);
        }
        File.WriteAllBytes(archive, bytes);

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.False(info.HasManifest);
        Assert.NotEmpty(info.Warnings ?? Array.Empty<string>());
        ArchivePage[] pages = info.Tree.EnumeratePages().ToArray();
        Assert.Equal(paths, pages.Select(page => page.OriginalPath));
        Assert.Equal(new[] { 0, 1, 2 }, pages.Select(page => page.PageIndex));
        Assert.Equal(pages.Length, pages.Select(page => page.Name).Distinct().Count());

        ArchivePage third = info.Tree.FindPageByOriginalPath("A/3.tif")!;
        ArchiveEditor.Rename(archive, third.Path, "renamed.tif", options);

        ArchiveInfo edited = ArchiveInspector.Read(archive);
        Assert.True(edited.HasManifest);
        ArchivePage[] editedPages = edited.Tree.EnumeratePages().ToArray();
        Assert.Equal(
            new[] { "A/1.tif", "B/2.tif", "renamed.tif" },
            editedPages.Select(page => page.OriginalPath));
        byte[][] after = RenderAllPages(archive);
        Assert.Equal(before.Length, after.Length);
        for (int i = 0; i < before.Length; i++) {
            Assert.Equal(Convert.ToBase64String(before[i]), Convert.ToBase64String(after[i]));
        }
    }

    [SkippableFact]
    public void Editor_Move_RemapsPreservedBookmarksRecursively() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        var initial = new[] {
            new DjVuBookmark("CustomFirst", "#1"),
            new DjVuBookmark("CustomSecond", "#2"),
            new DjVuBookmark("CustomThird", "#3", new[] {
                new DjVuBookmark("NestedThird", "#3"),
                new DjVuBookmark("External", "https://example.com", new[] {
                    new DjVuBookmark("ExternalThird", "#3"),
                }),
            }),
            new DjVuBookmark("ExternalOnly", "https://example.com/only"),
        };
        string archive = CreateThreePageArchiveWithBookmarks(temp, initial, out ArchiveCreationOptions options);

        ArchiveEditor.MoveRelative(
            archive,
            "input/page-3.tif",
            "input",
            beforePath: "input/page-1.tif",
            afterPath: null,
            options);

        IReadOnlyList<DjVuBookmark> bookmarks = ReadBookmarks(archive);
        Assert.Equal("#2", FindBookmark(bookmarks, "CustomFirst")!.Target);
        Assert.Equal("#3", FindBookmark(bookmarks, "CustomSecond")!.Target);
        DjVuBookmark third = FindBookmark(bookmarks, "CustomThird")!;
        Assert.Equal("#1", third.Target);
        Assert.Equal("#1", FindBookmark(third.Children, "NestedThird")!.Target);
        DjVuBookmark external = FindBookmark(third.Children, "External")!;
        Assert.Equal("https://example.com", external.Target);
        Assert.Equal("#1", FindBookmark(external.Children, "ExternalThird")!.Target);
        Assert.Equal("https://example.com/only", FindBookmark(bookmarks, "ExternalOnly")!.Target);
    }

    [SkippableFact]
    public void Editor_AddPages_RemapsPreservedBookmarks() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        var initial = new[] {
            new DjVuBookmark("CustomFirst", "#1"),
            new DjVuBookmark("CustomSecond", "#2"),
            new DjVuBookmark("CustomThird", "#3", new[] {
                new DjVuBookmark("NestedThird", "#3"),
            }),
        };
        string archive = CreateThreePageArchiveWithBookmarks(temp, initial, out ArchiveCreationOptions options);
        string newPage = Path.Combine(temp.Root, "new-page.tif");
        WriteBilevelTiff(newPage, 64, 48);

        ArchiveEditor.AddPages(
            archive,
            new[] { newPage },
            beforePagePath: "input/page-2.tif",
            options: options);

        IReadOnlyList<DjVuBookmark> bookmarks = ReadBookmarks(archive);
        Assert.Equal("#1", FindBookmark(bookmarks, "CustomFirst")!.Target);
        Assert.Equal("#3", FindBookmark(bookmarks, "CustomSecond")!.Target);
        DjVuBookmark third = FindBookmark(bookmarks, "CustomThird")!;
        Assert.Equal("#4", third.Target);
        Assert.Equal("#4", FindBookmark(third.Children, "NestedThird")!.Target);
    }

    [SkippableFact]
    public void Editor_Remove_RemapsAndDropsPreservedBookmarks() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.CanExtractPages, "djvused is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        var initial = new[] {
            new DjVuBookmark("CustomFirst", "#1"),
            new DjVuBookmark("CustomSecond", "#2", new[] {
                new DjVuBookmark("NestedSecond", "#2"),
            }),
            new DjVuBookmark("CustomThird", "#3", new[] {
                new DjVuBookmark("NestedThird", "#3"),
            }),
            new DjVuBookmark("ExternalContainer", "https://example.com/container", new[] {
                new DjVuBookmark("ContainerSecond", "#2"),
                new DjVuBookmark("ContainerThird", "#3"),
            }),
            new DjVuBookmark("ExternalOnly", "https://example.com/only"),
        };
        string archive = CreateThreePageArchiveWithBookmarks(temp, initial, out ArchiveCreationOptions options);

        ArchiveEditor.Remove(archive, "input/page-2.tif", options: options);

        IReadOnlyList<DjVuBookmark> bookmarks = ReadBookmarks(archive);
        Assert.Equal("#1", FindBookmark(bookmarks, "CustomFirst")!.Target);
        Assert.Null(FindBookmark(bookmarks, "CustomSecond"));
        Assert.Null(FindBookmark(bookmarks, "NestedSecond"));
        DjVuBookmark third = FindBookmark(bookmarks, "CustomThird")!;
        Assert.Equal("#2", third.Target);
        Assert.Equal("#2", FindBookmark(third.Children, "NestedThird")!.Target);
        DjVuBookmark container = FindBookmark(bookmarks, "ExternalContainer")!;
        Assert.Equal("https://example.com/container", container.Target);
        Assert.Null(FindBookmark(container.Children, "ContainerSecond"));
        Assert.Equal("#2", FindBookmark(container.Children, "ContainerThird")!.Target);
        Assert.Equal("https://example.com/only", FindBookmark(bookmarks, "ExternalOnly")!.Target);
    }

    private static string CreateThreePageArchiveWithBookmarks(
        TempDirectory temp,
        IReadOnlyList<DjVuBookmark> bookmarks,
        out ArchiveCreationOptions options) {

        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        WriteBilevelTiff(Path.Combine(input, "page-1.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-2.tif"), 64, 48);
        WriteBilevelTiff(Path.Combine(input, "page-3.tif"), 64, 48);
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest { IncludeRootFolder = true, Recursive = true };
        request.Sources.Add(input);
        options = new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, options);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[] bytes = encoder.SetBookmarks(File.ReadAllBytes(archive), bookmarks);
        File.WriteAllBytes(archive, bytes);
        return archive;
    }

    private static byte[][] RenderAllPages(string archive) {
        using DjVuDocument document = DjVuDocument.Open(archive);
        var result = new byte[document.PageCount][];
        for (int i = 0; i < result.Length; i++) {
            DjVuBitmap bitmap = document.RenderPage(i, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
            });
            result[i] = bitmap.Data.ToArray();
        }
        return result;
    }

    private static IReadOnlyList<DjVuBookmark> ReadBookmarks(string archive) {
        using DjVuDocument document = DjVuDocument.Open(archive);
        return document.GetBookmarks();
    }

    private static DjVuBookmark? FindBookmark(IEnumerable<DjVuBookmark> bookmarks, string title) {
        foreach (DjVuBookmark bookmark in bookmarks) {
            if (string.Equals(bookmark.Title, title, StringComparison.Ordinal)) {
                return bookmark;
            }
            DjVuBookmark? nested = FindBookmark(bookmark.Children, title);
            if (nested != null) {
                return nested;
            }
        }
        return null;
    }

    private sealed class ListProgress<T> : IProgress<T> {

        private readonly List<T> _items;

        public ListProgress(List<T> items) {
            this._items = items;
        }

        public void Report(T value) {
            this._items.Add(value);
        }
    }

    private static void WriteBilevelTiff(string path, int width, int height, int pages = 1) {
        var options = new DjVuToTiffOptions { Compression = TiffCompression.CCITTFAX4 };
        using FileStream stream = File.Create(path);
        using TiffWriter writer = TiffWriter.Create(stream, new TiffWriterOptions {
            LeaveOpen = false,
            Codecs = options.Codecs,
        });
        TiffHandle owner = writer.WriteHeader();
        for (int page = 0; page < pages; page++) {
            int stride = DjVuBitmap.GetStride(width, DjVuPixelFormat.BilevelMsb);
            var data = new byte[stride * height];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    if ((x / 3 + y / 2 + page) % 3 == 0) {
                        data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }

            var context = new TiffCodecContext(
                TiffByteOrder.LittleEndian,
                new Dictionary<TiffTags, object> {
                    [TiffTags.ImageWidth] = width,
                    [TiffTags.ImageLength] = height,
                    [TiffTags.BitsPerSample] = new[] { 1 },
                    [TiffTags.SamplesPerPixel] = 1,
                    [TiffTags.PlanarConfiguration] = 1,
                    [TiffTags.RowsPerStrip] = height,
                    [TiffTags.FillOrder] = TiffFillOrder.MSB2LSB,
                },
                0,
                new TiffCodecBlockInfo(height, 0));
            long start = writer.BaseStream.Position;
            TiffHandle strip = writer.WriteData(data, TiffCompression.CCITTFAX4, context);
            long end = writer.BaseStream.Position;
            owner = writer.WriteImageFileDirectory(owner, new Collection<ITag> {
                Tag<uint>.Create(TiffTags.ImageWidth, (uint)width),
                Tag<uint>.Create(TiffTags.ImageLength, (uint)height),
                Tag<ushort>.Create(TiffTags.BitsPerSample, 1),
                Tag<TiffCompression>.Create(TiffTags.Compression, TiffCompression.CCITTFAX4),
                Tag<TiffPhotoMetric>.Create(TiffTags.PhotometricInterpretation, TiffPhotoMetric.WhiteIsZero),
                Tag<TiffHandle>.Create(TiffTags.StripOffsets, strip),
                Tag<ushort>.Create(TiffTags.SamplesPerPixel, 1),
                Tag<uint>.Create(TiffTags.RowsPerStrip, (uint)height),
                Tag<uint>.Create(TiffTags.StripByteCounts, (uint)(end - start)),
                Tag<TiffFillOrder>.Create(TiffTags.FillOrder, TiffFillOrder.MSB2LSB),
                Tag<TiffRational>.Create(TiffTags.XResolution, new TiffRational(300, 1)),
                Tag<TiffRational>.Create(TiffTags.YResolution, new TiffRational(300, 1)),
                Tag<TiffResolutionUnit>.Create(TiffTags.ResolutionUnit, TiffResolutionUnit.INCH),
            });
        }
        writer.Flush();
    }
}
