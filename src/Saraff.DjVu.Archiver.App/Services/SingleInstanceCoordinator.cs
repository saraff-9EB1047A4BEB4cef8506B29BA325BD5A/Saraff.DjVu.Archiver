using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.App.Services;

/// <summary>
/// Keeps a single GUI instance and forwards shell requests to it.
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable {

    private static readonly string MutexName = OperatingSystem.IsWindows()
        ? @"Local\SARAFF.DjVuFolio.Instance"
        : "SARAFF.DjVuFolio.Instance";
    private const string PipeName = "SARAFF.DjVuFolio.Instance";
    private static readonly PipeOptions CurrentUserPipeOption = OperatingSystem.IsWindows()
        ? PipeOptions.CurrentUserOnly
        : PipeOptions.None;

    private static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Action<StartupRequest> _onRequest;
    private bool _disposed;

    private SingleInstanceCoordinator(Mutex mutex, Action<StartupRequest> onRequest) {
        this._mutex = mutex;
        this._onRequest = onRequest;
    }

    public static SingleInstanceCoordinator? TryAcquire(Action<StartupRequest> onRequest) {
        try {
            var mutex = new Mutex(initiallyOwned: false, MutexName, out bool createdNew);
            if (!createdNew) {
                mutex.Dispose();
                return null;
            }
            var coordinator = new SingleInstanceCoordinator(mutex, onRequest);
            coordinator.StartServer();
            return coordinator;
        } catch (UnauthorizedAccessException) {
            return null;
        } catch (IOException) {
            return null;
        }
    }

    public static bool TrySend(StartupRequest request, int timeoutMilliseconds = 1500) {
        try {
            using var client = new NamedPipeClientStream(
                ".",
                PipeName,
                PipeDirection.Out,
                CurrentUserPipeOption);
            client.Connect(timeoutMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(JsonSerializer.Serialize(request, JsonOptions));
            return true;
        } catch (TimeoutException) {
            return false;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private void StartServer() {
        _ = Task.Run(this.ListenAsync);
    }

    private async Task ListenAsync() {
        while (!this._cancellation.IsCancellationRequested) {
            try {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | CurrentUserPipeOption);
                await server.WaitForConnectionAsync(this._cancellation.Token);
                using var reader = new StreamReader(server, Encoding.UTF8);
                string? line = await reader.ReadLineAsync(this._cancellation.Token);
                if (string.IsNullOrWhiteSpace(line)) {
                    continue;
                }
                StartupRequest? request = null;
                try {
                    request = JsonSerializer.Deserialize<StartupRequest>(line, JsonOptions);
                } catch (JsonException) {
                }
                if (request != null) {
                    this._onRequest(request);
                }
            } catch (OperationCanceledException) {
                break;
            } catch (IOException) when (this._cancellation.IsCancellationRequested) {
                break;
            } catch (IOException) {
                await Task.Delay(100);
            } catch (UnauthorizedAccessException) {
                await Task.Delay(250);
            } catch (ObjectDisposedException) {
                break;
            }
        }
    }

    public void Dispose() {
        if (this._disposed) {
            return;
        }
        this._disposed = true;
        this._cancellation.Cancel();
        this._cancellation.Dispose();
        this._mutex.Dispose();
    }
}
