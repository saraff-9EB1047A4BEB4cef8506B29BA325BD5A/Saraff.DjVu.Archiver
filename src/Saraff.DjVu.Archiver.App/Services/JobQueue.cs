using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.App.Services;

public enum JobState {
    Queued,
    Running,
    Paused,
    Completed,
    Failed,
    Canceled,
}

public sealed record JobResult(string? Summary = null, string? OutputPath = null, string? CliCommand = null);

public sealed record JobLogEntry(DateTimeOffset Timestamp, string Message, string Level = "Info") {
    public string TimeText => Timestamp.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public string LevelText => this.Level;
}

public sealed partial class JobItem : ObservableObject {

    internal ManualResetEventSlim PauseGate { get; } = new(initialState: true);

    internal CancellationTokenSource? Cancellation { get; set; }

    internal Func<JobContext, Task<JobResult?>>? Work { get; set; }

    internal TaskCompletionSource<JobResult?> CompletionSource { get; set; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<JobResult?> Completion => this.CompletionSource.Task;

    public Guid Id { get; } = Guid.NewGuid();

    public string Title { get; init; } = "";

    public string KindKey { get; init; } = "Other";

    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    public ObservableCollection<JobLogEntry> Logs { get; } = new();

    [ObservableProperty]
    private JobState state;

    [ObservableProperty]
    private string kindLabel = "";

    [ObservableProperty]
    private string statusLabel = "";

    [ObservableProperty]
    private string progressText = "";

    [ObservableProperty]
    private string result = "";

    [ObservableProperty]
    private string error = "";

    [ObservableProperty]
    private string? outputPath;

    [ObservableProperty]
    private double progressValue;

    [ObservableProperty]
    private double progressMaximum = 1;

    [ObservableProperty]
    private bool isProgressIndeterminate = true;

    [ObservableProperty]
    private string durationText = "";

    [ObservableProperty]
    private DateTimeOffset? startedAt;

    [ObservableProperty]
    private DateTimeOffset? finishedAt;

    public bool IsTerminal => this.State is JobState.Completed or JobState.Failed or JobState.Canceled;

    public bool CanPause => this.State is JobState.Running or JobState.Paused;

    public bool CanCancel => this.State is JobState.Queued or JobState.Running or JobState.Paused;

    public bool CanRetry => this.State is JobState.Failed or JobState.Canceled;

    public bool HasOutput => !string.IsNullOrWhiteSpace(this.OutputPath);

    public bool IsPaused => this.State == JobState.Paused;

    public string PauseLabel => this.State == JobState.Paused
        ? Loc.T("Jobs.Resume")
        : Loc.T("Jobs.Pause");

    public void RefreshLocalization() {
        this.KindLabel = Loc.T("JobKind." + this.KindKey);
        this.StatusLabel = Loc.T("JobState." + this.State);
        this.OnPropertyChanged(nameof(this.PauseLabel));
    }

    internal void AddLog(JobLogEntry entry) {
        this.Logs.Add(entry);
    }

    partial void OnStateChanged(JobState value) {
        this.StatusLabel = Loc.T("JobState." + value);
        this.OnPropertyChanged(nameof(this.IsTerminal));
        this.OnPropertyChanged(nameof(this.CanPause));
        this.OnPropertyChanged(nameof(this.CanCancel));
        this.OnPropertyChanged(nameof(this.CanRetry));
        this.OnPropertyChanged(nameof(this.IsPaused));
        this.OnPropertyChanged(nameof(this.PauseLabel));
    }

    partial void OnOutputPathChanged(string? value) {
        this.OnPropertyChanged(nameof(this.HasOutput));
    }
}

public sealed class JobContext {

    private readonly SynchronizationContext? _uiContext;
    private readonly CancellationToken _token;

    internal JobContext(JobItem job, CancellationToken token, SynchronizationContext? uiContext) {
        this.Job = job;
        this._token = token;
        this._uiContext = uiContext;
    }

    public JobItem Job { get; }

    public CancellationToken CancellationToken => this._token;

    public void ReportLog(string message, string level = "Info") {
        this.Post(() => this.Job.AddLog(new JobLogEntry(DateTimeOffset.Now, message, level)));
    }

