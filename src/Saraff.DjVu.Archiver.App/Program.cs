using System;
using Avalonia;
using Saraff.DjVu.Archiver.App.Services;

namespace Saraff.DjVu.Archiver.App;

internal static class Program {

    private static readonly object RequestSync = new();
    private static Action<StartupRequest>? _requestHandler;
    private static StartupRequest? _pendingRequest;

    public static StartupRequest InitialRequest { get; private set; } = StartupRequest.Empty;

    public static string? StartupArchivePath => InitialRequest.ArchivePath;

    public static SingleInstanceCoordinator? Instance { get; private set; }

    public static event Action<StartupRequest>? StartupRequestReceived {
        add {
            if (value == null) {
                return;
            }
            StartupRequest? pending = null;
            lock (RequestSync) {
                _requestHandler += value;
                if (_pendingRequest != null) {
                    pending = _pendingRequest;
                    _pendingRequest = null;
                }
            }
            if (pending != null) {
                value(pending);
            }
        }
        remove {
            lock (RequestSync) {
                _requestHandler -= value;
            }
        }
    }

    [STAThread]
    public static void Main(string[] args) {
        InitialRequest = StartupRequest.Parse(args);
        SingleInstanceCoordinator? coordinator = SingleInstanceCoordinator.TryAcquire(OnRequestFromPipe);
        if (coordinator == null) {
            if (SingleInstanceCoordinator.TrySend(InitialRequest)) {
                return;
            }
        } else {
            Instance = coordinator;
        }
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }

    private static void OnRequestFromPipe(StartupRequest request) {
        Action<StartupRequest>? handler;
        lock (RequestSync) {
            handler = _requestHandler;
            if (handler == null) {
                _pendingRequest = request;
                return;
            }
        }
        handler(request);
    }
}
