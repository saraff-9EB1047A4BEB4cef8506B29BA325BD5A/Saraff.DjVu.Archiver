using System.IO;
using System.Linq;
using Avalonia;

namespace Saraff.DjVu.Archiver.App;

internal static class Program {

    public static string? StartupArchivePath { get; private set; }

    [STAThread]
    public static void Main(string[] args) {
        StartupArchivePath = args.FirstOrDefault(File.Exists);
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() {
        return AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
    }
}