    public IProgress<ArchiveProgress> CreateProgress(string defaultStage) {
        return new PausableProgress(this, report => {
            string stage = FormatStage(report.Stage);
            if (string.IsNullOrWhiteSpace(stage)) {
                stage = defaultStage.TrimEnd('.');
            }
            string text = report.Total > 0
                ? Loc.F("Progress.Of", stage, report.Current, report.Total)
                : stage;
            if (!string.IsNullOrWhiteSpace(report.Message)) {
                text += " · " + report.Message;
            }
            bool indeterminate = report.Total <= 0;
            double maximum = Math.Max(1, report.Total);
            double value = Math.Min(report.Current, report.Total);
            this.Post(() => {
                if (this.Job.State is JobState.Running or JobState.Paused) {
                    this.Job.IsProgressIndeterminate = indeterminate;
                    this.Job.ProgressMaximum = maximum;
                    this.Job.ProgressValue = value;
                    this.Job.ProgressText = text;
                }
            });
        });
    }

    internal void Post(Action action) {
        if (this._uiContext != null) {
            this._uiContext.Post(_ => action(), null);
        } else {
            action();
        }
    }

    internal void WaitIfPaused() {
        while (!this.Job.PauseGate.IsSet) {
            this._token.ThrowIfCancellationRequested();
            WaitHandle.WaitAny(new[] {
                this.Job.PauseGate.WaitHandle,
                this._token.WaitHandle,
            });
            this._token.ThrowIfCancellationRequested();
        }
    }

    private static string FormatStage(string? stage) {
        return stage switch {
            "encode" => Loc.T("Progress.Stage.Encode"),
            "pages" => Loc.T("Progress.Stage.Pages"),
            "read" => Loc.T("Progress.Stage.Read"),
            "write" => Loc.T("Progress.Stage.Write"),
            "text" => Loc.T("Progress.Stage.Text"),
            "ocr" => Loc.T("Progress.Stage.Ocr"),
            "extract" => Loc.T("Progress.Stage.Extract"),
            "save" => Loc.T("Progress.Stage.Save"),
            "print" => Loc.T("Progress.Stage.Print"),
            "print-spool" => Loc.T("Progress.Stage.PrintSpool"),
            _ => "",
        };
    }

    private sealed class PausableProgress : IProgress<ArchiveProgress> {

        private readonly JobContext _context;
        private readonly Action<ArchiveProgress> _handler;

        public PausableProgress(JobContext context, Action<ArchiveProgress> handler) {
            this._context = context;
            this._handler = handler;
        }

        public void Report(ArchiveProgress value) {
            this._context.WaitIfPaused();
            this._context._token.ThrowIfCancellationRequested();
            this._handler(value);
        }
    }
}

public sealed class JobQueue : IDisposable {

    private readonly SynchronizationContext? _uiContext;
    private bool _pumping;
    private TaskCompletionSource<bool>? _resumeSignal;

    public JobQueue() {
        this._uiContext = SynchronizationContext.Current;
        LocalizationManager.LanguageChanged += this.RefreshLocalization;
    }

    public ObservableCollection<JobItem> Jobs { get; } = new();

    public JobItem? ActiveJob { get; private set; }

    public bool IsQueuePaused { get; private set; }

    public event Action? ActiveJobChanged;

    public event Action? QueueStateChanged;

    public event Action<JobLogEntry>? JournalLogged;

    public JobItem Enqueue(
        string title,
        string kindKey,
        Func<JobContext, Task<JobResult?>> work) {

        var job = new JobItem {
            Title = title,
            KindKey = kindKey,
            Work = work,
        };
        job.RefreshLocalization();
        job.StatusLabel = Loc.T("JobState.Queued");
        this.Jobs.Add(job);
        this.AddLog(job, Loc.T("JobLog.Queued"), "Info");
        this.QueueStateChanged?.Invoke();
        this.EnsurePump();
        return job;
    }

    public void PauseAll() {
        this.IsQueuePaused = true;
        if (this.ActiveJob != null) {
            this.PauseJob(this.ActiveJob, logQueueMessage: false);
        }
        this.JournalLogged?.Invoke(new JobLogEntry(DateTimeOffset.Now, Loc.T("JobLog.QueuePaused"), "Info"));
        this.QueueStateChanged?.Invoke();
        this.ActiveJobChanged?.Invoke();
    }

