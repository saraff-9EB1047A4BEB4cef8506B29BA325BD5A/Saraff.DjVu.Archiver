using System;
using System.IO;
using Saraff.DjVu.Archiver.Integration;

namespace Saraff.DjVu.Archiver.App.Services;

/// <summary>
/// Creates shell integration wired to the running application executable.
/// </summary>
public static class AppShellIntegration {

    public static ShellIntegration Create(out ShellIntegrationOptions options) {
        options = ShellIntegrationOptions.CreateForCurrentProcess(FindIconPath());
        return ShellIntegration.CreateDefault();
    }

    private static string? FindIconPath() {
        if (!OperatingSystem.IsLinux()) {
            return null;
        }
        string[] candidates = {
            Path.Combine(AppContext.BaseDirectory, "Assets", "DjVuFolio.svg"),
            Path.Combine(AppContext.BaseDirectory, "DjVuFolio.svg"),
            Path.Combine(AppContext.BaseDirectory, "Assets", "DjVuFolio.ico"),
        };
        foreach (string candidate in candidates) {
            if (File.Exists(candidate)) {
                return candidate;
            }
        }
        return null;
    }
}
