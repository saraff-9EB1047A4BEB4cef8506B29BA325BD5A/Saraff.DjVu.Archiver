using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Saraff.DjVu.Archiver.Integration.Linux;

/// <summary>
/// File paths used by Linux desktop integration.
/// </summary>
public sealed record LinuxIntegrationPaths(
    string ApplicationsDirectory,
    string DesktopFilePath,
    string ServiceMenuDirectory,
    string ServiceMenuFilePath,
    string NautilusScriptsDirectory,
    string NautilusCreateScriptPath,
    string NautilusQuickScriptPath,
    string MountServiceMenuFilePath,
    string NautilusMountScriptPath);

/// <summary>
/// Describes files to create or remove on Linux.
/// </summary>
public sealed class LinuxIntegrationPlan {

    public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);

    public HashSet<string> ExecutableFiles { get; } = new(StringComparer.Ordinal);

    public List<string> DeleteFiles { get; } = new();
}

/// <summary>
/// Builds .desktop, Dolphin service menu and Nautilus script contents.
/// </summary>
public static class LinuxIntegrationPlanBuilder {

    private const string DesktopFileName = "saraff-djvufolio.desktop";
    private const string ServiceMenuFileName = "saraff-djvufolio.desktop";
    private const string MountServiceMenuFileName = "saraff-djvufolio-mount.desktop";
    private const string NautilusCreateScriptName = "SARAFF DjVuFolio - Create archive";
    private const string NautilusQuickScriptName = "SARAFF DjVu Folio - Quick create";
    private const string NautilusMountScriptName = "SARAFF DjVu Folio - Mount as disk";

    public static LinuxIntegrationPaths GetPaths(string? dataHome = null) {
        string root = !string.IsNullOrWhiteSpace(dataHome)
            ? dataHome!
            : ResolveDataHome();
        string applicationsDirectory = Path.Combine(root, "applications");
        string serviceMenuDirectory = Path.Combine(root, "kio", "servicemenus");
        string nautilusScriptsDirectory = Path.Combine(root, "nautilus", "scripts");
        return new LinuxIntegrationPaths(
            applicationsDirectory,
            Path.Combine(applicationsDirectory, DesktopFileName),
            serviceMenuDirectory,
            Path.Combine(serviceMenuDirectory, ServiceMenuFileName),
            nautilusScriptsDirectory,
            Path.Combine(nautilusScriptsDirectory, NautilusCreateScriptName),
            Path.Combine(nautilusScriptsDirectory, NautilusQuickScriptName),
            Path.Combine(serviceMenuDirectory, MountServiceMenuFileName),
            Path.Combine(nautilusScriptsDirectory, NautilusMountScriptName));
    }

    public static LinuxIntegrationPlan BuildInstall(
        ShellIntegrationOptions options,
        bool contextMenu,
        bool fileAssociation,
        string? dataHome = null) {

        var plan = new LinuxIntegrationPlan();
        LinuxIntegrationPaths paths = GetPaths(dataHome);
        if (fileAssociation) {
            AddAssociationInstall(plan, options, paths);
        }
        if (contextMenu) {
            AddContextMenuInstall(plan, options, paths);
        }
        return plan;
    }

    public static LinuxIntegrationPlan BuildAssociationInstall(
        ShellIntegrationOptions options,
        string? dataHome = null) {

        var plan = new LinuxIntegrationPlan();
        AddAssociationInstall(plan, options, GetPaths(dataHome));
        return plan;
    }

    public static LinuxIntegrationPlan BuildContextMenuInstall(
        ShellIntegrationOptions options,
        string? dataHome = null) {

        var plan = new LinuxIntegrationPlan();
        AddContextMenuInstall(plan, options, GetPaths(dataHome));
        return plan;
    }