    public void ResumeAll() {
        this.IsQueuePaused = false;
        if (this.ActiveJob != null && this.ActiveJob.State == JobState.Paused) {
            this.ResumeJob(this.ActiveJob, logQueueMessage: false);
        }
        this.JournalLogged?.Invoke(new JobLogEntry(DateTimeOffset.Now, Loc.T("JobLog.QueueResumed"), "Info"));
        TaskCompletionSource<bool>? signal = this._resumeSignal;
        this._resumeSignal = null;
        signal?.TrySetResult(true);
        this.QueueStateChanged?.Invoke();
        this.ActiveJobChanged?.Invoke();
        this.EnsurePump();
    }

    public void TogglePause(JobItem? job) {
        if (job == null) {
            return;
        }
        if (job.State == JobState.Paused) {
            this.ResumeJob(job, logQueueMessage: true);
        } else if (job.State == JobState.Running) {
            this.PauseJob(job, logQueueMessage: true);
        }
    }

    public void PauseJob(JobItem job, bool logQueueMessage = true) {
        if (job.State != JobState.Running) {
            return;
        }
        job.State = JobState.Paused;
        job.PauseGate.Reset();
        this.AddLog(job, Loc.T("JobLog.Paused"), "Info");
        this.QueueStateChanged?.Invoke();
        if (ReferenceEquals(job, this.ActiveJob)) {
            this.ActiveJobChanged?.Invoke();
        }
    }

    public void ResumeJob(JobItem job, bool logQueueMessage = true) {
        if (job.State != JobState.Paused) {
            return;
        }
        job.State = JobState.Running;
        job.PauseGate.Set();
        this.AddLog(job, Loc.T("JobLog.Resumed"), "Info");
        this.QueueStateChanged?.Invoke();
        if (ReferenceEquals(job, this.ActiveJob)) {
            this.ActiveJobChanged?.Invoke();
        }
    }

    public void CancelJob(JobItem job) {
        if (job.IsTerminal) {
            return;
        }
        if (job.State == JobState.Queued) {
            job.State = JobState.Canceled;
            job.Result = Loc.T("JobState.Canceled");
            job.IsProgressIndeterminate = false;
            job.ProgressText = Loc.T("JobState.Canceled");
            this.AddLog(job, Loc.T("JobLog.Canceled"), "Warning");
            job.CompletionSource.TrySetResult(null);
            this.QueueStateChanged?.Invoke();
            return;
        }
        job.Cancellation?.Cancel();
        job.PauseGate.Set();
        this.QueueStateChanged?.Invoke();
        this.ActiveJobChanged?.Invoke();
    }

    public void CancelActive() {
        if (this.ActiveJob != null) {
            this.CancelJob(this.ActiveJob);
        }
    }

    public void Retry(JobItem job) {
        if (!job.CanRetry || job.Work == null) {
            return;
        }
        job.Error = "";
        job.Result = "";
        job.OutputPath = null;
        job.ProgressText = "";
        job.ProgressValue = 0;
        job.ProgressMaximum = 1;
        job.IsProgressIndeterminate = true;
        job.DurationText = "";
        job.StartedAt = null;
        job.FinishedAt = null;
        job.PauseGate.Set();
        job.CompletionSource = new TaskCompletionSource<JobResult?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        job.State = JobState.Queued;
        this.AddLog(job, Loc.T("JobLog.Retry"), "Info");
        this.QueueStateChanged?.Invoke();
        this.EnsurePump();
    }

    public void RetryFailed() {
        foreach (JobItem job in this.Jobs.Where(job => job.CanRetry).ToArray()) {
            this.Retry(job);
        }
    }

    public string BuildReportText() {
        var builder = new StringBuilder();
        builder.AppendLine(Loc.T("JobReport.Header"));
        builder.AppendLine(Loc.F("JobReport.Generated", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture)));
        int completed = this.Jobs.Count(job => job.State == JobState.Completed);
        int failed = this.Jobs.Count(job => job.State == JobState.Failed);
        int canceled = this.Jobs.Count(job => job.State == JobState.Canceled);
        builder.AppendLine(Loc.F("JobReport.Summary", this.Jobs.Count, completed, failed, canceled));
        builder.AppendLine();
        foreach (JobItem job in this.Jobs) {
            builder.AppendLine(string.Format(
                CultureInfo.InvariantCulture,
                "[{0}] {1} ({2}) — {3}{4}",
                job.CreatedAt.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                job.Title,
                job.KindLabel,
                job.StatusLabel,
                string.IsNullOrWhiteSpace(job.Result) ? "" : ": " + job.Result));
            foreach (JobLogEntry entry in job.Logs) {
                builder.AppendLine("    " + entry.TimeText + " " + entry.Message);
            }
        }
        return builder.ToString();
    }

