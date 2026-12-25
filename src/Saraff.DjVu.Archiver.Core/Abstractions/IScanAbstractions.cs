using System;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Scanning;

public interface IScanAcquisitionService {
    Task<ScanAcquisitionResult> CaptureAsync(
        IScannerProvider provider,
        ScannerDevice device,
        ScanSettings settings,
        string directory,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public enum ScannerBackend {
    Auto,
    TwainAux,
    TwainX,
}

public sealed class ScannerProviderOptions {
    public ScannerBackend Backend { get; set; } = ScannerBackend.Auto;

    public string? DsmPath { get; set; }

    public string? HostPath { get; set; }
}

public interface IScannerProviderFactory {
    IScannerProvider Create();

    IScannerProvider CreateTwainX();

    IScannerProvider Create(ScannerProviderOptions options) {
        if (options == null) {
            throw new ArgumentNullException(nameof(options));
        }
        return options.Backend == ScannerBackend.TwainX
            ? this.CreateTwainX()
            : this.Create();
    }
}

public sealed class ScanAcquisitionServiceAdapter : IScanAcquisitionService {
    public Task<ScanAcquisitionResult> CaptureAsync(
        IScannerProvider provider,
        ScannerDevice device,
        ScanSettings settings,
        string directory,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ScanAcquisitionService.CaptureAsync(provider, device, settings, directory, cancellationToken, progress);
}
