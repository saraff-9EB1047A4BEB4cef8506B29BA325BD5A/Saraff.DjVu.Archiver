using System;
using System.Diagnostics;
using System.IO;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;

namespace Saraff.DjVu.Archiver.App.Views;

public partial class JobsWindow : Window {

    private readonly MainWindowViewModel _viewModel;
    private readonly AppWindowComposition? _defaultComposition;

    public JobsWindow()
        : this(AppServices.CreateDefaultMainWindow()) {
    }

    private JobsWindow(AppWindowComposition composition)
        : this(composition.ViewModel) {
        this._defaultComposition = composition;
        this.Closed += (_, _) => this._defaultComposition?.Dispose();
    }

    public JobsWindow(MainWindowViewModel viewModel) {
        this.InitializeComponent();
        this._viewModel = viewModel;
        this.DataContext = viewModel;
    }

    private void ToggleQueuePause_Click(object? sender, RoutedEventArgs e) {
        this._viewModel.ToggleQueuePause();
    }

    private void RetryFailedJobs_Click(object? sender, RoutedEventArgs e) {
        this._viewModel.RetryFailedJobs();
    }

    private void RetrySelectedJob_Click(object? sender, RoutedEventArgs e) {
        this._viewModel.RetryJob(this._viewModel.SelectedJob);
    }

    private void ToggleSelectedJobPause_Click(object? sender, RoutedEventArgs e) {
        if (sender is Control { DataContext: JobItem job }) {
            this._viewModel.ToggleJobPause(job);
        } else {
            this._viewModel.ToggleJobPause(this._viewModel.SelectedJob);
        }
    }

    private void CancelSelectedJob_Click(object? sender, RoutedEventArgs e) {
        if (sender is Control { DataContext: JobItem job }) {
            this._viewModel.CancelJob(job);
        } else {
            this._viewModel.CancelJob(this._viewModel.SelectedJob);
        }
    }

    private async void OpenJobResult_Click(object? sender, RoutedEventArgs e) {
        string? path = this._viewModel.SelectedJob?.OutputPath;
        if (string.IsNullOrWhiteSpace(path)) {
            return;
        }
        try {
            if (Directory.Exists(path) || File.Exists(path)) {
                Process.Start(new ProcessStartInfo {
                    FileName = path,
                    UseShellExecute = true,
                });
            }
        } catch (Exception exception) {
            this._viewModel.Status = Loc.F("Status.Error", exception.Message);
        }
        await System.Threading.Tasks.Task.CompletedTask;
    }

    private async void ExportJobsReport_Click(object? sender, RoutedEventArgs e) {
        IStorageFile? file = await this.StorageProvider.SaveFilePickerAsync(
            new FilePickerSaveOptions {
                Title = Loc.T("Jobs.ExportReport"),
                SuggestedFileName = "jobs-report.txt",
                DefaultExtension = "txt",
                FileTypeChoices = new[] {
                    new FilePickerFileType("Text") { Patterns = new[] { "*.txt" } },
                },
            });
        if (file == null) {
            return;
        }
        try {
            File.WriteAllText(file.Path.LocalPath, this._viewModel.BuildJobsReport());
            this._viewModel.Status = Loc.F("Status.Saved", file.Path.LocalPath);
        } catch (Exception exception) {
            this._viewModel.Status = Loc.F("Status.Error", exception.Message);
        }
    }

    private void ClearJournal_Click(object? sender, RoutedEventArgs e) {
        this._viewModel.ClearJournal();
    }
}
