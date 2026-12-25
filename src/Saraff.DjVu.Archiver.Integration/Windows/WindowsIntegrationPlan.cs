using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.Integration.Windows;

/// <summary>
/// A single HKCU registry value to write.
/// </summary>
public sealed record WindowsRegistryValue(
    string KeyPath,
    string? Name,
    string Value,
    bool OnlyIfMissing = false);

/// <summary>
/// A registry value to remove on uninstall.
/// </summary>
public sealed record WindowsRegistryValueDeletion(
    string KeyPath,
    string? Name = null);

/// <summary>
/// A default value that should be removed only when it still points to our ProgID.
/// </summary>
public sealed record WindowsRegistryDefaultCleanup(
    string KeyPath,
    string ExpectedValue);

/// <summary>
/// Describes all registry changes for an install or uninstall operation.
/// </summary>
public sealed class WindowsIntegrationPlan {

    public List<WindowsRegistryValue> Values { get; } = new();

    public List<string> DeleteKeys { get; } = new();

    public List<WindowsRegistryValueDeletion> DeleteValues { get; } = new();

    public List<WindowsRegistryDefaultCleanup> CleanupDefaults { get; } = new();
}

/// <summary>
/// Builds registry plans without touching the registry (unit-testable).
/// </summary>
public static class WindowsIntegrationPlanBuilder {

    private const string ClassesRoot = @"Software\Classes";
    private const string ContextMenuPrefix = "SaraffDjVuFolio.";
    private const string CreateVerbName = "Archive";
    private const string QuickCreateVerbName = "QuickArchive";
    private const string OpenVerbName = "Open";
    private const string MountVerbName = "Mount";

    internal static string DjvuMountVerbKeyPath(string extension) =>
        @"Software\Classes\SystemFileAssociations\" + extension + @"\shell\" + ContextMenuPrefix + MountVerbName;

    public static string ProgIdKeyPath(ShellIntegrationOptions options) =>
        ClassesRoot + @"\" + options.ProgId;

    public static string ApplicationsKeyPath =>
        ClassesRoot + @"\Applications\" + ShellIntegrationOptions.ApplicationFileName;

    public static string CapabilitiesKeyPath(ShellIntegrationOptions options) {
        return string.Equals(
            options.ApplicationId,
            ShellIntegrationOptions.DefaultApplicationId,
            System.StringComparison.OrdinalIgnoreCase)
            ? @"Software\SARAFF\DjVuFolio\Capabilities"
            : @"Software\" + options.ApplicationId.Replace('.', '\\') + @"\Capabilities";
    }

    public static WindowsIntegrationPlan BuildInstall(
        ShellIntegrationOptions options,
        bool contextMenu = true,
        bool fileAssociation = true) {

        var plan = new WindowsIntegrationPlan();
        if (contextMenu) {
            AddContextMenuInstall(plan, options);
        }
        if (fileAssociation) {
            AddAssociationInstall(plan, options);
        }
        return plan;
    }

    public static WindowsIntegrationPlan BuildContextMenuInstall(ShellIntegrationOptions options) {
        var plan = new WindowsIntegrationPlan();
        AddContextMenuInstall(plan, options);
        return plan;
    }

    public static WindowsIntegrationPlan BuildContextMenuUninstall(ShellIntegrationOptions options) {
        var plan = new WindowsIntegrationPlan();
        AddContextMenuUninstall(plan, options);
        return plan;
    }

    public static WindowsIntegrationPlan BuildAssociationInstall(ShellIntegrationOptions options) {
        var plan = new WindowsIntegrationPlan();
        AddAssociationInstall(plan, options);
        return plan;
    }

    public static WindowsIntegrationPlan BuildAssociationUninstall(ShellIntegrationOptions options) {
        var plan = new WindowsIntegrationPlan();
        AddAssociationUninstall(plan, options);
        return plan;
    }

