using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using Saraff.DjVu.Tiff;
using Saraff.Tiff;
using Saraff.Tiff.Core;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class MultiPageTiffExportTests {

    [SkippableFact]
    public void Tiff_Export_WritesSelectedPagesIntoMultipageTiff() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 3);
        string exported = Path.Combine(temp.Root, "export.tif");

        int count;
        using (FileStream stream = File.Create(exported)) {
            count = MultiPageTiffExporter.Export(
                archive,
                stream,
                pageIndices: new[] { 2, 0 });
        }

        Assert.Equal(2, count);
        List<Dictionary<TiffTags, List<object>>> pages = ReadTiffPages(exported);
        Assert.Equal(2, pages.Count);
        Assert.Equal(TiffNewSubFileType.PAGE, Assert.IsType<TiffNewSubFileType>(pages[0][TiffTags.NewSubfileType][0]));
        Assert.Equal((ushort)1, Assert.IsType<ushort>(pages[0][TiffTags.PageNumber][0]));
        Assert.Equal((ushort)2, Assert.IsType<ushort>(pages[0][TiffTags.PageNumber][1]));
        Assert.Equal((ushort)2, Assert.IsType<ushort>(pages[1][TiffTags.PageNumber][0]));
        Assert.Equal((ushort)2, Assert.IsType<ushort>(pages[1][TiffTags.PageNumber][1]));

        using FileStream input = File.OpenRead(exported);
        byte[] djvu = new TiffToDjVuConverter().ConvertDocument(
            input,
            new DjVuEncodeOptions { Lossless = true });
        using DjVuDocument document = DjVuDocument.Open(new MemoryStream(djvu));
        Assert.Equal(2, document.PageCount);
    }

    [SkippableFact]
    public void Tiff_Export_SelectedNodePaths_WritesMatchingPages() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 4);
        ArchivePage[] pages = ArchiveInspector.Read(archive).Tree.EnumeratePages().ToArray();
        string exported = Path.Combine(temp.Root, "selected.tif");

        int count;
        using (FileStream stream = File.Create(exported)) {
            count = MultiPageTiffExporter.Export(
                archive,
                stream,
                nodePaths: new[] { pages[0].Path, pages[2].Path });
        }

        Assert.Equal(2, count);
        Assert.Equal(2, ReadTiffPages(exported).Count);
    }

    [SkippableFact]
    public void Tiff_Export_AllPages_WritesOneDirectoryPerPage() {
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        using var temp = new TempDirectory();
        string archive = CreateArchive(temp, 4);
        string exported = Path.Combine(temp.Root, "all.tif");

        int count;
        using (FileStream stream = File.Create(exported)) {
            count = MultiPageTiffExporter.Export(archive, stream);
        }

        Assert.Equal(4, count);
        List<Dictionary<TiffTags, List<object>>> pages = ReadTiffPages(exported);
        Assert.Equal(4, pages.Count);
        for (int i = 0; i < pages.Count; i++) {
            Assert.Equal((ushort)(i + 1), Assert.IsType<ushort>(pages[i][TiffTags.PageNumber][0]));
            Assert.Equal((ushort)4, Assert.IsType<ushort>(pages[i][TiffTags.PageNumber][1]));
            Assert.Equal(600u, Assert.IsType<uint>(pages[i][TiffTags.ImageWidth][0]));
            Assert.Equal(200u, Assert.IsType<uint>(pages[i][TiffTags.ImageLength][0]));
        }
    }

    private static string CreateArchive(TempDirectory temp, int pageCount) {
        var request = new ImportRequest { IncludeRootFolder = false };
        for (int i = 0; i < pageCount; i++) {
            string png = Path.Combine(temp.Root, "page-" + (i + 1) + ".png");
            WritePng(png, "PAGE " + (i + 1));
            request.Sources.Add(png);
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            archive,
            new ArchiveCreationOptions {
                EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
                EncodeOptions = new DjVuEncodeOptions { Dpi = 150, Lossless = true },
            });
        Assert.Equal(pageCount, ArchiveInspector.Read(archive).PageCount);
        return archive;
    }

    private static List<Dictionary<TiffTags, List<object>>> ReadTiffPages(string path) {
        var pages = new List<Dictionary<TiffTags, List<object>>>();
        using FileStream stream = File.OpenRead(path);
        using TiffReader reader = TiffReader.Create(stream);
        reader.ReadHeader();
        while (true) {
            int tagCount = reader.ReadImageFileDirectory();
            if (tagCount == 0) {
                break;
            }
            var tags = new Dictionary<TiffTags, List<object>>();
            ITag? tag;
            while ((tag = reader.ReadTag()) != null) {
                var values = new List<object>();
                object? value;
                while ((value = reader.ReadValue()) != null) {
                    values.Add(value);
                }
                tags[tag.TagId] = values;
            }
            pages.Add(tags);
        }
        return pages;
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
}