    public static LinuxIntegrationPlan BuildAssociationUninstall(string? dataHome = null) {
        var plan = new LinuxIntegrationPlan();
        plan.DeleteFiles.Add(GetPaths(dataHome).DesktopFilePath);
        return plan;
    }

    public static LinuxIntegrationPlan BuildContextMenuUninstall(string? dataHome = null) {
        LinuxIntegrationPaths paths = GetPaths(dataHome);
        var plan = new LinuxIntegrationPlan();
        plan.DeleteFiles.Add(paths.ServiceMenuFilePath);
        plan.DeleteFiles.Add(paths.NautilusCreateScriptPath);
        plan.DeleteFiles.Add(paths.NautilusQuickScriptPath);
        plan.DeleteFiles.Add(paths.MountServiceMenuFilePath);
        plan.DeleteFiles.Add(paths.NautilusMountScriptPath);
        return plan;
    }

    public static string BuildDesktopEntry(ShellIntegrationOptions options) {
        string description = ShellLabels.ApplicationDescription(options);
        string icon = string.IsNullOrWhiteSpace(options.IconPath)
            ? "saraff-djvufolio"
            : options.IconPath!;
        var builder = new StringBuilder();
        builder.AppendLine("[Desktop Entry]");
        builder.AppendLine("Type=Application");
        builder.AppendLine("Version=1.0");
        builder.AppendLine("Name=" + EscapeDesktopValue(options.ApplicationName));
        builder.AppendLine("Comment=" + EscapeDesktopValue(description));
        builder.AppendLine("Exec=" + BuildExecPrefix(options, DesktopExecQuote) + " %F");
        builder.AppendLine("Icon=" + EscapeDesktopValue(icon));
        builder.AppendLine("Terminal=false");
        builder.AppendLine("Categories=Office;Graphics;");
        builder.AppendLine("MimeType=image/vnd.djvu;image/vnd.djvu+multipage;");
        builder.AppendLine("StartupNotify=true");
        return builder.ToString();
    }

    public static string BuildServiceMenu(ShellIntegrationOptions options) {
        string icon = string.IsNullOrWhiteSpace(options.IconPath)
            ? "saraff-djvufolio"
            : options.IconPath!;
        string prefix = BuildExecPrefix(options, DesktopExecQuote);
        var builder = new StringBuilder();
        builder.AppendLine("[Desktop Entry]");
        builder.AppendLine("Type=Service");
        builder.AppendLine("ServiceTypes=KonqPopupMenu/Plugin");
        builder.AppendLine("MimeType=all/all;");
        builder.AppendLine("Actions=SaraffCreate;SaraffQuickCreate;");
        builder.AppendLine("X-KDE-ServiceTypes=KonqPopupMenu/Plugin");
        builder.AppendLine("X-KDE-Priority=TopLevel");
        builder.AppendLine();
        builder.AppendLine("[Desktop Action SaraffCreate]");
        builder.AppendLine("Name=" + EscapeDesktopValue(ShellLabels.CreateVerb(options)));
        builder.AppendLine("Icon=" + EscapeDesktopValue(icon));
        builder.AppendLine("Exec=" + prefix + " --create %F");
        builder.AppendLine();
        builder.AppendLine("[Desktop Action SaraffQuickCreate]");
        builder.AppendLine("Name=" + EscapeDesktopValue(ShellLabels.QuickCreateVerb(options)));
        builder.AppendLine("Icon=" + EscapeDesktopValue(icon));
        builder.AppendLine("Exec=" + prefix + " --create-quick %f");
        return builder.ToString();
    }

    public static string BuildNautilusScript(ShellIntegrationOptions options, bool quick) {
        string prefix = BuildExecPrefix(options, ShellQuote);
        var builder = new StringBuilder();
        builder.AppendLine("#!/bin/sh");
        if (quick) {
            builder.AppendLine("exec " + prefix + " --create-quick \"$1\"");
        } else {
            builder.AppendLine("exec " + prefix + " --create \"$@\"");
        }
        return builder.ToString();
    }

