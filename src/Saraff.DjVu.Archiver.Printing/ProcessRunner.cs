using System.Diagnostics;
using System.Text;

namespace Saraff.DjVu.Archiver.Printing;

internal sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

internal static class ProcessRunner {

    private const int MaxCapturedCharacters = 64 * 1024;

    public static ProcessResult Run(
        string fileName,
        IReadOnlyList<string> arguments,
        int timeoutMilliseconds = 120000,
        IReadOnlyDictionary<string, string>? environment = null,
        CancellationToken cancellationToken = default) {

        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in arguments) {
            startInfo.ArgumentList.Add(argument);
        }
        if (environment != null) {
            foreach (KeyValuePair<string, string> variable in environment) {
                startInfo.Environment[variable.Key] = variable.Value;
            }
        }
        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Failed to start process: " + fileName);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeoutMilliseconds);
        Task<string> stdout = ReadBoundedAsync(process.StandardOutput, deadline.Token);
        Task<string> stderr = ReadBoundedAsync(process.StandardError, deadline.Token);
        try {
            process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult();
            Task.WhenAll(stdout, stderr).GetAwaiter().GetResult();
            return new ProcessResult(
                process.ExitCode,
                stdout.GetAwaiter().GetResult(),
                stderr.GetAwaiter().GetResult());
        } catch (OperationCanceledException) {
            KillProcess(process);
            if (cancellationToken.IsCancellationRequested) {
                throw new OperationCanceledException("Process canceled: " + fileName, cancellationToken);
            }
            throw new TimeoutException("Process timed out: " + fileName);
        }
    }

    private static void KillProcess(Process process) {
        try {
            if (!process.HasExited) {
                process.Kill(entireProcessTree: true);
            }
        } catch (InvalidOperationException) {
        } catch (System.ComponentModel.Win32Exception) {
        }
        try {
            process.WaitForExit(5000);
        } catch (InvalidOperationException) {
        }
    }

    private static async Task<string> ReadBoundedAsync(
        StreamReader reader,
        CancellationToken cancellationToken) {

        char[] buffer = new char[4096];
        var captured = new StringBuilder();
        int remaining = MaxCapturedCharacters;
        while (true) {
            int read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
            if (read == 0) {
                break;
            }
            if (remaining > 0) {
                int take = Math.Min(read, remaining);
                captured.Append(buffer, 0, take);
                remaining -= take;
            }
        }
        return captured.ToString();
    }
}
