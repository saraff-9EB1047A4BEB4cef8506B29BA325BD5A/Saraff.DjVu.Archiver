using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

internal sealed class MountControlServer : IDisposable {

    private const int MaxRequestLength = 4096;
    private const int MaxActiveClients = 8;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    private readonly Func<string, Task<bool>> unmountHandler;
    private readonly CancellationTokenSource cancellation = new();
    private readonly string token;
    private readonly object startSyncRoot = new();
    private TcpListener? listener;
    private Task? acceptTask;
    private int activeClients;
    private bool started;
    private bool disposed;

    public MountControlServer(Func<string, Task<bool>> unmountHandler) {
        this.unmountHandler = unmountHandler ?? throw new ArgumentNullException(nameof(unmountHandler));
        this.token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
    }

    public string Token => this.token;

    public string? Endpoint { get; private set; }

    public void EnsureStarted() {
        lock (this.startSyncRoot) {
            if (this.started || this.disposed) {
                return;
            }
            this.listener = new TcpListener(IPAddress.Loopback, 0);
            this.listener.Start();
            int port = ((IPEndPoint)this.listener.LocalEndpoint).Port;
            this.Endpoint = "127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
            this.started = true;
            this.acceptTask = Task.Run(this.AcceptLoopAsync);
        }
    }

    public void Dispose() {
        if (this.disposed) {
            return;
        }
        this.disposed = true;
        try {
            this.cancellation.Cancel();
        } catch (ObjectDisposedException) {
        }
        try {
            this.listener?.Stop();
        } catch (SocketException) {
        }
        this.cancellation.Dispose();
    }

    public static async Task<bool> TrySendUnmountAsync(
        MountStatus status,
        CancellationToken cancellationToken = default) {

        if (string.IsNullOrWhiteSpace(status.ControlEndpoint)
            || string.IsNullOrWhiteSpace(status.ControlToken)) {
            return false;
        }
        int colon = status.ControlEndpoint!.LastIndexOf(':');
        if (colon <= 0
            || !int.TryParse(
                status.ControlEndpoint.Substring(colon + 1),
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out int port)) {
            return false;
        }
        string host = status.ControlEndpoint.Substring(0, colon);
        try {
            using var client = new TcpClient();
            using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)) {
                connectTimeout.CancelAfter(ConnectTimeout);
                await client.ConnectAsync(host, port, connectTimeout.Token).ConfigureAwait(false);
            }
            using NetworkStream stream = client.GetStream();
            using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            responseTimeout.CancelAfter(ResponseTimeout);
            string encodedPoint = Convert.ToBase64String(Encoding.UTF8.GetBytes(status.MountPoint));
            byte[] request = Encoding.UTF8.GetBytes("unmount " + status.ControlToken + " " + encodedPoint + "\n");
            await stream.WriteAsync(request, responseTimeout.Token).ConfigureAwait(false);
            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024,
                leaveOpen: true);
            string? response = await reader.ReadLineAsync(responseTimeout.Token).ConfigureAwait(false);
            return string.Equals(response?.Trim(), "OK", StringComparison.Ordinal);
        } catch (Exception exception) when (
            exception is IOException
            || exception is SocketException
            || exception is OperationCanceledException) {
            return false;
        }
    }

    private async Task AcceptLoopAsync() {
        while (!this.cancellation.IsCancellationRequested) {
            TcpClient client;
            try {
                client = await this.listener!.AcceptTcpClientAsync(this.cancellation.Token).ConfigureAwait(false);
            } catch (Exception exception) when (
                exception is OperationCanceledException
                || exception is ObjectDisposedException
                || exception is SocketException) {
                break;
            }
            if (Interlocked.Increment(ref this.activeClients) > MaxActiveClients) {
                Interlocked.Decrement(ref this.activeClients);
                try {
                    client.Close();
                } catch (Exception) {
                }
                continue;
            }
            _ = Task.Run(async () => {
                try {
                    await this.HandleClientAsync(client).ConfigureAwait(false);
                } finally {
                    Interlocked.Decrement(ref this.activeClients);
                }
            });
        }
    }

    private async Task HandleClientAsync(TcpClient client) {
        try {
            using (client) {
                using NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    bufferSize: 1024,
                    leaveOpen: true);
                string? line;
                using (var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(this.cancellation.Token)) {
                    readTimeout.CancelAfter(RequestTimeout);
                    line = await ReadLineLimitedAsync(reader, MaxRequestLength, readTimeout.Token).ConfigureAwait(false);
                }
                bool ok = false;
                if (!string.IsNullOrWhiteSpace(line)) {
                    string[] parts = line!.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 3
                        && string.Equals(parts[0], "unmount", StringComparison.Ordinal)
                        && TokenMatches(parts[1], this.token)) {
                        try {
                            string mountPoint = Encoding.UTF8.GetString(Convert.FromBase64String(parts[2]));
                            ok = await this.unmountHandler(mountPoint).ConfigureAwait(false);
                        } catch (Exception) {
                            ok = false;
                        }
                    }
                }
                byte[] response = Encoding.UTF8.GetBytes(ok ? "OK\n" : "ERR\n");
                using var writeTimeout = CancellationTokenSource.CreateLinkedTokenSource(this.cancellation.Token);
                writeTimeout.CancelAfter(ResponseTimeout);
                await stream.WriteAsync(response, writeTimeout.Token).ConfigureAwait(false);
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is SocketException
            || exception is OperationCanceledException
            || exception is ObjectDisposedException) {
        }
    }

    private static bool TokenMatches(string candidate, string expected) {
        byte[] candidateBytes = Encoding.UTF8.GetBytes(candidate);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(expected);
        return candidateBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(candidateBytes, expectedBytes);
    }

    private static async Task<string?> ReadLineLimitedAsync(
        StreamReader reader,
        int maxLength,
        CancellationToken cancellationToken) {

        var builder = new StringBuilder();
        char[] buffer = new char[1];
        while (true) {
            int read = await reader.ReadAsync(buffer.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            if (read <= 0) {
                return builder.Length == 0 ? null : builder.ToString();
            }
            char value = buffer[0];
            if (value == '\n') {
                return builder.ToString();
            }
            if (value == '\r') {
                continue;
            }
            if (builder.Length >= maxLength) {
                return null;
            }
            builder.Append(value);
        }
    }
}
