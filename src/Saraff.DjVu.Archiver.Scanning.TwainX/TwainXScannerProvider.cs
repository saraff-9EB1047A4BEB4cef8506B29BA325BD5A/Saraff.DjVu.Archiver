using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Scanning;
using Saraff.TwainX;
using TwainXType = Saraff.TwainX.TwainX;

namespace Saraff.DjVu.Archiver.Scanning.TwainX;

/// <summary>
/// Options for the TwainX scanner provider.
/// </summary>
public sealed class TwainXScannerProviderOptions {

    /// <summary>
    /// Gets or sets an explicit TWAIN DSM path.
    /// </summary>
    public string? DsmPath { get; set; }
}

/// <summary>
/// Scanner provider backed by Saraff.TwainX.
/// </summary>
public sealed class TwainXScannerProvider : IScannerProvider {

    private static readonly string[] UnixDsmCandidates = {
        "/usr/local/lib/libtwaindsm.so",
        "/usr/lib/libtwaindsm.so",
        "/usr/lib/x86_64-linux-gnu/libtwaindsm.so",
        "/usr/lib64/libtwaindsm.so",
    };

    private readonly TwainXScannerProviderOptions _options;
    private volatile bool _disabled;

    /// <summary>
    /// Initializes a new TwainX scanner provider.
    /// </summary>
    public TwainXScannerProvider(TwainXScannerProviderOptions? options = null) {
        this._options = options ?? new TwainXScannerProviderOptions();
    }

    /// <inheritdoc/>
    public string Id => "twainx";