    public static WindowsIntegrationPlan BuildUninstall(ShellIntegrationOptions? options = null) {
        options ??= new ShellIntegrationOptions();
        var plan = new WindowsIntegrationPlan();
        AddContextMenuUninstall(plan, options);
        AddAssociationUninstall(plan, options);
        return plan;
    }

    private static void AddContextMenuInstall(WindowsIntegrationPlan plan, ShellIntegrationOptions options) {
        string icon = IconValue(options);
        string createLabel = ShellLabels.CreateVerb(options);
        string quickLabel = ShellLabels.QuickCreateVerb(options);
        string openLabel = ShellLabels.OpenVerb(options);
        string mountLabel = ShellLabels.MountVerb(options);

        AddVerb(
            plan,
            @"Software\Classes\Directory\shell",
            CreateVerbName,
            createLabel,
            options.BuildCommand("--create \"%1\""),
            icon);
        AddVerb(
            plan,
            @"Software\Classes\Directory\shell",
            QuickCreateVerbName,
            quickLabel,
            options.BuildCommand("--create-quick \"%1\""),
            icon);

        AddVerb(
            plan,
            @"Software\Classes\Directory\Background\shell",
            CreateVerbName,
            createLabel,
            options.BuildCommand("--create \"%V\""),
            icon);
        AddVerb(
            plan,
            @"Software\Classes\Directory\Background\shell",
            QuickCreateVerbName,
            quickLabel,
            options.BuildCommand("--create-quick \"%V\""),
            icon);

        foreach (string extension in ShellIntegrationOptions.CreateSourceExtensions) {
            string shellKey = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell";
            AddVerb(
                plan,
                shellKey,
                CreateVerbName,
                createLabel,
                options.BuildCommand("--create \"%1\""),
                icon);
            AddVerb(
                plan,
                shellKey,
                QuickCreateVerbName,
                quickLabel,
                options.BuildCommand("--create-quick \"%1\""),
                icon);
        }

        foreach (string extension in ShellIntegrationOptions.DjVuExtensions) {
            string shellKey = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell";
            AddVerb(
                plan,
                shellKey,
                OpenVerbName,
                openLabel,
                options.BuildCommand("\"%1\""),
                icon);
            AddVerb(
                plan,
                shellKey,
                MountVerbName,
                mountLabel,
                options.BuildCommand("--mount \"%1\""),
                icon);
        }
    }

    private static void AddAssociationInstall(WindowsIntegrationPlan plan, ShellIntegrationOptions options) {
        string icon = IconValue(options);
        string progKey = ProgIdKeyPath(options);
        string description = ShellLabels.ProgIdDescription(options);
        string command = options.BuildCommand("\"%1\"");

        plan.Values.Add(new WindowsRegistryValue(progKey, null, description));
        plan.Values.Add(new WindowsRegistryValue(progKey, "FriendlyTypeName", description));
        plan.Values.Add(new WindowsRegistryValue(progKey, "DefaultIcon", icon));
        plan.Values.Add(new WindowsRegistryValue(progKey + @"\shell\open\FriendlyAppName", null, options.ApplicationName));
        plan.Values.Add(new WindowsRegistryValue(progKey + @"\shell\open\command", null, command));

        string appKey = ApplicationsKeyPath;
        plan.Values.Add(new WindowsRegistryValue(appKey, "FriendlyAppName", options.ApplicationName));
        plan.Values.Add(new WindowsRegistryValue(appKey, "ApplicationDescription", ShellLabels.ApplicationDescription(options)));
        plan.Values.Add(new WindowsRegistryValue(appKey, "DefaultIcon", icon));
        plan.Values.Add(new WindowsRegistryValue(appKey + @"\shell\open\FriendlyAppName", null, options.ApplicationName));
        plan.Values.Add(new WindowsRegistryValue(appKey + @"\shell\open\command", null, command));

        foreach (string extension in ShellIntegrationOptions.DjVuExtensions) {
            string extensionKey = ClassesRoot + @"\" + extension;
            plan.Values.Add(new WindowsRegistryValue(extensionKey, null, options.ProgId, OnlyIfMissing: true));
            plan.Values.Add(new WindowsRegistryValue(extensionKey + @"\OpenWithProgids", options.ProgId, ""));
            plan.Values.Add(new WindowsRegistryValue(appKey + @"\SupportedTypes", extension, ""));
        }

        string capabilities = CapabilitiesKeyPath(options);
        plan.Values.Add(new WindowsRegistryValue(capabilities, null, options.ApplicationName));
        plan.Values.Add(new WindowsRegistryValue(capabilities, "ApplicationName", options.ApplicationName));
        plan.Values.Add(new WindowsRegistryValue(capabilities, "ApplicationDescription", ShellLabels.ApplicationDescription(options)));
        plan.Values.Add(new WindowsRegistryValue(capabilities, "ApplicationIcon", icon));
        foreach (string extension in ShellIntegrationOptions.DjVuExtensions) {
            plan.Values.Add(new WindowsRegistryValue(
                capabilities + @"\FileAssociations",
                extension,
                options.ProgId));
        }

        plan.Values.Add(new WindowsRegistryValue(
            @"Software\RegisteredApplications",
            options.ApplicationId,
            capabilities));
    }

