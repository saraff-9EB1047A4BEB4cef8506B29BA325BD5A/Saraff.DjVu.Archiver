using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace Saraff.DjVu.Archiver.Integration.Linux;

/// <summary>
/// Linux desktop integration: .desktop association file, Dolphin service menu and Nautilus scripts.
/// </summary>
public sealed class LinuxShellIntegration : ShellIntegration {

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string? _dataHome;

    public LinuxShellIntegration(string? dataHome = null) {
        this._dataHome = dataHome;
    }

    public override string Platform => "linux";

    public override bool IsSupported => OperatingSystem.IsLinux();

    public override ShellIntegrationStatus GetStatus(ShellIntegrationOptions? options = null) {
        if (!this.IsSupported) {
            return ShellIntegrationStatus.Unsupported;
        }
        options ??= new ShellIntegrationOptions();
        LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(this._dataHome);
        bool association = File.Exists(paths.DesktopFilePath);
        string[] contextFiles = {
            paths.ServiceMenuFilePath,
            paths.NautilusCreateScriptPath,
            paths.NautilusQuickScriptPath,
            paths.MountServiceMenuFilePath,
            paths.NautilusMountScriptPath,
        };
        bool contextMenuPresent = contextFiles.Any(File.Exists);
        bool contextMenu = contextFiles.All(File.Exists);

        string? execLine = null;
        if (association) {
            foreach (string line in File.ReadLines(paths.DesktopFilePath)) {
                if (line.StartsWith("Exec=", StringComparison.Ordinal)) {
                    execLine = line.Substring("Exec=".Length);
                    break;
                }
            }
        }
        string? registered = ParseFirstExecToken(execLine);
        bool matches = true;
        if (!string.IsNullOrWhiteSpace(options.ExecutablePath)) {
            if (execLine != null) {
                matches = execLine.StartsWith(
                    BuildExpectedPrefix(options),
                    StringComparison.Ordinal);
            }
            if (matches) {
                foreach (string file in contextFiles) {
                    if (File.Exists(file)
                        && !ContainsExecutable(File.ReadAllText(file), options)) {
                        matches = false;
                        break;
                    }
                }
            }
        }
        return new ShellIntegrationStatus {
            IsSupported = true,
            ContextMenuInstalled = contextMenu,
            ContextMenuPresent = contextMenuPresent,
            FileAssociationInstalled = association,
            MatchesCurrentExecutable = matches,
            RegisteredExecutablePath = registered,
        };
    }

    public override void SetContextMenu(ShellIntegrationOptions options, bool enabled) {
        this.EnsureSupported();
        LinuxIntegrationPlan plan = enabled
            ? LinuxIntegrationPlanBuilder.BuildContextMenuInstall(options, this._dataHome)
            : LinuxIntegrationPlanBuilder.BuildContextMenuUninstall(this._dataHome);
        Apply(plan);
    }

    public override void SetFileAssociation(ShellIntegrationOptions options, bool enabled) {
        this.EnsureSupported();
        if (enabled) {
            LinuxIntegrationPlan plan = LinuxIntegrationPlanBuilder.BuildAssociationInstall(options, this._dataHome);
            Apply(plan);
            LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(this._dataHome);
            RunQuietly("update-desktop-database", paths.ApplicationsDirectory);
            RunQuietly("xdg-mime", "default", Path.GetFileName(paths.DesktopFilePath), "image/vnd.djvu");
            RunQuietly("xdg-mime", "default", Path.GetFileName(paths.DesktopFilePath), "image/vnd.djvu+multipage");
        } else {
            LinuxIntegrationPlan plan = LinuxIntegrationPlanBuilder.BuildAssociationUninstall(this._dataHome);
            Apply(plan);
            LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(this._dataHome);
            RunQuietly("update-desktop-database", paths.ApplicationsDirectory);
        }
    }

    private void EnsureSupported() {
        if (!this.IsSupported) {
            throw new NotSupportedException("Linux desktop integration is only available on Linux.");
        }
    }

    private static void Apply(LinuxIntegrationPlan plan) {
        foreach ((string path, string content) in plan.Files) {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, content, Utf8NoBom);
            if (plan.ExecutableFiles.Contains(path) && !OperatingSystem.IsWindows()) {
                File.SetUnixFileMode(
                    path,
                    UnixFileMode.UserRead
                    | UnixFileMode.UserWrite
                    | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead
                    | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead
                    | UnixFileMode.OtherExecute);
            }
        }
        foreach (string path in plan.DeleteFiles) {
            try {
                if (File.Exists(path)) {
                    File.Delete(path);
                }
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
        }
    }

    private static string BuildExpectedPrefix(ShellIntegrationOptions options) {
        string prefix = "\"" + options.ExecutablePath
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$")
            .Replace("%", "%%") + "\"";
        if (options.IsDotNetHost) {
            prefix += " \"" + options.AssemblyPath!
                .Replace("\\", "\\\\")
                .Replace("\"", "\\\"")
                .Replace("`", "\\`")
                .Replace("$", "\\$")
                .Replace("%", "%%") + "\"";
        }
        return prefix;
    }

    private static bool ContainsExecutable(string content, ShellIntegrationOptions options) {
        if (content.Contains(options.ExecutablePath, StringComparison.Ordinal)) {
            return true;
        }
        string desktopEscaped = options.ExecutablePath
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$")
            .Replace("%", "%%");
        if (content.Contains(desktopEscaped, StringComparison.Ordinal)) {
            return true;
        }
        string shellEscaped = options.ExecutablePath.Replace("'", "'\\''");
        return content.Contains(shellEscaped, StringComparison.Ordinal);
    }

    private static string? ParseFirstExecToken(string? execLine) {
        if (string.IsNullOrWhiteSpace(execLine)) {
            return null;
        }
        string trimmed = execLine.TrimStart();
        if (!trimmed.StartsWith('"')) {
            int space = trimmed.IndexOf(' ');
            return space > 0 ? trimmed.Substring(0, space) : trimmed;
        }
        var builder = new StringBuilder();
        for (int i = 1; i < trimmed.Length; i++) {
            char current = trimmed[i];
            if (current == '\\' && i + 1 < trimmed.Length) {
                builder.Append(trimmed[++i]);
                continue;
            }
            if (current == '"') {
                break;
            }
            builder.Append(current);
        }
        return builder.ToString();
    }

    private static void RunQuietly(string fileName, params string[] arguments) {
        try {
            var info = new ProcessStartInfo(fileName) {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            foreach (string argument in arguments) {
                info.ArgumentList.Add(argument);
            }
            using Process? process = Process.Start(info);
            process?.WaitForExit(3000);
        } catch (Win32Exception) {
        } catch (InvalidOperationException) {
        } catch (IOException) {
        }
    }
}
