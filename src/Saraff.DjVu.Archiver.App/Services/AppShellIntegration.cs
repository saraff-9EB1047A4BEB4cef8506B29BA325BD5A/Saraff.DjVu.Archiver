using System;
using System.IO;
using Saraff.DjVu.Archiver.Integration;

namespace Saraff.DjVu.Archiver.App.Services;

/// <summary>
/// Creates shell integration wired to the running application executable.
/// </summary>
public static class AppShellIntegration {

    public static ShellIntegration Create(out ShellIntegrationOptions options) {
        options = CreateOptions();
        return ShellIntegration.CreateDefault();
    }

    public static ShellIntegrationOptions CreateOptions() =>
        ShellIntegrationOptions.CreateForCurrentProcess(FindIconPath());

    public static ShellIntegrationOptions CreateOptionsSafe() {
        try {
            return CreateOptions();
        } catch {
            return new ShellIntegrationOptions();
        }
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
