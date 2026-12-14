using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Saraff.DjVu.Archiver.App.Views;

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
            desktop.MainWindow = new MainWindow(Program.StartupArchivePath);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
