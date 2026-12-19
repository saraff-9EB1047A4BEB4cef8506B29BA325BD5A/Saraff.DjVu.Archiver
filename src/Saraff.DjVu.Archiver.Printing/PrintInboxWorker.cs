using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Options for the print inbox worker.
/// </summary>
public sealed class PrintInboxWorkerOptions {

    public string InboxDirectory { get; set; } = PrintPaths.DefaultInboxDirectory;

    public PrintJobProcessor? Processor { get; set; }

    public TimeSpan StabilityDelay { get; set; } = TimeSpan.FromMilliseconds(300);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(250);

    public bool KeepProcessedSource { get; set; }

    public Action<PrintJobOutcome>? JobCompleted { get; set; }

    public Action<Exception>? ErrorOccurred { get; set; }
}

/// <summary>
/// Watches the print inbox and converts complete PDF jobs into DjVu.
/// </summary>
public sealed class PrintInboxWorker {

    private static readonly JsonSerializerOptions OutcomeJsonOptions = new() {
        PropertyNameCaseInsensitive = true,
    };

    private readonly PrintInboxWorkerOptions _options;

    public PrintInboxWorker(PrintInboxWorkerOptions options) {
        this._options = options ?? throw new ArgumentNullException(nameof(options));
        this.InboxDirectory = Path.GetFullPath(options.InboxDirectory);
        this.WorkDirectory = Path.Combine(this.InboxDirectory, PrintPaths.WorkDirectoryName);
        this.ProcessedDirectory = Path.Combine(this.InboxDirectory, PrintPaths.ProcessedDirectoryName);
        this.FailedDirectory = Path.Combine(this.InboxDirectory, PrintPaths.FailedDirectoryName);
    }

    public string InboxDirectory { get; }

    public string WorkDirectory { get; }

    public string ProcessedDirectory { get; }

    public string FailedDirectory { get; }

