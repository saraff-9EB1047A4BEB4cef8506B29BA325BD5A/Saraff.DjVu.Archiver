#pragma warning disable CA1416 // Registry calls are guarded by OperatingSystem.IsWindows().
using System;
using System.Diagnostics;
using System.Linq;
using Microsoft.Win32;

namespace Saraff.DjVu.Archiver.Integration.Windows;

/// <summary>
/// Windows shell integration using HKCU\Software\Classes (no administrator rights).
/// </summary>
public sealed class WindowsShellIntegration : ShellIntegration {

    private const string DirectoryCreateKey =
        @"Software\Classes\Directory\shell\SaraffDjVuFolio.Archive";
    private const string DirectoryOpenKey =
        @"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Open";

    public override string Platform => "windows";

    public override bool IsSupported => OperatingSystem.IsWindows();

    public override bool CanOpenDefaultAppsSettings => true;

    public override ShellIntegrationStatus GetStatus(ShellIntegrationOptions? options = null) {
        if (!this.IsSupported) {
            return ShellIntegrationStatus.Unsupported;
        }
        options ??= new ShellIntegrationOptions();
        string progKey = WindowsIntegrationPlanBuilder.ProgIdKeyPath(options);
        string openCommand = ReadString(progKey + @"\shell\open\command", null) ?? "";
        string? registeredExecutable = ExtractExecutable(openCommand);
        bool matches = true;
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath) && !string.IsNullOrWhiteSpace(openCommand)) {
            matches = string.Equals(
                openCommand,
                options.BuildCommand("\"%1\""),
                StringComparison.OrdinalIgnoreCase);
        }
        bool associationInstalled = KeyExists(progKey)
            && HasValue(@"Software\RegisteredApplications", options.ApplicationId)
            && HasValue(@"Software\Classes\.djvu\OpenWithProgids", options.ProgId);
        WindowsIntegrationPlan contextPlan = WindowsIntegrationPlanBuilder.BuildContextMenuInstall(options);
        string[] expectedContextKeys = contextPlan.Values
            .Select(value => value.KeyPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        bool contextMenuPresent = expectedContextKeys.Any(KeyExists);
        bool contextMenuInstalled = expectedContextKeys.Length > 0
            && expectedContextKeys.All(KeyExists);
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath)) {
            foreach (WindowsRegistryValue value in contextPlan.Values) {
                if (!value.KeyPath.EndsWith(@"\command", StringComparison.OrdinalIgnoreCase)) {
                    continue;
                }
                string? existing = ReadString(value.KeyPath, value.Name);
                if (existing != null
                    && !string.Equals(existing, value.Value, StringComparison.OrdinalIgnoreCase)) {
                    matches = false;
                }
            }
        }
        return new ShellIntegrationStatus {
            IsSupported = true,
            ContextMenuInstalled = contextMenuInstalled,
            ContextMenuPresent = contextMenuPresent,
            FileAssociationInstalled = associationInstalled,
            MatchesCurrentExecutable = matches,
            RegisteredExecutablePath = registeredExecutable,
        };
    }

    public override void SetContextMenu(ShellIntegrationOptions options, bool enabled) {
        this.EnsureSupported();
        WindowsIntegrationPlan plan = enabled
            ? WindowsIntegrationPlanBuilder.BuildContextMenuInstall(options)
            : WindowsIntegrationPlanBuilder.BuildContextMenuUninstall(options);
        Apply(plan);
    }

    public override void SetFileAssociation(ShellIntegrationOptions options, bool enabled) {
        this.EnsureSupported();
        WindowsIntegrationPlan plan = enabled
            ? WindowsIntegrationPlanBuilder.BuildAssociationInstall(options)
            : WindowsIntegrationPlanBuilder.BuildAssociationUninstall(options);
        Apply(plan);
    }

    public override bool OpenDefaultAppsSettings() {
        if (!this.IsSupported) {
            return false;
        }
        try {
            Process.Start(new ProcessStartInfo(
                "ms-settings:defaultapps?registeredAppUser=" + ShellIntegrationOptions.DefaultApplicationId) {
                UseShellExecute = true,
            });
            return true;
        } catch (Exception exception) when (
            exception is InvalidOperationException
            || exception is System.ComponentModel.Win32Exception) {
            return false;
        }
    }

    private void EnsureSupported() {
        if (!this.IsSupported) {
            throw new NotSupportedException("Windows shell integration is only available on Windows.");
        }
    }

    private static void Apply(WindowsIntegrationPlan plan) {
        foreach (WindowsRegistryValue value in plan.Values) {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(value.KeyPath, writable: true)
                ?? throw new InvalidOperationException("Cannot open registry key: " + value.KeyPath);
            string name = value.Name ?? "";
            if (value.OnlyIfMissing) {
                object? existing = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (existing != null) {
                    continue;
                }
            }
            key.SetValue(name, value.Value, RegistryValueKind.String);
        }

        foreach (string keyPath in plan.DeleteKeys) {
            try {
                Registry.CurrentUser.DeleteSubKeyTree(keyPath, throwOnMissingSubKey: false);
            } catch (UnauthorizedAccessException) {
            } catch (System.Security.SecurityException) {
            }
        }

        foreach (WindowsRegistryValueDeletion deletion in plan.DeleteValues) {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(deletion.KeyPath, writable: true);
            if (key == null) {
                continue;
            }
            string name = deletion.Name ?? "";
            object? existing = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (existing != null) {
                try {
                    key.DeleteValue(name, throwOnMissingValue: false);
                } catch (UnauthorizedAccessException) {
                }
            }
        }

        foreach (WindowsRegistryDefaultCleanup cleanup in plan.CleanupDefaults) {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(cleanup.KeyPath, writable: true);
            if (key == null) {
                continue;
            }
            object? existing = key.GetValue("", null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (existing is string text
                && string.Equals(text, cleanup.ExpectedValue, StringComparison.OrdinalIgnoreCase)) {
                try {
                    key.DeleteValue("", throwOnMissingValue: false);
                } catch (UnauthorizedAccessException) {
                }
            }
        }
    }

    private static bool KeyExists(string keyPath) {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key != null;
    }

    private static bool HasValue(string keyPath, string valueName) {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key == null) {
            return false;
        }
        object? value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value != null;
    }

    private static string? ReadString(string keyPath, string? valueName) {
        using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key?.GetValue(valueName ?? "", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
    }

    private static string? ExtractExecutable(string command) {
        if (string.IsNullOrWhiteSpace(command)) {
            return null;
        }
        string trimmed = command.Trim();
        if (trimmed.StartsWith('"')) {
            int end = trimmed.IndexOf('"', 1);
            return end > 1 ? trimmed.Substring(1, end - 1) : trimmed;
        }
        int space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed.Substring(0, space) : trimmed;
    }
}
