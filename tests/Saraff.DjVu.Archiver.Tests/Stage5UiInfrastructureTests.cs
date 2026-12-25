using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.IoC;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using Saraff.DjVu.Archiver.Extraction;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Pdf;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

[Collection("Localization")]
public sealed class Stage5UiInfrastructureTests {

    [Fact]
    public void Localization_DictionariesHaveMatchingKeys() {
        var russian = LocalizationManager.GetKeys("ru").OrderBy(key => key, StringComparer.Ordinal).ToArray();
        var english = LocalizationManager.GetKeys("en").OrderBy(key => key, StringComparer.Ordinal).ToArray();
        Assert.Equal(russian, english);
        foreach (string key in russian) {
            LocalizationManager.SetLanguage("ru", notify: false);
            string ruValue = LocalizationManager.Get(key);
            LocalizationManager.SetLanguage("en", notify: false);
            string enValue = LocalizationManager.Get(key);
            Assert.False(string.IsNullOrWhiteSpace(ruValue), "Empty Russian localization: " + key);
            Assert.False(string.IsNullOrWhiteSpace(enValue), "Empty English localization: " + key);
        }
        LocalizationManager.SetLanguage("ru", notify: false);
    }

    [Fact]
    public void Localization_AllReferencedKeysExistInBothLanguages() {
        string root = FindRepositoryRoot();
        string appRoot = Path.Combine(root, "src", "Saraff.DjVu.Archiver.App");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var xamlKeys = new HashSet<string>(StringComparer.Ordinal);
        var dynamicResourcePattern = new Regex(@"\{DynamicResource\s+Loc_([A-Za-z0-9_]+)\}", RegexOptions.Compiled);
        var locCallPattern = new Regex(@"Loc\.(?:T|F)\(\s*""([A-Za-z0-9_.]+)""", RegexOptions.Compiled);
        foreach (string file in Directory.EnumerateFiles(appRoot, "*.axaml", SearchOption.AllDirectories)) {
            string content = File.ReadAllText(file);
            foreach (Match match in dynamicResourcePattern.Matches(content)) {
                xamlKeys.Add(match.Groups[1].Value);
            }
        }
        foreach (string file in Directory.EnumerateFiles(appRoot, "*.cs", SearchOption.AllDirectories)) {
            if (file.EndsWith("LocalizationStrings.cs", StringComparison.OrdinalIgnoreCase)
                || file.EndsWith("Localization.cs", StringComparison.OrdinalIgnoreCase)) {
                continue;
            }
            string content = File.ReadAllText(file);
            foreach (Match match in locCallPattern.Matches(content)) {
                string key = match.Groups[1].Value;
                if (!key.EndsWith(".", StringComparison.Ordinal)) {
                    keys.Add(key);
                }
            }
        }
        Assert.NotEmpty(keys);
        Assert.NotEmpty(xamlKeys);
        var russian = new HashSet<string>(LocalizationManager.GetKeys("ru"), StringComparer.Ordinal);
        var english = new HashSet<string>(LocalizationManager.GetKeys("en"), StringComparer.Ordinal);
        var normalizedRussian = new HashSet<string>(russian.Select(key => key.Replace('.', '_')), StringComparer.Ordinal);
        var normalizedEnglish = new HashSet<string>(english.Select(key => key.Replace('.', '_')), StringComparer.Ordinal);
        foreach (string key in keys) {
            Assert.True(russian.Contains(key), "Missing Russian localization key: " + key);
            Assert.True(english.Contains(key), "Missing English localization key: " + key);
        }
        foreach (string xamlKey in xamlKeys) {
            Assert.True(normalizedRussian.Contains(xamlKey), "Missing Russian XAML localization key: " + xamlKey);
            Assert.True(normalizedEnglish.Contains(xamlKey), "Missing English XAML localization key: " + xamlKey);
        }
    }