    private static void AddContextMenuUninstall(WindowsIntegrationPlan plan, ShellIntegrationOptions options) {
        foreach (string extension in ShellIntegrationOptions.CreateSourceExtensions) {
            string shellKey = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell";
            plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + CreateVerbName);
            plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + QuickCreateVerbName);
        }
        foreach (string extension in ShellIntegrationOptions.DjVuExtensions) {
            string shellKey = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell";
            plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + OpenVerbName);
            plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + MountVerbName);
        }
        AddDirectoryVerbDeletions(plan, @"Software\Classes\Directory\shell");
        AddDirectoryVerbDeletions(plan, @"Software\Classes\Directory\Background\shell");
    }

    private static void AddDirectoryVerbDeletions(WindowsIntegrationPlan plan, string shellKey) {
        plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + CreateVerbName);
        plan.DeleteKeys.Add(shellKey + @"\" + ContextMenuPrefix + QuickCreateVerbName);
    }

    private static void AddAssociationUninstall(WindowsIntegrationPlan plan, ShellIntegrationOptions options) {
        plan.DeleteKeys.Add(ProgIdKeyPath(options));
        plan.DeleteKeys.Add(ApplicationsKeyPath);
        plan.DeleteKeys.Add(CapabilitiesKeyPath(options));

        plan.DeleteValues.Add(new WindowsRegistryValueDeletion(
            @"Software\RegisteredApplications",
            options.ApplicationId));

        foreach (string extension in ShellIntegrationOptions.DjVuExtensions) {
            string extensionKey = ClassesRoot + @"\" + extension;
            plan.DeleteValues.Add(new WindowsRegistryValueDeletion(
                extensionKey + @"\OpenWithProgids",
                options.ProgId));
            plan.CleanupDefaults.Add(new WindowsRegistryDefaultCleanup(extensionKey, options.ProgId));
        }
    }

    private static void AddVerb(
        WindowsIntegrationPlan plan,
        string shellKey,
        string verbName,
        string label,
        string command,
        string icon) {

        string verbKey = shellKey + @"\" + ContextMenuPrefix + verbName;
        plan.Values.Add(new WindowsRegistryValue(verbKey, null, label));
        plan.Values.Add(new WindowsRegistryValue(verbKey, "MUIVerb", label));
        plan.Values.Add(new WindowsRegistryValue(verbKey, "Icon", icon));
        plan.Values.Add(new WindowsRegistryValue(verbKey + @"\command", null, command));
    }

    private static string IconValue(ShellIntegrationOptions options) {
        string path = options.ExecutablePath;
        if (!string.IsNullOrWhiteSpace(options.IconPath)
            && options.IconPath!.EndsWith(".ico", System.StringComparison.OrdinalIgnoreCase)) {
            path = options.IconPath!;
        }
        return ShellIntegrationOptions.QuoteArgument(path) + ",0";
    }
}
