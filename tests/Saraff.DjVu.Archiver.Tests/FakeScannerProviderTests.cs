using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class FakeScannerProviderTests {

    [Fact]
    public async Task FakeProvider_AcquiresAllPages() {
        var provider = new FakeScannerProvider(new[] { new byte[] { 1 }, new byte[] { 2 } });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());

        await using IScanSession session = await provider.OpenAsync(device, new ScanSettings());
        ScannedPage? first = await session.AcquireNextAsync();
        ScannedPage? second = await session.AcquireNextAsync();
        ScannedPage? third = await session.AcquireNextAsync();

        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.Null(third);
        Assert.Equal("scan-0001.tif", first!.FileName);
        Assert.Equal("scan-0002.tif", second!.FileName);
        first.Dispose();
        second.Dispose();
    }

    [Fact]
    public async Task FakeProvider_HonorsCancellation() {
        var provider = new FakeScannerProvider(Array.Empty<byte[]>());
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => provider.GetDevicesAsync(cts.Token));
    }
}
