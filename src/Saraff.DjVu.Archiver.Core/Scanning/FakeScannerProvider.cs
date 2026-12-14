using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// A deterministic scanner provider used by tests and headless environments.
/// </summary>
public sealed class FakeScannerProvider : IScannerProvider {

    private readonly List<byte[]> _pages;
    private readonly ScannerDevice _device;

    /// <summary>
    /// Initializes a new fake scanner provider.
    /// </summary>
    public FakeScannerProvider(IEnumerable<byte[]> pages, ScannerDevice? device = null) {
        this._pages = new List<byte[]>(pages ?? throw new ArgumentNullException(nameof(pages)));
        this._device = device ?? new ScannerDevice("fake", "Fake scanner");
    }

    /// <inheritdoc/>
    public string Id => "fake";

    /// <inheritdoc/>
    public bool IsAvailable => true;

    /// <inheritdoc/>
    public Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ScannerDevice>>(new[] { this._device });
    }

    /// <inheritdoc/>
    public Task<IScanSession> OpenAsync(
        ScannerDevice device,
        ScanSettings settings,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IScanSession>(new FakeScanSession(this._pages));
    }

    private sealed class FakeScanSession : IScanSession {

        private readonly IReadOnlyList<byte[]> _pages;
        private int _index;

        public FakeScanSession(IReadOnlyList<byte[]> pages) {
            this._pages = pages;
        }

        public Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default) {
            cancellationToken.ThrowIfCancellationRequested();
            if (this._index >= this._pages.Count) {
                return Task.FromResult<ScannedPage?>(null);
            }
            byte[] page = this._pages[this._index];
            int number = this._index + 1;
            this._index++;
            return Task.FromResult<ScannedPage?>(
                new ScannedPage(new MemoryStream(page, writable: false), "scan-" + number.ToString("D4") + ".tif", "image/tiff"));
        }

        public ValueTask DisposeAsync() {
            return ValueTask.CompletedTask;
        }
    }
}