    public void RefreshLocalization() {
        foreach (JobItem job in this.Jobs) {
            job.RefreshLocalization();
        }
    }

    public void Dispose() {
        LocalizationManager.LanguageChanged -= this.RefreshLocalization;
        foreach (JobItem job in this.Jobs.Where(job => !job.IsTerminal).ToArray()) {
            this.CancelJob(job);
        }
        this.IsQueuePaused = false;
        TaskCompletionSource<bool>? signal = this._resumeSignal;
        this._resumeSignal = null;
        signal?.TrySetResult(true);
    }

    private void AddLog(JobItem job, string message, string level) {
        var entry = new JobLogEntry(DateTimeOffset.Now, message, level);
        job.AddLog(entry);
        this.JournalLogged?.Invoke(entry);
    }

    private void EnsurePump() {
        if (this._pumping) {
            return;
        }
        this._pumping = true;
        _ = this.PumpAsync();
    }

    private async Task PumpAsync() {
        try {
            while (true) {
                while (this.IsQueuePaused) {
                    var signal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    this._resumeSignal = signal;
                    await signal.Task.ConfigureAwait(true);
                }
                JobItem? job = this.Jobs.FirstOrDefault(candidate => candidate.State == JobState.Queued);
                if (job == null) {
                    break;
                }
                await this.RunJobAsync(job).ConfigureAwait(true);
            }
        } finally {
            this._pumping = false;
            if (!this.IsQueuePaused && this.Jobs.Any(candidate => candidate.State == JobState.Queued)) {
                this.EnsurePump();
            }
        }
    }

    private async Task RunJobAsync(JobItem job) {
        this.ActiveJob = job;
        job.State = JobState.Running;
        job.ProgressText = Loc.T("JobState.Running");
        job.StartedAt = DateTimeOffset.Now;
        job.PauseGate.Set();
        var cancellation = new CancellationTokenSource();
        job.Cancellation = cancellation;
        this.AddLog(job, Loc.T("JobLog.Started"), "Info");
        this.ActiveJobChanged?.Invoke();
        this.QueueStateChanged?.Invoke();
        try {
            var context = new JobContext(job, cancellation.Token, this._uiContext);
            JobResult? result = await job.Work!(context).ConfigureAwait(true);
            job.Result = result?.Summary ?? Loc.T("JobState.Completed");
            job.OutputPath = result?.OutputPath;
            job.IsProgressIndeterminate = false;
            job.ProgressValue = job.ProgressMaximum;
            job.ProgressText = Loc.T("JobState.Completed");
            job.State = JobState.Completed;
            this.AddLog(job, Loc.T("JobLog.Completed"), "Info");
            job.CompletionSource.TrySetResult(result);
        } catch (OperationCanceledException) {
            job.State = JobState.Canceled;
            job.Result = Loc.T("JobState.Canceled");
            job.IsProgressIndeterminate = false;
            job.ProgressText = Loc.T("JobState.Canceled");
            this.AddLog(job, Loc.T("JobLog.Canceled"), "Warning");
            job.CompletionSource.TrySetResult(null);
        } catch (Exception exception) {
            job.Error = exception.Message;
            job.Result = Loc.F("JobLog.Failed", exception.Message);
            job.IsProgressIndeterminate = false;
            job.ProgressText = Loc.T("JobState.Failed");
            job.State = JobState.Failed;
            this.AddLog(job, Loc.F("JobLog.Failed", exception.Message), "Error");
            job.CompletionSource.TrySetResult(null);
        } finally {
            job.FinishedAt = DateTimeOffset.Now;
            if (job.StartedAt is { } started) {
                TimeSpan duration = job.FinishedAt.Value - started;
                job.DurationText = duration.TotalHours >= 1
                    ? duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture)
                    : duration.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
            }
            job.PauseGate.Set();
            job.Cancellation = null;
            cancellation.Dispose();
            this.ActiveJob = null;
            this.ActiveJobChanged?.Invoke();
            this.QueueStateChanged?.Invoke();
        }
    }
}