    /// <inheritdoc/>
    public bool IsAvailable {
        get {
            if (this._disabled) {
                return false;
            }
            string? dsmPath = this.ResolveDsmPath();
            return dsmPath != null && File.Exists(dsmPath);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ScannerDevice>> GetDevicesAsync(
        CancellationToken cancellationToken = default) {

        if (this._disabled) {
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии после предыдущей ошибки.");
        }

        string? dsmPath = this.ResolveDsmPath();
        try {
            return await StaThreadRunner.RunAsync(() => {
            try {
            using var twain = new TwainXType();
            if (!string.IsNullOrWhiteSpace(dsmPath)) {
                twain.DsmPath = dsmPath!;
            }
            twain.OpenDSM();
            var devices = new List<ScannerDevice>(twain.SourcesCount);
            for (int i = 0; i < twain.SourcesCount; i++) {
                devices.Add(new ScannerDevice(
                    i.ToString(CultureInfo.InvariantCulture),
                    twain.GetSourceProductName(i)));
            }
            twain.CloseDSM();
            return (IReadOnlyList<ScannerDevice>)devices;
            } catch (Exception exception) {
                throw new InvalidOperationException(
                    "TWAIN enumeration failed: " + exception.GetType().FullName + ": " + exception.Message,
                    exception);
            }
            }, cancellationToken).ConfigureAwait(false);
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) {
            this.Disable();
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии: " + exception.Message, exception);
        }
    }

    /// <inheritdoc/>
    public Task<IScanSession> OpenAsync(
        ScannerDevice device,
        ScanSettings settings,
        CancellationToken cancellationToken = default) {

        if (device == null) {
            throw new ArgumentNullException(nameof(device));
        }
        if (settings == null) {
            throw new ArgumentNullException(nameof(settings));
        }
        if (this._disabled) {
            throw new InvalidOperationException(
                "TwainX недоступен и исключён до конца сессии после предыдущей ошибки.");
        }
        if (!int.TryParse(device.Id, NumberStyles.Integer, CultureInfo.InvariantCulture, out int sourceIndex)) {
            throw new ArgumentException("The device identifier is not a TwainX source index.", nameof(device));
        }
        cancellationToken.ThrowIfCancellationRequested();

        string? dsmPath = this.ResolveDsmPath();
        var session = new TwainXAcquisitionSession(new TwainXAcquireOptions {
            ShowUI = settings.ShowUi,
            ModalUI = settings.ShowUi,
            DsmPath = dsmPath,
            MaxImages = settings.MaxPages > 0 ? settings.MaxPages : null,
            DisableAfterAcquire = settings.MaxPages <= 1,
        });
        return Task.FromResult<IScanSession>(
            new TwainXScanSession(session, sourceIndex, settings, this.Disable));
    }

    private string? ResolveDsmPath() {
        if (!string.IsNullOrWhiteSpace(this._options.DsmPath)) {
            return this._options.DsmPath!;
        }
        if (OperatingSystem.IsWindows()) {
            string path = Path.Combine(System.Environment.SystemDirectory, "TWAINDSM.dll");
            return File.Exists(path) ? path : null;
        }
        foreach (string candidate in UnixDsmCandidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }

    private void Disable() {
        this._disabled = true;
    }

    private sealed class TwainXScanSession : IScanSession {

        private readonly TwainXAcquisitionSession _session;
        private readonly int _sourceIndex;
        private readonly ScanSettings _settings;
        private readonly Action _disable;
        private readonly List<Stream> _ownedStreams = new();
        private TwainXAcquisitionResult? _result;
        private int _pageIndex;
        private bool _disposed;

        public TwainXScanSession(
            TwainXAcquisitionSession session,
            int sourceIndex,
            ScanSettings settings,
            Action disable) {

            this._session = session;
            this._sourceIndex = sourceIndex;
            this._settings = settings;
            this._disable = disable;
        }

        public async Task<ScannedPage?> AcquireNextAsync(CancellationToken cancellationToken = default) {
            if (this._disposed) {
                throw new ObjectDisposedException(nameof(TwainXScanSession));
            }
            try {
                if (this._result == null) {
                    this._result = await this._session.AcquireAsync(
                        twain => this.Configure(twain),
                        cancellationToken).ConfigureAwait(false);
                }
                if (this._pageIndex >= this._result.Streams.Count) {
                    return null;
                }

                Stream stream = EnsureSeekable(this._result.Streams[this._pageIndex]);
                this._pageIndex++;
                (string extension, string contentType) = DetectFormat(stream);
                return new ScannedPage(
                    stream,
                    "scan" + extension,
                    contentType);
            } catch (OperationCanceledException) {
                throw;
            } catch (ObjectDisposedException) {
                throw;
            } catch (Exception) {
                this._disable();
                throw;
            }
        }

        public ValueTask DisposeAsync() {
            if (this._disposed) {
                return ValueTask.CompletedTask;
            }
            this._disposed = true;
            this._result?.Dispose();
            this._result = null;
            foreach (Stream stream in this._ownedStreams) {
                stream.Dispose();
            }
            this._ownedStreams.Clear();
            this._session.Dispose();
            return ValueTask.CompletedTask;
        }

        private void Configure(TwainXType twain) {
            if (twain.SourceIndex != this._sourceIndex) {
                twain.CloseDataSource();
                twain.SourceIndex = this._sourceIndex;
                twain.OpenDataSource();
            }

            TrySet(twain.Capabilities.XResolution, (float)this._settings.Dpi);
            TrySet(twain.Capabilities.YResolution, (float)this._settings.Dpi);
            TrySet(twain.Capabilities.PixelType, this._settings.PixelType switch {
                ScanPixelType.Color => TwPixelType.RGB,
                ScanPixelType.Gray => TwPixelType.Gray,
                _ => TwPixelType.BW,
            });
            TrySet(twain.Capabilities.FeederEnabled, this._settings.UseAdf);
            TrySet(twain.Capabilities.AutoFeed, this._settings.UseAdf);
            TrySet(twain.Capabilities.DuplexEnabled, this._settings.Duplex);
            TrySet(twain.Capabilities.XferMech, TwSX.Native);
            if (this._settings.MaxPages > 0 && this._settings.MaxPages <= short.MaxValue) {
                TrySet(twain.Capabilities.XferCount, (short)this._settings.MaxPages);
            }
        }

        private static void TrySet<T>(ICapability<T> capability, T value) {
            if (capability.IsSupported(TwQC.Set)) {
                capability.Set(value);
            }
        }

        private Stream EnsureSeekable(Stream stream) {
            if (stream.CanSeek) {
                return stream;
            }
            var copy = new MemoryStream();
            try {
                stream.CopyTo(copy);
                copy.Position = 0;
            } catch {
                copy.Dispose();
                throw;
            } finally {
                stream.Dispose();
            }
            this._ownedStreams.Add(copy);
            return copy;
        }

        private static (string Extension, string ContentType) DetectFormat(Stream stream) {
            long position = stream.CanSeek ? stream.Position : 0;
            Span<byte> header = stackalloc byte[8];
            int read = 0;
            if (stream.CanSeek) {
                read = stream.Read(header);
                stream.Position = position;
            }

            if (read >= 4) {
                if ((header[0] == 0x49 && header[1] == 0x49 && header[2] == 0x2A && header[3] == 0x00)
                    || (header[0] == 0x4D && header[1] == 0x4D && header[2] == 0x00 && header[3] == 0x2A)) {
                    return (".tif", "image/tiff");
                }
                if (header[0] == 0x42 && header[1] == 0x4D) {
                    return (".bmp", "image/bmp");
                }
                if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47) {
                    return (".png", "image/png");
                }
                if (header[0] == 0xFF && header[1] == 0xD8) {
                    return (".jpg", "image/jpeg");
                }
            }
            return (".bin", "application/octet-stream");
        }
    }
}