    [Fact]
    public void CliCommandBuilder_QuotesPathsAndBuildsCommands() {
        LocalizationManager.SetLanguage("ru", notify: false);
        string archive = @"C:\My Archives\book one.djvu";
        Assert.Equal("dvfolio tree 'C:\\My Archives\\book one.djvu'", CliCommandBuilder.TreeCommand(archive));
        string extract = CliCommandBuilder.ExtractCommand(
            archive,
            "Chapter 1/page 1.png",
            ArchiveExtractionFormat.PngImage,
            restorePaths: false,
            stripRoot: true,
            flat: false,
            overwrite: true);
        Assert.Contains("dvfolio extract 'C:\\My Archives\\book one.djvu'", extract);
        Assert.Contains("--out 'папка-вывода'", extract);
        Assert.Contains("--format png", extract);
        Assert.Contains("--node 'Chapter 1/page 1.png'", extract);
        Assert.Contains("--no-restore-paths", extract);
        Assert.Contains("--strip-root", extract);
        Assert.Contains("--overwrite", extract);
        Assert.DoesNotContain("--flat", extract);
        string pdf = CliCommandBuilder.ExportPdfCommand(archive, null, includeTextLayer: false, includeOutline: true, "out.pdf");
        Assert.Contains("--no-text", pdf);
        Assert.DoesNotContain("--no-outline", pdf);
        Assert.DoesNotContain("--overwrite", pdf);
        string tiff = CliCommandBuilder.ExportTiffCommand(archive, null, "out.tif");
        Assert.DoesNotContain("--overwrite", tiff);
        string ocr = CliCommandBuilder.OcrCommand(archive, "input", "eng", @"C:\tess data", replaceExisting: false);
        Assert.Contains("--lang eng", ocr);
        Assert.Contains("--tessdata 'C:\\tess data'", ocr);
        Assert.Contains("--no-replace", ocr);
        Assert.Contains("dvfolio rename", CliCommandBuilder.RenameCommand(archive, "input/a.png"));
        string move = CliCommandBuilder.MoveCommand(archive, "input/a.png");
        Assert.Contains("dvfolio move", move);
        Assert.Contains("'папка-назначения'", move);
        Assert.DoesNotContain("''", move);
        Assert.Contains("input", CliCommandBuilder.MoveCommand(archive, "input/a.png", "input"));
        Assert.Contains("--keep-pages", CliCommandBuilder.RemoveCommand(archive, "input/folder", keepPages: true));
        string add = CliCommandBuilder.AddCommand(
            archive,
            "input",
            new[] { "a.png", "b c.png" },
            "auto",
            300);
        Assert.Contains("dvfolio add", add);
        Assert.Contains("'b c.png'", add);
        Assert.Contains("--at input", add);
        Assert.Contains("--dpi 300", add);
        string create = CliCommandBuilder.CreateCommand(
            @"C:\out\docs",
            new[] { @"C:\Images" },
            new ArchiveCreationSettings("auto", 0, false, false, true) { Mode = ImportMode.PerFile },
            overwrite: true);
        Assert.Contains("--mode per-file", create);
        Assert.Contains("--no-root", create);
        Assert.Contains("--no-recursive", create);
        Assert.Contains("--overwrite", create);
        Assert.DoesNotContain("--flat", create);
        Assert.Equal("'100%file.djvu'", CliCommandBuilder.Quote("100%file.djvu"));
        if (OperatingSystem.IsWindows()) {
            Assert.Equal("'it''s.djvu'", CliCommandBuilder.Quote("it's.djvu"));
            Assert.Equal(@"C:\books\a.djvu", CliCommandBuilder.Quote(@"C:\books\a.djvu"));
        } else {
            Assert.Equal("'it'\\''s.djvu'", CliCommandBuilder.Quote("it's.djvu"));
            Assert.Equal("'a\\b'", CliCommandBuilder.Quote("a\\b"));
        }
    }

