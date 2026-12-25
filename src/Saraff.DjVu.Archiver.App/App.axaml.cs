using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.App.ViewModels;
using Saraff.DjVu.Archiver.App.Views;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.App;

public partial class App : Avalonia.Application {

    public override void Initialize() {
        AvaloniaXamlLoader.Load(this);
    }

    internal static void ApplyTheme(string theme) {
        if (Application.Current is { } application) {
            application.RequestedThemeVariant = theme switch {
                "light" => ThemeVariant.Light,
                "dark" => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
    }

    public override void OnFrameworkInitializationCompleted() {
        if (this.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) {
            IServiceScope scope = Program.ApplicationScope
                ?? throw new InvalidOperationException("The application service container is not initialized.");
            AppDependencies dependencies = scope.Resolve<AppDependencies>()
                ?? throw new InvalidOperationException("AppDependencies is not registered.");
            LocalizationManager.Initialize(dependencies.Settings.Language);
            MainWindowViewModel viewModel = scope.Resolve<MainWindowViewModel>()
                ?? throw new InvalidOperationException("MainWindowViewModel is not registered.");
            var window = new MainWindow(viewModel, dependencies, Program.InitialRequest);
            desktop.MainWindow = window;
            Program.StartupRequestReceived += request => {
                Dispatcher.UIThread.Post(() => _ = window.HandleStartupRequestAsync(request));
            };
            desktop.Exit += (_, _) => Program.Instance?.Dispose();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
