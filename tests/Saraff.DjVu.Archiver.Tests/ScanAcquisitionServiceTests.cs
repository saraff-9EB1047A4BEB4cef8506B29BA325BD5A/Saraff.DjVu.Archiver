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

        ScanAcquisitionResult result = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings { MaxPages = 0 },
            temp.Root);

        var files = result.Files;
        Assert.True(result.IsComplete);
        Assert.Null(result.Error);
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

        ScanAcquisitionResult result = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings { MaxPages = 2 },
            temp.Root);

        Assert.Equal(2, result.Files.Count);
    }

    [Fact]
    public async Task Capture_ReportsCancellationBeforeFirstPage() {
        var provider = new FakeScannerProvider(new[] { new byte[] { 1 } });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var temp = new TempDirectory();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        ScanAcquisitionResult result = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings(),
            temp.Root,
            cts.Token);

        Assert.True(result.IsCanceled);
        Assert.Empty(result.Files);
        Assert.Empty(Directory.GetFiles(temp.Root));
    }

    [Fact]
    public async Task Capture_PreservesAcquiredPagesOnCancellation() {
        using var temp = new TempDirectory();
        using var cts = new CancellationTokenSource();
        var provider = new CancellingScannerProvider(cts, cancelAfterPage: 1);
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());

        ScanAcquisitionResult result = await ScanAcquisitionService.CaptureAsync(
            provider,
            device,
            new ScanSettings(),
            temp.Root,
            cts.Token);

        Assert.True(result.IsCanceled);
        Assert.Null(result.Error);
        Assert.Single(result.Files);
        Assert.True(File.Exists(result.Files[0].Path));
        Assert.Equal(new byte[] { 1 }, File.ReadAllBytes(result.Files[0].Path));
        Assert.Empty(Directory.GetFiles(temp.Root, "*.partial"));
    }

    [Fact]
    public async Task Capture_PassesNewSettingsToProvider() {
        var provider = new FakeScannerProvider(new[] { new byte[] { 1 } });
        ScannerDevice device = Assert.Single(await provider.GetDevicesAsync());
        using var temp = new TempDirectory();
        var settings = new ScanSettings {
            PageSize = ScanPageSize.USLetter,
            Brightness = 120,
            Contrast = -80,
        };

        await ScanAcquisitionService.CaptureAsync(provider, device, settings, temp.Root);

        Assert.Same(settings, provider.LastSettings);
        Assert.Equal(ScanPageSize.USLetter, provider.LastSettings!.PageSize);
        Assert.Equal(120, provider.LastSettings.Brightness);
        Assert.Equal(-80, provider.LastSettings.Contrast);
    }

    private sealed class CancellingScannerProvider : IScannerProvider {

        private readonly CancellationTokenSource _cancellation;
        private readonly int _cancelAfterPage;

        public CancellingScannerProvider(CancellationTokenSource cancellation, int cancelAfterPage) {
            this._cancellation = cancellation;
            this._cancelAfterPage = cancelAfterPage;
        }

        public string Id => "cancelling";

        public bool IsAvailable => true;

        public Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(CancellationToken cancellationToken = default) {
            return Task.FromResult<IReadOnlyList<ScannerDevice>>(new[] { new ScannerDevice("device", "Device") });
        }

        public Task<ScannerCapabilities> GetCapabilitiesAsync(
            ScannerDevice device,
            CancellationToken cancellationToken = default) {
            return Task.FromResult(new ScannerCapabilities());
        }

        public Task<IScanSession> OpenAsync(
            ScannerDevice device,
            ScanSettings settings,
            CancellationToken cancellationToken = default) {
            return Task.FromResult<IScanSession>(new Session(this._cancellation, this._cancelAfterPage));
        }

        private sealed class Session : IScanSession {

            private readonly CancellationTokenSource _cancellation;
            private readonly int _cancelAfterPage;
            private int _page;

            public Session(CancellationTokenSource cancellation, int cancelAfterPage) {
                this._cancellation = cancellation;
                this._cancelAfterPage = cancelAfterPage;
            }

            public Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default) {
                cancellationToken.ThrowIfCancellationRequested();
                this._page++;
                if (this._page > this._cancelAfterPage) {
                    this._cancellation.Cancel();
                    cancellationToken.ThrowIfCancellationRequested();
                }
                byte[] data = new[] { (byte)this._page };
                return Task.FromResult<ScannedPage?>(new ScannedPage(
                    new MemoryStream(data, writable: false),
                    "scan.tif",
                    "image/tiff"));
            }

            public ValueTask DisposeAsync() {
                return ValueTask.CompletedTask;
            }
        }
    }
}