    [SkippableFact]
    public async Task ViewModel_QueuedEditDoesNotMutateNewlyOpenedArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archiveA = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string archiveB = Path.Combine(temp.Root, "second.djvu");
        File.Copy(archiveA, archiveB);
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archiveA));
            viewModel.ToggleQueuePause();
            Task<bool> openTask = viewModel.OpenAsync(archiveB);
            Task<bool> removeTask = viewModel.RemoveAsync("input/page-1.png", false);
            viewModel.ToggleQueuePause();
            Assert.True(await openTask);
            Assert.False(await removeTask);
            Assert.Equal(Path.GetFullPath(archiveB), viewModel.ArchivePath);
            Assert.Equal(2, ArchiveInspector.Read(archiveB).PageCount);
            Assert.Equal(2, ArchiveInspector.Read(archiveA).PageCount);
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public async Task ViewModel_OpenPromptsForUnsavedChangesBeforeReplacingArchive() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archiveA = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string archiveB = Path.Combine(temp.Root, "second.djvu");
        File.Copy(archiveA, archiveB);
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archiveA));
            Assert.True(await viewModel.RenameAsync("input/page-1.png", "cover.png"));
            Assert.True(viewModel.IsDirty);
            int prompts = 0;
            viewModel.UnsavedChangesPrompt = () => {
                prompts++;
                return Task.FromResult(UnsavedChangesChoice.Cancel);
            };
            Assert.False(await viewModel.OpenAsync(archiveB));
            Assert.Equal(1, prompts);
            Assert.True(viewModel.IsDirty);
            Assert.Equal(Path.GetFullPath(archiveA), viewModel.ArchivePath);
            Assert.NotNull(viewModel.FindNode("input/cover.png"));
            Assert.Equal(2, ArchiveInspector.Read(archiveB).PageCount);

            viewModel.UnsavedChangesPrompt = () => {
                prompts++;
                return Task.FromResult(UnsavedChangesChoice.Discard);
            };
            Assert.True(await viewModel.OpenAsync(archiveB));
            Assert.False(viewModel.IsDirty);
            Assert.Equal(Path.GetFullPath(archiveB), viewModel.ArchivePath);
            Assert.Equal(2, prompts);
            Assert.NotNull(ArchiveInspector.Read(archiveA).Tree.FindPage("input/page-1.png"));
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public async Task ViewModel_RetriedOpenPromptsBeforeDroppingNewEdits() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archiveA = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string archiveB = Path.Combine(temp.Root, "second.djvu");
        File.Copy(archiveA, archiveB);
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archiveA));
            viewModel.ToggleQueuePause();
            Task<bool> openTask = viewModel.OpenAsync(archiveB);
            JobItem openJob = viewModel.Jobs[^1];
            viewModel.CancelJob(openJob);
            Assert.False(await openTask);
            viewModel.ToggleQueuePause();
            Assert.Equal(JobState.Canceled, openJob.State);

            Assert.True(await viewModel.RenameAsync("input/page-1.png", "cover.png"));
            Assert.True(viewModel.IsDirty);
            viewModel.UnsavedChangesPrompt = () => Task.FromResult(UnsavedChangesChoice.Cancel);
            viewModel.RetryJob(openJob);
            await openJob.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Canceled, openJob.State);
            Assert.True(viewModel.IsDirty);
            Assert.Equal(Path.GetFullPath(archiveA), viewModel.ArchivePath);

            viewModel.UnsavedChangesPrompt = () => Task.FromResult(UnsavedChangesChoice.Discard);
            viewModel.RetryJob(openJob);
            await openJob.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Completed, openJob.State);
            Assert.False(viewModel.IsDirty);
            Assert.Equal(Path.GetFullPath(archiveB), viewModel.ArchivePath);
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public async Task ViewModel_SearchFilterSyncsSelectionAndCountsExplicitMatches() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        LocalizationManager.SetLanguage("ru", notify: false);
        using var temp = new TempDirectory();
        string input = Path.Combine(temp.Root, "flat");
        Directory.CreateDirectory(input);
        var sources = new List<string>();
        for (int i = 1; i <= 3; i++) {
            string source = Path.Combine(input, "page-" + i + ".png");
            WritePng(source, "PAGE " + i);
            sources.Add(source);
        }
        string flatArchive = Path.Combine(temp.Root, "flat.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = false,
            Recursive = true,
            PreserveHierarchy = false,
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }
        ArchiveCreator.Create(
            ImportPlanner.Create(request),
            flatArchive,
            Stage4EditSessionTests.CreateOptions());

        using var testContainer = TestServices.CreateContainer();

        using var testScope = testContainer.CreateScope();

        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(flatArchive));
            viewModel.SelectedNode = viewModel.FindNode("page-1.png");
            Assert.Equal("page-1.png", viewModel.SelectedPage?.Path);
            viewModel.SearchQuery = "page-2";
            Assert.Equal("page-2.png", viewModel.SelectedNode?.Path);
            Assert.Equal("page-2.png", viewModel.SelectedPage?.Path);
            Assert.Contains("1", viewModel.SearchSummary);

            string bundled = Stage4EditSessionTests.CreateBundledArchive(temp, 3);
            Assert.True(await viewModel.OpenAsync(bundled));
            viewModel.SearchQuery = "input";
            Assert.Contains("4", viewModel.SearchSummary);
        } finally {
            viewModel.Dispose();
        }
    }

    [Fact]
    public async Task JobQueue_RunsJobsSequentiallyAndTracksState() {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try {
            using var queue = new JobQueue();
            var order = new List<int>();
            var firstStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            JobItem first = queue.Enqueue("First", "Read", async context => {
                order.Add(1);
                firstStarted.TrySetResult(true);
                await releaseFirst.Task.ConfigureAwait(false);
                return new JobResult("done-1");
            });
            JobItem second = queue.Enqueue("Second", "Write", context => {
                order.Add(2);
                return Task.FromResult<JobResult?>(new JobResult("done-2"));
            });
            await firstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Single(order);
            Assert.Equal(JobState.Running, first.State);
            Assert.Equal(JobState.Queued, second.State);
            releaseFirst.TrySetResult(true);
            await Task.WhenAll(
                first.Completion.WaitAsync(TimeSpan.FromSeconds(5)),
                second.Completion.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(new[] { 1, 2 }, order);
            Assert.Equal(JobState.Completed, first.State);
            Assert.Equal(JobState.Completed, second.State);
            Assert.Equal("done-1", first.Result);
            Assert.Equal("done-2", second.Result);
            string report = queue.BuildReportText();
            Assert.Contains("First", report);
            Assert.Contains("Second", report);
        } finally {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task JobQueue_PauseResumeCancelAndRetry() {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try {
            using var queue = new JobQueue();
            queue.PauseAll();
            JobItem job = queue.Enqueue("Paused", "Other", context => Task.FromResult<JobResult?>(new JobResult("ok")));
            await Task.Delay(100);
            Assert.Equal(JobState.Queued, job.State);
            Assert.True(queue.IsQueuePaused);
            queue.ResumeAll();
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Completed, job.State);

            int attempts = 0;
            var retryJob = queue.Enqueue("Flaky", "Edit", context => {
                attempts++;
                if (attempts == 1) {
                    throw new InvalidOperationException("first attempt fails");
                }
                return Task.FromResult<JobResult?>(new JobResult("recovered"));
            });
            await retryJob.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Failed, retryJob.State);
            Assert.True(retryJob.CanRetry);
            Assert.Contains("first attempt fails", retryJob.Error);
            queue.Retry(retryJob);
            await retryJob.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Completed, retryJob.State);
            Assert.Equal(2, attempts);

            var cancelJob = queue.Enqueue("CancelMe", "Other", async context => {
                await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken).ConfigureAwait(false);
                return new JobResult("never");
            });
            await Task.Delay(100);
            queue.CancelJob(cancelJob);
            await cancelJob.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Canceled, cancelJob.State);
            Assert.True(cancelJob.CanRetry);
            Assert.Contains(cancelJob.Logs, entry => entry.Level == "Warning");
        } finally {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task JobQueue_PausesProgressedJobUntilResumed() {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try {
            using var queue = new JobQueue();
            var firstReported = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowSecond = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseWork = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            JobItem job = queue.Enqueue("Progress", "Create", async context => {
                IProgress<ArchiveProgress> progress = context.CreateProgress("Encoding");
                await Task.Run(() => {
                    progress.Report(new ArchiveProgress("encode", 1, 2, "a"));
                    firstReported.TrySetResult(true);
                    allowSecond.Task.GetAwaiter().GetResult();
                    progress.Report(new ArchiveProgress("encode", 2, 2, "b"));
                }).ConfigureAwait(false);
                releaseWork.TrySetResult(true);
                return new JobResult("done");
            });
            await firstReported.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Running, job.State);
            queue.PauseJob(job);
            Assert.Equal(JobState.Paused, job.State);
            allowSecond.TrySetResult(true);
            await Task.Delay(150);
            Assert.False(releaseWork.Task.IsCompleted);
            queue.ResumeJob(job);
            await job.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(releaseWork.Task.IsCompleted);
            Assert.Equal(JobState.Completed, job.State);
            Assert.Equal(2, job.ProgressValue);
            Assert.Equal(2, job.ProgressMaximum);
        } finally {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public async Task JobQueue_StopsIndeterminateProgressOnTerminalStates() {
        SynchronizationContext? previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(null);
        try {
            using var queue = new JobQueue();

            JobItem noProgress = queue.Enqueue("NoProgress", "Other",
                context => Task.FromResult<JobResult?>(new JobResult("done")));
            await noProgress.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Completed, noProgress.State);
            Assert.False(noProgress.IsProgressIndeterminate);
            Assert.Equal(noProgress.ProgressMaximum, noProgress.ProgressValue);

            JobItem indeterminate = queue.Enqueue("Indeterminate", "Other", async context => {
                IProgress<ArchiveProgress> progress = context.CreateProgress("Encoding");
                await Task.Run(() => progress.Report(new ArchiveProgress("encode", 0, 0, "preparing"))).ConfigureAwait(false);
                await Task.Delay(50).ConfigureAwait(false);
                return new JobResult("done");
            });
            await indeterminate.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Completed, indeterminate.State);
            Assert.False(indeterminate.IsProgressIndeterminate);
            Assert.Equal(indeterminate.ProgressMaximum, indeterminate.ProgressValue);

            JobItem failed = queue.Enqueue("Failed", "Other", async context => {
                await Task.Delay(20).ConfigureAwait(false);
                throw new InvalidOperationException("boom");
            });
            await failed.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Failed, failed.State);
            Assert.False(failed.IsProgressIndeterminate);

            JobItem canceled = queue.Enqueue("Canceled", "Other", async context => {
                await Task.Delay(TimeSpan.FromSeconds(10), context.CancellationToken).ConfigureAwait(false);
                return new JobResult("never");
            });
            await Task.Delay(100);
            queue.CancelJob(canceled);
            await canceled.Completion.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(JobState.Canceled, canceled.State);
            Assert.False(canceled.IsProgressIndeterminate);

            queue.PauseAll();
            JobItem queuedCanceled = queue.Enqueue("QueuedCanceled", "Other",
                context => Task.FromResult<JobResult?>(new JobResult("never")));
            queue.CancelJob(queuedCanceled);
            Assert.Equal(JobState.Canceled, queuedCanceled.State);
            Assert.False(queuedCanceled.IsProgressIndeterminate);
        } finally {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [SkippableFact]
    public async Task ViewModel_ExportPdfMultipleNodesExportsAllSelectedPages() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 3);
        string output = Path.Combine(temp.Root, "selected.pdf");
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archive));
            bool exported = await viewModel.ExportPdfAsync(
                output,
                nodePath: null,
                allPages: false,
                includeTextLayer: false,
                includeOutline: false,
                nodePaths: new[] { "input/page-1.png", "input/page-3.png" });
            Assert.True(exported);
            Assert.Equal(2, PdfiumRasterizer.GetPageCount(output));
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public async Task ViewModel_ExportPdfAllPagesIgnoresSelectionFromExportOptions() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 3);
        string output = Path.Combine(temp.Root, "all.pdf");
        var exportOptions = new PdfExportOptions {
            NodePath = "input/page-1.png",
            NodePaths = new[] { "input/page-1.png" },
            PageIndices = new[] { 0 },
            IncludeTextLayer = false,
            IncludeOutline = false,
        };
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archive));
            bool exported = await viewModel.ExportPdfAsync(
                output,
                nodePath: "input/page-1.png",
                allPages: true,
                includeTextLayer: false,
                includeOutline: false,
                exportOptions: exportOptions);
            Assert.True(exported);
            Assert.Equal(3, PdfiumRasterizer.GetPageCount(output));
            Assert.Equal(new[] { "input/page-1.png" }, exportOptions.NodePaths);
        } finally {
            viewModel.Dispose();
        }
    }

    [SkippableFact]
    public async Task ViewModel_ExtractMultipleNodesExportsAllSelectedFiles() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 3);
        string output = Path.Combine(temp.Root, "out");
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var viewModel = testScope.Resolve<MainWindowViewModel>()!;
        try {
            viewModel.ApplySettings(new AppSettings());
            Assert.True(await viewModel.OpenAsync(archive));
            bool extracted = await viewModel.ExtractAsync(
                output,
                ArchiveExtractionFormat.PngImage,
                new ExtractionOptions(false, true, false, false, false),
                nodePath: null,
                resolveConflict: null,
                nodePaths: new[] { "input/page-1.png", "input/page-3.png" });
            Assert.True(extracted);
            Assert.True(File.Exists(Path.Combine(output, "input", "page-1.png")));
            Assert.True(File.Exists(Path.Combine(output, "input", "page-3.png")));
            Assert.False(File.Exists(Path.Combine(output, "input", "page-2.png")));
        } finally {
            viewModel.Dispose();
        }
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(64, 48);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 16,
            Typeface = SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 4, 28, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }

    private static string FindRepositoryRoot() {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory != null) {
            if (File.Exists(Path.Combine(directory.FullName, "Saraff.DjVu.Archiver.slnx"))) {
                return directory.FullName;
            }
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root was not found.");
    }
}
