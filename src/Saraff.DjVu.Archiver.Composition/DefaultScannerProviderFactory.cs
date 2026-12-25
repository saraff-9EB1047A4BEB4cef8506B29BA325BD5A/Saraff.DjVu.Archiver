using Saraff.DjVu.Archiver.Scanning;
using Saraff.DjVu.Archiver.Scanning.TwainX;
#if WINDOWS
using Saraff.DjVu.Archiver.Scanning.Twain;
#endif
using System;

namespace Saraff.DjVu.Archiver.Composition;

internal sealed class DefaultScannerProviderFactory : IScannerProviderFactory {
    private readonly IServiceProvider _services;

    public DefaultScannerProviderFactory(IServiceProvider services) {
        this._services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public IScannerProvider Create() {
#if WINDOWS
        var aux = this._services.GetService(typeof(TwainAuxScannerProvider)) as TwainAuxScannerProvider;
        if (aux?.IsAvailable == true) {
            return aux;
        }
#endif
        return this._services.GetService(typeof(TwainXScannerProvider)) as TwainXScannerProvider
            ?? new TwainXScannerProvider();
    }

    public IScannerProvider CreateTwainX() =>
        this._services.GetService(typeof(TwainXScannerProvider)) as TwainXScannerProvider
        ?? new TwainXScannerProvider();

    public IScannerProvider Create(ScannerProviderOptions options) {
        if (options == null) {
            throw new ArgumentNullException(nameof(options));
        }
        return options.Backend switch {
            ScannerBackend.TwainX => this.CreateTwainX(options.DsmPath),
            ScannerBackend.TwainAux => this.CreateTwainAux(options.HostPath),
            _ => this.Create(),
        };
    }

    private IScannerProvider CreateTwainX(string? dsmPath) {
        if (string.IsNullOrWhiteSpace(dsmPath)) {
            return this.CreateTwainX();
        }
        return new TwainXScannerProvider(new TwainXScannerProviderOptions {
            DsmPath = dsmPath,
        });
    }

#if WINDOWS
    private IScannerProvider CreateTwainAux(string? hostPath) {
        if (string.IsNullOrWhiteSpace(hostPath)) {
            var aux = this._services.GetService(typeof(TwainAuxScannerProvider)) as TwainAuxScannerProvider;
            if (aux != null) {
                return aux;
            }
        }
        return new TwainAuxScannerProvider(new TwainAuxScannerProviderOptions {
            HostPath = hostPath,
        });
    }
#else
    private IScannerProvider CreateTwainAux(string? hostPath) =>
        throw new NotSupportedException("Бэкенд twain-aux доступен только в Windows-сборке.");
#endif
}