    /// <summary>
    /// Processes all ready jobs currently present in the inbox.
    /// </summary>
    public IReadOnlyList<PrintJobOutcome> Sweep(CancellationToken cancellationToken = default) {
        this.EnsureDirectories();
        PrintJobProcessor processor = this._options.Processor
            ?? throw new InvalidOperationException("A print job processor is required.");
        var outcomes = new List<PrintJobOutcome>();
        this.RecoverWork(processor, outcomes, cancellationToken);
        IEnumerable<string> files = Directory
            .EnumerateFiles(this.InboxDirectory, "*.pdf", SearchOption.TopDirectoryOnly)
            .OrderBy(path => File.GetLastWriteTimeUtc(path))
            .ThenBy(path => path, StringComparer.OrdinalIgnoreCase);
        foreach (string file in files) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!this.IsFileReady(file)) {
                continue;
            }
            ClaimedJob? claim = this.TryClaim(file);
            if (claim == null) {
                continue;
            }
            this.ProcessAndComplete(claim, processor, outcomes, cancellationToken);
        }
        return outcomes;
    }

    /// <summary>
    /// Runs the inbox watcher until cancellation is requested.
    /// </summary>
    public async Task RunAsync(CancellationToken cancellationToken) {
        this.EnsureDirectories();
        using var signal = new SemaphoreSlim(0);
        using FileSystemWatcher? watcher = this.CreateWatcher(signal);
        try {
            while (!cancellationToken.IsCancellationRequested) {
                try {
                    this.Sweep(cancellationToken);
                } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
                    break;
                } catch (Exception exception) {
                    this.NotifyError(exception);
                }
                while (signal.Wait(0)) {
                }
                try {
                    await signal.WaitAsync(this._options.PollInterval, cancellationToken).ConfigureAwait(false);
                } catch (OperationCanceledException) {
                    break;
                }
            }
        } finally {
            watcher?.EnableRaisingEvents = false;
        }
    }

    private void RecoverWork(
        PrintJobProcessor processor,
        List<PrintJobOutcome> outcomes,
        CancellationToken cancellationToken) {

        IEnumerable<string> files;
        try {
            files = Directory
                .EnumerateFiles(this.WorkDirectory, "*.pdf", SearchOption.TopDirectoryOnly)
                .OrderBy(path => File.GetLastWriteTimeUtc(path))
                .ThenBy(path => path, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        } catch (IOException) {
            return;
        } catch (UnauthorizedAccessException) {
            return;
        }
        foreach (string file in files) {
            cancellationToken.ThrowIfCancellationRequested();
            ClaimedJob? claim = TryAcquireRecovery(file);
            if (claim == null) {
                continue;
            }
            PrintJobOutcome? completed = this.ReadOutcomeMarker(claim);
            if (completed != null) {
                if (this.Complete(claim, completed)) {
                    claim.Dispose();
                    outcomes.Add(completed);
                    this.NotifyCompleted(completed);
                } else {
                    claim.Release();
                }
                continue;
            }
            this.ProcessAndComplete(claim, processor, outcomes, cancellationToken);
        }
    }

    private void ProcessAndComplete(
        ClaimedJob claim,
        PrintJobProcessor processor,
        List<PrintJobOutcome> outcomes,
        CancellationToken cancellationToken) {

        PrintJobOutcome outcome;
        try {
            outcome = processor.Process(claim.PdfPath, cancellationToken);
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            this.ReturnToInbox(claim.PdfPath);
            claim.Dispose();
            throw;
        } catch (Exception exception) {
            outcome = new PrintJobOutcome(claim.PdfPath, null, 0, false, exception.Message);
        }
        this.WriteOutcomeMarker(claim, outcome);
        if (this.Complete(claim, outcome)) {
            claim.Dispose();
            outcomes.Add(outcome);
            this.NotifyCompleted(outcome);
        } else {
            claim.Release();
        }
    }

    private void NotifyCompleted(PrintJobOutcome outcome) {
        try {
            this._options.JobCompleted?.Invoke(outcome);
        } catch (Exception exception) {
            this.NotifyError(exception);
        }
    }

    private void NotifyError(Exception exception) {
        try {
            this._options.ErrorOccurred?.Invoke(exception);
        } catch (Exception) {
        }
    }

    private void EnsureDirectories() {
        PrintPaths.EnsureInboxDirectories(this.InboxDirectory);
    }

    private FileSystemWatcher? CreateWatcher(SemaphoreSlim signal) {
        try {
            var watcher = new FileSystemWatcher(this.InboxDirectory, "*.pdf") {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                IncludeSubdirectories = false,
            };
            watcher.Created += (_, _) => Release(signal);
            watcher.Changed += (_, _) => Release(signal);
            watcher.Renamed += (_, _) => Release(signal);
            watcher.Error += (_, _) => Release(signal);
            watcher.EnableRaisingEvents = true;
            return watcher;
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private static void Release(SemaphoreSlim signal) {
        try {
            signal.Release();
        } catch (SemaphoreFullException) {
        } catch (ObjectDisposedException) {
        }
    }

    private bool IsFileReady(string path) {
        try {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0) {
                return false;
            }
            DateTime lastWriteUtc = info.LastWriteTimeUtc;
            if (DateTime.UtcNow - lastWriteUtc < this._options.StabilityDelay) {
                return false;
            }
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) {
            }
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private ClaimedJob? TryClaim(string path) {
        string name = Path.GetFileName(path);
        string claimed = Path.Combine(this.WorkDirectory, name);
        for (int attempt = 0; attempt < 4; attempt++) {
            if (attempt > 0 || File.Exists(claimed) || File.Exists(claimed + ".lock")) {
                string baseName = Path.GetFileNameWithoutExtension(name);
                string extension = Path.GetExtension(name);
                claimed = Path.Combine(
                    this.WorkDirectory,
                    baseName + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + extension);
            }
            FileStream? lockStream = TryCreateLock(claimed + ".lock");
            if (lockStream == null) {
                continue;
            }
            try {
                File.Move(path, claimed);
                return new ClaimedJob(claimed, lockStream);
            } catch (IOException) {
                lockStream.Dispose();
                TryDelete(claimed + ".lock");
                return null;
            } catch (UnauthorizedAccessException) {
                lockStream.Dispose();
                TryDelete(claimed + ".lock");
                return null;
            }
        }
        return null;
    }

    private static ClaimedJob? TryAcquireRecovery(string pdfPath) {
        FileStream? lockStream;
        try {
            lockStream = new FileStream(
                pdfPath + ".lock",
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
        if (!File.Exists(pdfPath)) {
            lockStream.Dispose();
            return null;
        }
        return new ClaimedJob(pdfPath, lockStream);
    }

    private static FileStream? TryCreateLock(string path) {
        try {
            return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        }
    }

    private void WriteOutcomeMarker(ClaimedJob claim, PrintJobOutcome outcome) {
        string marker = claim.OutcomePath;
        string temp = marker + ".tmp";
        try {
            File.WriteAllText(temp, JsonSerializer.Serialize(outcome));
            File.Move(temp, marker, overwrite: true);
        } catch (IOException) {
            TryDelete(temp);
        } catch (UnauthorizedAccessException) {
            TryDelete(temp);
        }
    }

    private PrintJobOutcome? ReadOutcomeMarker(ClaimedJob claim) {
        try {
            if (!File.Exists(claim.OutcomePath)) {
                return null;
            }
            return JsonSerializer.Deserialize<PrintJobOutcome>(
                File.ReadAllText(claim.OutcomePath),
                OutcomeJsonOptions);
        } catch (IOException) {
            return null;
        } catch (UnauthorizedAccessException) {
            return null;
        } catch (JsonException) {
            return null;
        }
    }

    private bool Complete(ClaimedJob claim, PrintJobOutcome outcome) {
        string sourceName = Path.GetFileName(claim.PdfPath);
        if (outcome.Success) {
            if (this._options.KeepProcessedSource) {
                return this.MoveToDirectory(claim.PdfPath, this.ProcessedDirectory, sourceName, out _);
            }
            return TryDelete(claim.PdfPath);
        }
        if (!this.MoveToDirectory(claim.PdfPath, this.FailedDirectory, sourceName, out string failedPath)) {
            return false;
        }
        try {
            File.WriteAllText(
                failedPath + ".error.txt",
                DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)
                + Environment.NewLine
                + (outcome.Error ?? "Unknown error"));
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
        return true;
    }

    private bool MoveToDirectory(
        string path,
        string directory,
        string preferredName,
        out string target) {

        target = Path.Combine(directory, preferredName);
        if (File.Exists(target)) {
            string name = Path.GetFileNameWithoutExtension(preferredName);
            string extension = Path.GetExtension(preferredName);
            target = Path.Combine(
                directory,
                name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8) + extension);
        }
        try {
            File.Move(path, target);
            return true;
        } catch (IOException) {
            target = path;
            return false;
        } catch (UnauthorizedAccessException) {
            target = path;
            return false;
        }
    }

    private void ReturnToInbox(string claimedPath) {
        string sourceName = Path.GetFileName(claimedPath);
        string target = Path.Combine(this.InboxDirectory, sourceName);
        try {
            if (!File.Exists(target)) {
                File.Move(claimedPath, target);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    private static bool TryDelete(string path) {
        try {
            File.Delete(path);
            return true;
        } catch (IOException) {
            return false;
        } catch (UnauthorizedAccessException) {
            return false;
        }
    }

    private sealed class ClaimedJob : IDisposable {

        private FileStream? _lockStream;

        public ClaimedJob(string pdfPath, FileStream lockStream) {
            this.PdfPath = pdfPath;
            this.LockPath = pdfPath + ".lock";
            this.OutcomePath = pdfPath + ".outcome.json";
            this._lockStream = lockStream;
        }

        public string PdfPath { get; }

        public string LockPath { get; }

        public string OutcomePath { get; }

        public void Release() {
            this._lockStream?.Dispose();
            this._lockStream = null;
            TryDelete(this.LockPath);
        }

        public void Dispose() {
            this.Release();
            TryDelete(this.OutcomePath);
        }
    }
}
