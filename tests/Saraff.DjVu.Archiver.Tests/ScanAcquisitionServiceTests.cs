using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ScanAcquisitionServiceTests {

    [Fact]
    public async Task Capture_WritesPagesToUniqueFiles() {
        var provider = new FakeScannerProvider(new[] {
            new byte[] { 1, 2, 3 },
            new byte[] { 4, 5 },
        });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var temp = new TempDirectory();

        var files = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings { MaxPages = 0 },
            temp.Root);

        Assert.Equal(2, files.Count);
        Assert.All(files, file => Assert.True(File.Exists(file.Path)));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(files[0].Path));
        Assert.Equal(new byte[] { 4, 5 }, File.ReadAllBytes(files[1].Path));
        Assert.Equal(new[] { 1, 2 }, files.Select(file => file.PageNumber));
        Assert.Equal(files.Count, files.Select(file => file.Path).Distinct().Count());
    }

    [Fact]
    public async Task Capture_HonorsMaxPages() {
        var provider = new FakeScannerProvider(new[] {
            new byte[] { 1 },
            new byte[] { 2 },
            new byte[] { 3 },
        });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var temp = new TempDirectory();

        var files = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings { MaxPages = 2 },
            temp.Root);

        Assert.Equal(2, files.Count);
    }

    [Fact]
    public async Task Capture_DeletesFilesOnCancellation() {
        var provider = new FakeScannerProvider(new[] { new byte[] { 1 } });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var temp = new TempDirectory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => ScanAcquisitionService.CaptureAsync(
                provider,
                device,
                new ScanSettings(),
                temp.Root,
                cts.Token));

        Assert.Empty(Directory.GetFiles(temp.Root));
    }
}
