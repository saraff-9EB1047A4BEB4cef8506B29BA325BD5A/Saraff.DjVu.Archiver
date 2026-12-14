using System;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.Scanning;

/// <summary>
/// Runs TWAIN work on a dedicated STA thread where required.
/// </summary>
public static class StaThreadRunner {

    /// <summary>
    /// Runs a synchronous function on a dedicated background thread.
    /// </summary>
    public static Task<T> RunAsync<T>(Func<T> action, CancellationToken cancellationToken = default) {
        if (action == null) {
            throw new ArgumentNullException(nameof(action));
        }

        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => {
            try {
                cancellationToken.ThrowIfCancellationRequested();
                completion.TrySetResult(action());
            } catch (OperationCanceledException exception) {
                completion.TrySetCanceled(exception.CancellationToken);
            } catch (Exception exception) {
                completion.TrySetException(exception);
            }
        }) {
            IsBackground = true,
            Name = "SARAFF DjVuFolio TWAIN",
        };
        if (OperatingSystem.IsWindows()) {
            thread.SetApartmentState(ApartmentState.STA);
        }
        thread.Start();
        return completion.Task;
    }
}
