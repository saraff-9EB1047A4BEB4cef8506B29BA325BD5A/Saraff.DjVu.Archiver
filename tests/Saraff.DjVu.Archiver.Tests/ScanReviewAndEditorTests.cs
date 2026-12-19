using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Tiff;
using Saraff.Tiff;
using Saraff.Tiff.Core;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ScanReviewAndEditorTests {

    [Fact]
    public void PageEditor_RotatesAndPreservesDpiWhenMaterializing() {
        using var temp = new TempDirectory();
        string source = Path.Combine(temp.Root, "scan.png");
        WritePng(source, 4, 2, (x, y) => x < 2 ? SKColors.Black : SKColors.White);
        string output = Path.Combine(temp.Root, "edited.tif");

        ScanPageEditor.Materialize(
            source,
            new ScanPageEditState { RotationQuarterTurns = 1 },
            output,
            defaultDpi: 150);

        Assert.True(File.Exists(output));
        ScanPageInfo info = ScanPageEditor.ReadInfo(output);
        Assert.Equal(2, info.Width);
        Assert.Equal(4, info.Height);
        Assert.Equal(150, info.Dpi);

        using SKBitmap preview = ScanPageEditor.RenderPreview(output, new ScanPageEditState());
        Assert.Equal(SKColors.Black, preview.GetPixel(0, 0));
        Assert.Equal(SKColors.White, preview.GetPixel(0, 3));
    }

    [Fact]
    public void PageEditor_AppliesBrightnessAndContrast() {
        using var temp = new TempDirectory();
        string source = Path.Combine(temp.Root, "gray.png");
        WritePng(source, 2, 1, (_, _) => new SKColor(128, 128, 128));
        string brightened = Path.Combine(temp.Root, "bright.tif");
        string darkened = Path.Combine(temp.Root, "dark.tif");

        ScanPageEditor.Materialize(source, new ScanPageEditState { Brightness = 100 }, brightened);
        ScanPageEditor.Materialize(source, new ScanPageEditState { Brightness = -100 }, darkened);

        using SKBitmap bright = ScanPageEditor.RenderPreview(brightened, new ScanPageEditState());
        using SKBitmap dark = ScanPageEditor.RenderPreview(darkened, new ScanPageEditState());
        Assert.Equal(255, bright.GetPixel(0, 0).Red);
        Assert.Equal(0, dark.GetPixel(0, 0).Red);
    }

    [Fact]
    public void ReviewViewModel_ReordersDeletesAndMaterializesEdits() {
        using var temp = new TempDirectory();
        string captureDir = Path.Combine(temp.Root, "capture");
        Directory.CreateDirectory(captureDir);
        string first = Path.Combine(captureDir, "first.png");
        string second = Path.Combine(captureDir, "second.png");
        string third = Path.Combine(captureDir, "third.png");
        WritePng(first, 4, 2, (_, _) => SKColors.Black);
        WritePng(second, 4, 2, (_, _) => SKColors.White);
        WritePng(third, 4, 2, (_, _) => SKColors.Gray);
        var files = new[] {
            new ScannedFile(first, "image/png", "first.png", 1),
            new ScannedFile(second, "image/png", "second.png", 2),
            new ScannedFile(third, "image/png", "third.png", 3),
        };
        using var capture = new ScanCapture(captureDir, files);
        var viewModel = new ScanReviewViewModel(capture, 300);

        Assert.Equal(3, viewModel.Pages.Count);
        viewModel.SelectedPage = viewModel.Pages[0];
        viewModel.RotateRight();
        Assert.True(viewModel.Pages[0].IsModified);
        viewModel.MoveSelectedDown();
        Assert.Same(files[0].Path, viewModel.Pages[1].OriginalPath);
        viewModel.SelectedPage = viewModel.Pages[2];
        viewModel.RemoveSelected();
        Assert.Equal(2, viewModel.Pages.Count);

        ScannedFile[] result = viewModel.ApplyEdits();

        Assert.Equal(2, result.Length);
        Assert.Equal(Path.Combine(captureDir, "confirmed"), Path.GetDirectoryName(result[0].Path));
        Assert.Equal(Path.GetDirectoryName(result[0].Path), Path.GetDirectoryName(result[1].Path));
        Assert.EndsWith("page-0001.png", result[0].Path, StringComparison.Ordinal);
        Assert.EndsWith("page-0002.tif", result[1].Path, StringComparison.Ordinal);
        Assert.True(File.Exists(result[1].Path));
        ScanPageInfo editedInfo = ScanPageEditor.ReadInfo(result[1].Path);
        Assert.Equal(2, editedInfo.Width);
        Assert.Equal(4, editedInfo.Height);
        Assert.Equal(new[] { 1, 2 }, result.Select(file => file.PageNumber));
        Assert.Equal(2, capture.Files.Count);
    }

    [Fact]
    public void ReviewViewModel_DisablesEditsWhileEditsAreBeingApplied() {
        using var temp = new TempDirectory();
        string captureDir = Path.Combine(temp.Root, "capture");
        Directory.CreateDirectory(captureDir);
        string first = Path.Combine(captureDir, "first.png");
        string second = Path.Combine(captureDir, "second.png");
        WritePng(first, 4, 2, (_, _) => SKColors.Black);
        WritePng(second, 4, 2, (_, _) => SKColors.White);
        var files = new[] {
            new ScannedFile(first, "image/png", "first.png", 1),
            new ScannedFile(second, "image/png", "second.png", 2),
        };
        using var capture = new ScanCapture(captureDir, files);
        var viewModel = new ScanReviewViewModel(capture, 300);
        viewModel.SelectedPage = viewModel.Pages[0];

        viewModel.SetApplying(true);

        Assert.False(viewModel.IsEditingEnabled);
        Assert.False(viewModel.CanConfirm);
        viewModel.RotateRight();
        viewModel.MoveSelectedDown();
        viewModel.RemoveSelected();
        Assert.Equal(2, viewModel.Pages.Count);
        Assert.Same(files[0].Path, viewModel.Pages[0].OriginalPath);
        Assert.False(viewModel.Pages[0].IsModified);

        viewModel.SetApplying(false);

        Assert.True(viewModel.IsEditingEnabled);
        viewModel.RotateRight();
        Assert.True(viewModel.Pages[0].IsModified);
    }

    [Fact]
    public void PageEditor_RotatesEveryFrameOfMultipageTiff() {
        using var temp = new TempDirectory();
        string source = Path.Combine(temp.Root, "multipage.tif");
        WriteMultipageTiff(source, 4, 2, pages: 2);
        string output = Path.Combine(temp.Root, "edited.tif");

        ScanPageEditor.Materialize(
            source,
            new ScanPageEditState { RotationQuarterTurns = 1 },
            output,
            defaultDpi: 300);

        List<Dictionary<TiffTags, List<object>>> pages = ReadTiffPages(output);
        Assert.Equal(2, pages.Count);
        Assert.All(pages, page => {
            Assert.Equal(2u, Assert.IsType<uint>(page[TiffTags.ImageWidth][0]));
            Assert.Equal(4u, Assert.IsType<uint>(page[TiffTags.ImageLength][0]));
        });
        using SKBitmap first = ScanPageEditor.RenderPreview(output, new ScanPageEditState());
        Assert.Equal(2, first.Width);
        Assert.Equal(4, first.Height);
    }

    [Fact]
    public void ReviewViewModel_EmptySnapshotCannotBeApplied() {
        using var temp = new TempDirectory();
        string captureDir = Path.Combine(temp.Root, "capture");
        Directory.CreateDirectory(captureDir);
        using var capture = new ScanCapture(captureDir, Array.Empty<ScannedFile>());
        var viewModel = new ScanReviewViewModel(capture, 300);

        Assert.False(viewModel.CanConfirm);
        Assert.Throws<InvalidOperationException>(() => viewModel.ApplyEdits());
    }

    [Fact]
    public async Task ScanViewModel_DoesNotSendUnconfiguredRangeSettings() {
        var provider = new FakeScannerProvider(new[] { new byte[] { 1 } });
        var viewModel = new ScanViewModel(new AppSettings(), provider);
        await viewModel.LoadDevicesAsync();
        for (int i = 0; i < 200 && viewModel.IsLoadingCapabilities; i++) {
            await Task.Delay(10);
        }
        Assert.True(viewModel.IsBrightnessEnabled);
        Assert.True(viewModel.IsContrastEnabled);

        using ScanCapture capture = await viewModel.AcquireAsync();

        Assert.Null(provider.LastSettings!.Brightness);
        Assert.Null(provider.LastSettings.Contrast);
    }

    [Fact]
    public async Task ScanViewModel_AppliesAndPersistsCapabilitySettings() {
        var provider = new FakeScannerProvider(Array.Empty<byte[]>());
        var settings = new AppSettings {
            ScanPageSize = "usletter",
            ScanBrightness = 500,
            ScanContrast = -400,
        };
        var viewModel = new ScanViewModel(settings, provider);

        await viewModel.LoadDevicesAsync();
        for (int i = 0; i < 200 && viewModel.IsLoadingCapabilities; i++) {
            await Task.Delay(10);
        }

        Assert.True(viewModel.IsPageSizeEnabled);
        Assert.Contains(viewModel.SupportedPageSizes, option => option.Value == ScanPageSize.USLetter);
        Assert.Equal(ScanPageSize.USLetter, viewModel.SelectedPageSize?.Value);
        Assert.True(viewModel.IsBrightnessEnabled);
        Assert.True(viewModel.IsContrastEnabled);
        Assert.Equal(500, viewModel.Brightness);
        Assert.Equal(-400, viewModel.Contrast);
        Assert.Equal(-1000, viewModel.BrightnessMinimum);
        Assert.Equal(1000, viewModel.BrightnessMaximum);
        Assert.Equal(10, viewModel.BrightnessStep);

        var saved = new AppSettings();
        viewModel.SaveSettings(saved);
        Assert.Equal("usletter", saved.ScanPageSize);
        Assert.Equal(500, saved.ScanBrightness);
        Assert.Equal(-400, saved.ScanContrast);
        viewModel.CancelPendingOperations();
    }

    [Fact]
    public async Task ScanViewModel_RestoresPreferencesWhenCapabilitiesUnsupported() {
        var capabilities = new ScannerCapabilities {
            SupportedDpi = new[] { 300 },
            SupportedPixelTypes = new[] { ScanPixelType.Color },
        };
        var provider = new FakeScannerProvider(Array.Empty<byte[]>(), capabilities: capabilities);
        var settings = new AppSettings {
            ScanPageSize = "a4",
            ScanBrightness = 120,
            ScanContrast = -60,
        };
        var viewModel = new ScanViewModel(settings, provider);

        await viewModel.LoadDevicesAsync();
        for (int i = 0; i < 200 && viewModel.IsLoadingCapabilities; i++) {
            await Task.Delay(10);
        }

        Assert.False(viewModel.IsPageSizeEnabled);
        Assert.False(viewModel.IsBrightnessEnabled);
        Assert.False(viewModel.IsContrastEnabled);
        var saved = new AppSettings();
        viewModel.SaveSettings(saved);
        Assert.Equal("a4", saved.ScanPageSize);
        Assert.Equal(120, saved.ScanBrightness);
        Assert.Equal(-60, saved.ScanContrast);
        viewModel.CancelPendingOperations();
    }

    [Fact]
    public void Normalizer_MapsPageSizesAndNormalizesRanges() {
        Assert.True(ScannerCapabilityNormalizer.TryMapPageSize(1, out ScanPageSize a4));
        Assert.Equal(ScanPageSize.A4, a4);
        Assert.True(ScannerCapabilityNormalizer.TryMapPageSize(3, out ScanPageSize letter));
        Assert.Equal(ScanPageSize.USLetter, letter);
        Assert.False(ScannerCapabilityNormalizer.TryMapPageSize(999, out _));

        IReadOnlyList<ScanPageSize> sizes = ScannerCapabilityNormalizer.NormalizePageSizes(new[] {
            ScanPageSize.USLetter,
            ScanPageSize.A4,
            ScanPageSize.A4,
            ScanPageSize.Auto,
        });
        Assert.Equal(new[] { ScanPageSize.A4, ScanPageSize.USLetter }, sizes);

        ScanValueRange? range = ScannerCapabilityNormalizer.NormalizeRange(100, -100, 10, 250, null);
        Assert.NotNull(range);
        Assert.Equal(-100, range!.Minimum);
        Assert.Equal(100, range.Maximum);
        Assert.Equal(100, range.Current);
        Assert.Equal(-100, range.Default);
        Assert.Equal(30, range.Clamp(32));
        Assert.Equal(100, range.Clamp(500));
        Assert.Null(ScannerCapabilityNormalizer.NormalizeRange(double.NaN, 100, 1, 0, 0));
    }

    private static void WriteMultipageTiff(string path, int width, int height, int pages) {
        var options = new DjVuToTiffOptions { Compression = TiffCompression.CCITTFAX4 };
        using FileStream stream = File.Create(path);
        using TiffWriter writer = TiffWriter.Create(stream, new TiffWriterOptions {
            LeaveOpen = false,
            Codecs = options.Codecs,
        });
        TiffHandle owner = writer.WriteHeader();
        for (int page = 0; page < pages; page++) {
            int stride = DjVu.DjVuBitmap.GetStride(width, DjVu.DjVuPixelFormat.BilevelMsb);
            var data = new byte[stride * height];
            data[0] = (byte)(0x80 >> page);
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
            owner = writer.WriteImageFileDirectory(owner, new ITag[] {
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

    private static List<Dictionary<TiffTags, List<object>>> ReadTiffPages(string path) {
        var pages = new List<Dictionary<TiffTags, List<object>>>();
        using FileStream stream = File.OpenRead(path);
        using TiffReader reader = TiffReader.Create(stream);
        reader.ReadHeader();
        while (true) {
            if (reader.ReadImageFileDirectory() == 0) {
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

    private static void WritePng(string path, int width, int height, Func<int, int, SKColor> color) {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        for (int y = 0; y < height; y++) {
            for (int x = 0; x < width; x++) {
                bitmap.SetPixel(x, y, color(x, y));
            }
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }
}