    public static string BuildMountServiceMenu(ShellIntegrationOptions options) {
        string icon = string.IsNullOrWhiteSpace(options.IconPath)
            ? "saraff-djvufolio"
            : options.IconPath!;
        string prefix = BuildExecPrefix(options, DesktopExecQuote);
        var builder = new StringBuilder();
        builder.AppendLine("[Desktop Entry]");
        builder.AppendLine("Type=Service");
        builder.AppendLine("ServiceTypes=KonqPopupMenu/Plugin");
        builder.AppendLine("MimeType=image/vnd.djvu;image/vnd.djvu+multipage;");
        builder.AppendLine("Actions=SaraffMount;");
        builder.AppendLine("X-KDE-ServiceTypes=KonqPopupMenu/Plugin");
        builder.AppendLine("X-KDE-Priority=TopLevel");
        builder.AppendLine();
        builder.AppendLine("[Desktop Action SaraffMount]");
        builder.AppendLine("Name=" + EscapeDesktopValue(ShellLabels.MountVerb(options)));
        builder.AppendLine("Icon=" + EscapeDesktopValue(icon));
        builder.AppendLine("Exec=" + prefix + " --mount %f");
        return builder.ToString();
    }

    public static string BuildMountNautilusScript(ShellIntegrationOptions options) {
        string prefix = BuildExecPrefix(options, ShellQuote);
        var builder = new StringBuilder();
        builder.AppendLine("#!/bin/sh");
        builder.AppendLine("exec " + prefix + " --mount \"$1\"");
        return builder.ToString();
    }

    private static void AddAssociationInstall(
        LinuxIntegrationPlan plan,
        ShellIntegrationOptions options,
        LinuxIntegrationPaths paths) {

        plan.Files[paths.DesktopFilePath] = BuildDesktopEntry(options);
    }

    private static void AddContextMenuInstall(
        LinuxIntegrationPlan plan,
        ShellIntegrationOptions options,
        LinuxIntegrationPaths paths) {

        plan.Files[paths.ServiceMenuFilePath] = BuildServiceMenu(options);
        plan.Files[paths.NautilusCreateScriptPath] = BuildNautilusScript(options, quick: false);
        plan.ExecutableFiles.Add(paths.NautilusCreateScriptPath);
        plan.Files[paths.NautilusQuickScriptPath] = BuildNautilusScript(options, quick: true);
        plan.ExecutableFiles.Add(paths.NautilusQuickScriptPath);
        plan.Files[paths.MountServiceMenuFilePath] = BuildMountServiceMenu(options);
        plan.Files[paths.NautilusMountScriptPath] = BuildMountNautilusScript(options);
        plan.ExecutableFiles.Add(paths.NautilusMountScriptPath);
    }

    private static string BuildExecPrefix(ShellIntegrationOptions options, Func<string, string> quote) {
        string prefix = quote(options.ExecutablePath);
        if (options.IsDotNetHost) {
            prefix += " " + quote(options.AssemblyPath!);
        }
        return prefix;
    }

    private static string ResolveDataHome() {
        string? xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (!string.IsNullOrWhiteSpace(xdg) && Path.IsPathRooted(xdg)) {
            return xdg!;
        }
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home)) {
            home = Environment.GetEnvironmentVariable("HOME") ?? "";
        }
        return Path.Combine(home, ".local", "share");
    }

    private static string EscapeDesktopValue(string value) {
        return value
            .Replace("\\", "\\\\")
            .Replace("\r", "")
            .Replace("\n", "\\n");
    }

    private static string DesktopExecQuote(string value) {
        string escaped = value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("`", "\\`")
            .Replace("$", "\\$")
            .Replace("%", "%%");
        return "\"" + escaped + "\"";
    }

    private static string ShellQuote(string value) {
        return "'" + value.Replace("'", "'\\''") + "'";
    }
}
