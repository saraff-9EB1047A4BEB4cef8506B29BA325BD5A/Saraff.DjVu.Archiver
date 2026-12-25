using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Integration;
using Saraff.DjVu.Archiver.Integration.Linux;
using Saraff.DjVu.Archiver.Integration.Windows;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class ShellIntegrationTests {

    private static ShellIntegrationOptions WindowsOptions(string language = "en") => new() {
        ExecutablePath = @"C:\Program Files\SARAFF DjVuFolio\DjVuFolio.exe",
        Language = language,
    };

    [Fact]
    public void WindowsAssociationPlan_RegistersProgIdCapabilitiesAndExtensions() {
        ShellIntegrationOptions options = WindowsOptions();
        WindowsIntegrationPlan plan = WindowsIntegrationPlanBuilder.BuildAssociationInstall(options);
        string progKey = WindowsIntegrationPlanBuilder.ProgIdKeyPath(options);

        Assert.Contains(plan.Values, value =>
            value.KeyPath == progKey && value.Name == null && value.Value.Contains("DjVu"));
        Assert.Contains(plan.Values, value =>
            value.KeyPath == progKey + @"\shell\open\command"
            && value.Name == null
            && value.Value == "\"C:\\Program Files\\SARAFF DjVuFolio\\DjVuFolio.exe\" \"%1\"");
        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\Classes\Applications\DjVuFolio.exe\shell\open\command"
            && value.Value == "\"C:\\Program Files\\SARAFF DjVuFolio\\DjVuFolio.exe\" \"%1\"");

        WindowsRegistryValue extensionDefault = Assert.Single(
            plan.Values,
            value => value.KeyPath == @"Software\Classes\.djvu" && value.Name == null);
        Assert.True(extensionDefault.OnlyIfMissing);
        Assert.Equal(options.ProgId, extensionDefault.Value);
        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\Classes\.djvu\OpenWithProgids"
            && value.Name == options.ProgId
            && value.Value == "");
        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\Classes\.djv\OpenWithProgids"
            && value.Name == options.ProgId);
        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\RegisteredApplications"
            && value.Name == options.ApplicationId
            && value.Value == @"Software\SARAFF\DjVuFolio\Capabilities");
        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\SARAFF\DjVuFolio\Capabilities\FileAssociations"
            && value.Name == ".djvu"
            && value.Value == options.ProgId);
    }

    [Fact]
    public void WindowsContextMenuPlan_AddsVerbsForFoldersBackgroundSourcesAndDjvu() {
        ShellIntegrationOptions options = WindowsOptions();
        WindowsIntegrationPlan plan = WindowsIntegrationPlanBuilder.BuildContextMenuInstall(options);
        const string exe = "\"C:\\Program Files\\SARAFF DjVuFolio\\DjVuFolio.exe\"";

        AssertVerb(plan, @"Software\Classes\Directory\shell\SaraffDjVuFolio.Archive",
            "Create DjVu archive in DjVuFolio...", exe + " --create \"%1\"");
        AssertVerb(plan, @"Software\Classes\Directory\shell\SaraffDjVuFolio.QuickArchive",
            "Quick-create DjVu archive in DjVuFolio", exe + " --create-quick \"%1\"");
        AssertVerb(plan, @"Software\Classes\Directory\Background\shell\SaraffDjVuFolio.Archive",
            "Create DjVu archive in DjVuFolio...", exe + " --create \"%V\"");
        AssertVerb(plan, @"Software\Classes\Directory\Background\shell\SaraffDjVuFolio.QuickArchive",
            "Quick-create DjVu archive in DjVuFolio", exe + " --create-quick \"%V\"");

        foreach (string extension in ShellIntegrationOptions.CreateSourceExtensions) {
            string shellKey = @"Software\Classes\SystemFileAssociations\" + extension + @"\shell";
            AssertVerb(plan, shellKey + @"\SaraffDjVuFolio.Archive",
                "Create DjVu archive in DjVuFolio...", exe + " --create \"%1\"");
            AssertVerb(plan, shellKey + @"\SaraffDjVuFolio.QuickArchive",
                "Quick-create DjVu archive in DjVuFolio", exe + " --create-quick \"%1\"");
        }

        AssertVerb(plan, @"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Open",
            "Open in DjVuFolio", exe + " \"%1\"");
        AssertVerb(plan, @"Software\Classes\SystemFileAssociations\.djv\shell\SaraffDjVuFolio.Open",
            "Open in DjVuFolio", exe + " \"%1\"");
        AssertVerb(plan, @"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Mount",
            "Mount as disk", exe + " --mount \"%1\"");
        AssertVerb(plan, @"Software\Classes\SystemFileAssociations\.djv\shell\SaraffDjVuFolio.Mount",
            "Mount as disk", exe + " --mount \"%1\"");
    }

    [Fact]
    public void WindowsContextMenuPlan_UsesRussianLabels() {
        WindowsIntegrationPlan plan = WindowsIntegrationPlanBuilder.BuildContextMenuInstall(
            WindowsOptions("ru"));

        AssertVerbContainsLabel(plan, @"Software\Classes\Directory\shell\SaraffDjVuFolio.Archive",
            "Создать DjVu-архив в DjVuFolio...");
        AssertVerbContainsLabel(plan, @"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Open",
            "Открыть в DjVuFolio");
        AssertVerbContainsLabel(plan, @"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Mount",
            "Подключить как диск");
    }

    [Fact]
    public void WindowsInstall_WithFlagsBuildsOnlyRequestedParts() {
        ShellIntegrationOptions options = WindowsOptions();
        WindowsIntegrationPlan contextOnly = WindowsIntegrationPlanBuilder.BuildInstall(
            options, contextMenu: true, fileAssociation: false);
        Assert.Contains(contextOnly.Values, value =>
            value.KeyPath.StartsWith(@"Software\Classes\Directory\shell\", StringComparison.Ordinal));
        Assert.DoesNotContain(contextOnly.Values, value =>
            value.KeyPath.StartsWith(@"Software\Classes\SARAFF.DjVuFolio.DjVu", StringComparison.Ordinal));

        WindowsIntegrationPlan associationOnly = WindowsIntegrationPlanBuilder.BuildInstall(
            options, contextMenu: false, fileAssociation: true);
        Assert.DoesNotContain(associationOnly.Values, value =>
            value.KeyPath.StartsWith(@"Software\Classes\Directory\shell\", StringComparison.Ordinal));
        Assert.Contains(associationOnly.Values, value =>
            value.KeyPath == @"Software\Classes\SARAFF.DjVuFolio.DjVu\shell\open\command");

        WindowsIntegrationPlan empty = WindowsIntegrationPlanBuilder.BuildInstall(
            options, contextMenu: false, fileAssociation: false);
        Assert.Empty(empty.Values);
    }

    [Fact]
    public void WindowsUninstallPlan_RemovesOnlyOwnKeysValuesAndDefaults() {
        ShellIntegrationOptions options = WindowsOptions();
        WindowsIntegrationPlan plan = WindowsIntegrationPlanBuilder.BuildUninstall(options);

        Assert.Contains(@"Software\Classes\SARAFF.DjVuFolio.DjVu", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\Applications\DjVuFolio.exe", plan.DeleteKeys);
        Assert.Contains(@"Software\SARAFF\DjVuFolio\Capabilities", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\Directory\shell\SaraffDjVuFolio.Archive", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\Directory\Background\shell\SaraffDjVuFolio.QuickArchive", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\SystemFileAssociations\.png\shell\SaraffDjVuFolio.Archive", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\SystemFileAssociations\.pdf\shell\SaraffDjVuFolio.QuickArchive", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Open", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\SystemFileAssociations\.djvu\shell\SaraffDjVuFolio.Mount", plan.DeleteKeys);
        Assert.Contains(@"Software\Classes\SystemFileAssociations\.djv\shell\SaraffDjVuFolio.Mount", plan.DeleteKeys);

        Assert.Contains(plan.DeleteValues, value =>
            value.KeyPath == @"Software\RegisteredApplications" && value.Name == options.ApplicationId);
        Assert.Contains(plan.DeleteValues, value =>
            value.KeyPath == @"Software\Classes\.djvu\OpenWithProgids" && value.Name == options.ProgId);
        Assert.Contains(plan.CleanupDefaults, cleanup =>
            cleanup.KeyPath == @"Software\Classes\.djvu" && cleanup.ExpectedValue == options.ProgId);
        Assert.Contains(plan.CleanupDefaults, cleanup =>
            cleanup.KeyPath == @"Software\Classes\.djv" && cleanup.ExpectedValue == options.ProgId);
    }

    [Fact]
    public void DotNetHostOptions_BuildCommandWithAssemblyPath() {
        var options = new ShellIntegrationOptions {
            ExecutablePath = @"C:\Program Files\dotnet\dotnet.exe",
            AssemblyPath = @"C:\Apps\DjVuFolio\DjVuFolio.dll",
            Language = "en",
        };
        WindowsIntegrationPlan plan = WindowsIntegrationPlanBuilder.BuildContextMenuInstall(options);

        Assert.Contains(plan.Values, value =>
            value.KeyPath == @"Software\Classes\Directory\shell\SaraffDjVuFolio.Archive\command"
            && value.Value == "\"C:\\Program Files\\dotnet\\dotnet.exe\" \"C:\\Apps\\DjVuFolio\\DjVuFolio.dll\" --create \"%1\"");
        Assert.True(options.IsDotNetHost);
    }

    [Fact]
    public void LinuxDesktopEntry_ContainsExecIconAndBothMimeTypes() {
        var options = new ShellIntegrationOptions {
            ExecutablePath = "/opt/saraff-djvufolio/DjVuFolio/DjVuFolio",
            IconPath = "/opt/saraff-djvufolio/DjVuFolio/Assets/DjVuFolio.svg",
            Language = "en",
        };

        string content = LinuxIntegrationPlanBuilder.BuildDesktopEntry(options);

        Assert.Contains("[Desktop Entry]", content);
        Assert.Contains("Name=SARAFF DjVu Folio", content);
        Assert.Contains("Exec=\"/opt/saraff-djvufolio/DjVuFolio/DjVuFolio\" %F", content);
        Assert.Contains("Icon=/opt/saraff-djvufolio/DjVuFolio/Assets/DjVuFolio.svg", content);
        Assert.Contains("MimeType=image/vnd.djvu;image/vnd.djvu+multipage;", content);
    }

    [Fact]
    public void LinuxDesktopEntry_EscapesSpacesAndPercentInExec() {
        var options = new ShellIntegrationOptions {
            ExecutablePath = "/home/user/My App 100%/DjVuFolio",
        };

        string content = LinuxIntegrationPlanBuilder.BuildDesktopEntry(options);

        Assert.Contains("Exec=\"/home/user/My App 100%%/DjVuFolio\" %F", content);
    }

    [Fact]
    public void LinuxContextMenuPlan_CreatesServiceMenuAndNautilusScripts() {
        using var temp = new TempDirectory();
        var options = new ShellIntegrationOptions {
            ExecutablePath = "/opt/saraff-djvufolio/DjVuFolio/DjVuFolio",
            IconPath = "/opt/saraff-djvufolio/DjVuFolio/Assets/DjVuFolio.svg",
            Language = "ru",
        };
        LinuxIntegrationPlan plan = LinuxIntegrationPlanBuilder.BuildContextMenuInstall(options, temp.Root);
        LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(temp.Root);

        Assert.Equal(5, plan.Files.Count);
        Assert.Contains(paths.ServiceMenuFilePath, plan.Files.Keys);
        Assert.Contains(paths.NautilusCreateScriptPath, plan.Files.Keys);
        Assert.Contains(paths.NautilusQuickScriptPath, plan.Files.Keys);
        Assert.Contains(paths.MountServiceMenuFilePath, plan.Files.Keys);
        Assert.Contains(paths.NautilusMountScriptPath, plan.Files.Keys);
        Assert.Contains(paths.NautilusCreateScriptPath, plan.ExecutableFiles);
        Assert.Contains(paths.NautilusQuickScriptPath, plan.ExecutableFiles);
        Assert.Contains(paths.NautilusMountScriptPath, plan.ExecutableFiles);

        string serviceMenu = plan.Files[paths.ServiceMenuFilePath];
        Assert.Contains("Exec=\"/opt/saraff-djvufolio/DjVuFolio/DjVuFolio\" --create %F", serviceMenu);
        Assert.Contains("Exec=\"/opt/saraff-djvufolio/DjVuFolio/DjVuFolio\" --create-quick %f", serviceMenu);
        Assert.Contains("Создать DjVu-архив в DjVuFolio...", serviceMenu);

        string mountMenu = plan.Files[paths.MountServiceMenuFilePath];
        Assert.Contains("MimeType=image/vnd.djvu;image/vnd.djvu+multipage;", mountMenu);
        Assert.Contains("--mount %f", mountMenu);
        Assert.Contains("Подключить как диск", mountMenu);

        string createScript = plan.Files[paths.NautilusCreateScriptPath];
        Assert.Contains("#!/bin/sh", createScript);
        Assert.Contains("--create \"$@\"", createScript);
        string quickScript = plan.Files[paths.NautilusQuickScriptPath];
        Assert.Contains("--create-quick \"$1\"", quickScript);
        string mountScript = plan.Files[paths.NautilusMountScriptPath];
        Assert.Contains("--mount \"$1\"", mountScript);
    }

    [SkippableFact]
    public void LinuxStatus_ReportsLegacyPartialContextMenuAsPresentButNotInstalled() {
        Skip.IfNot(OperatingSystem.IsLinux(), "Linux desktop integration status is Linux-only.");
        using var temp = new TempDirectory();
        var options = new ShellIntegrationOptions {
            ExecutablePath = "/opt/saraff-djvufolio/DjVuFolio/DjVuFolio",
        };
        LinuxIntegrationPlan plan = LinuxIntegrationPlanBuilder.BuildContextMenuInstall(options, temp.Root);
        LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(temp.Root);
        foreach (string path in new[] {
            paths.ServiceMenuFilePath,
            paths.NautilusCreateScriptPath,
            paths.NautilusQuickScriptPath,
        }) {
            string? directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) {
                Directory.CreateDirectory(directory);
            }
            File.WriteAllText(path, plan.Files[path]);
        }

        var integration = new LinuxShellIntegration(temp.Root);
        ShellIntegrationStatus status = integration.GetStatus(options);

        Assert.True(status.ContextMenuPresent);
        Assert.False(status.ContextMenuInstalled);
    }

    [Fact]
    public void LinuxInstallPlan_WithFlagsWritesOnlyRequestedFiles() {
        using var temp = new TempDirectory();
        ShellIntegrationOptions options = new() {
            ExecutablePath = "/opt/saraff-djvufolio/DjVuFolio/DjVuFolio",
        };
        LinuxIntegrationPlan associationOnly = LinuxIntegrationPlanBuilder.BuildInstall(
            options, contextMenu: false, fileAssociation: true, dataHome: temp.Root);
        LinuxIntegrationPaths paths = LinuxIntegrationPlanBuilder.GetPaths(temp.Root);

        Assert.Single(associationOnly.Files);
        Assert.True(associationOnly.Files.ContainsKey(paths.DesktopFilePath));

        LinuxIntegrationPlan contextOnly = LinuxIntegrationPlanBuilder.BuildInstall(
            options, contextMenu: true, fileAssociation: false, dataHome: temp.Root);
        Assert.Equal(5, contextOnly.Files.Count);
        Assert.DoesNotContain(paths.DesktopFilePath, contextOnly.Files.Keys);

        Assert.Contains(paths.DesktopFilePath, LinuxIntegrationPlanBuilder.BuildAssociationUninstall(temp.Root).DeleteFiles);
        Assert.Contains(paths.ServiceMenuFilePath, LinuxIntegrationPlanBuilder.BuildContextMenuUninstall(temp.Root).DeleteFiles);
    }

    private static void AssertVerb(
        WindowsIntegrationPlan plan,
        string verbKey,
        string expectedLabel,
        string expectedCommand) {

        AssertVerbContainsLabel(plan, verbKey, expectedLabel);
        Assert.Contains(plan.Values, value =>
            value.KeyPath == verbKey + @"\command"
            && value.Name == null
            && value.Value == expectedCommand);
    }

    private static void AssertVerbContainsLabel(
        WindowsIntegrationPlan plan,
        string verbKey,
        string expectedLabel) {

        Assert.Contains(plan.Values, value =>
            value.KeyPath == verbKey && value.Name == "MUIVerb" && value.Value == expectedLabel);
        Assert.Contains(plan.Values, value =>
            value.KeyPath == verbKey && value.Name == null && value.Value == expectedLabel);
    }
}
