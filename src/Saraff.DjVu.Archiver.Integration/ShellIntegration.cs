namespace Saraff.DjVu.Archiver.Integration;

/// <summary>
/// Describes the current state of shell integration.
/// </summary>
public sealed record ShellIntegrationStatus {

    public bool IsSupported { get; init; }

    public bool ContextMenuInstalled { get; init; }

    /// <summary>
    /// Gets a value indicating whether any version of the Explorer context menu is present.
    /// </summary>
    public bool ContextMenuPresent { get; init; }

    public bool FileAssociationInstalled { get; init; }

    /// <summary>
    /// Gets a value indicating whether the installed commands point to the current executable.
    /// </summary>
    public bool MatchesCurrentExecutable { get; init; } = true;

    /// <summary>
    /// Gets the executable path recorded by the integration, if any.
    /// </summary>
    public string? RegisteredExecutablePath { get; init; }

    public static ShellIntegrationStatus Unsupported { get; } = new() { IsSupported = false };
}

/// <summary>
/// Performs shell integration for the current operating system.
/// </summary>
public abstract class ShellIntegration {

    /// <summary>
    /// Creates the integration implementation for the current operating system.
    /// </summary>
    public static ShellIntegration CreateDefault() {
        if (OperatingSystem.IsWindows()) {
            return new Windows.WindowsShellIntegration();
        }
        if (OperatingSystem.IsLinux()) {
            return new Linux.LinuxShellIntegration();
        }
        return new UnsupportedShellIntegration();
    }

    public abstract string Platform { get; }

    public abstract bool IsSupported { get; }

    public virtual bool CanOpenDefaultAppsSettings => false;

    public abstract ShellIntegrationStatus GetStatus(ShellIntegrationOptions? options = null);

    public abstract void SetContextMenu(ShellIntegrationOptions options, bool enabled);

    public abstract void SetFileAssociation(ShellIntegrationOptions options, bool enabled);

    public virtual void Install(
        ShellIntegrationOptions options,
        bool contextMenu = true,
        bool fileAssociation = true) {

        if (!this.IsSupported) {
            throw new NotSupportedException("Shell integration is not supported on this platform.");
        }
        if (string.IsNullOrWhiteSpace(options.ExecutablePath)) {
            throw new System.ArgumentException("An application executable path is required.", nameof(options));
        }
        this.SetContextMenu(options, contextMenu);
        this.SetFileAssociation(options, fileAssociation);
    }

    public virtual void Uninstall(ShellIntegrationOptions options) {
        if (!this.IsSupported) {
            return;
        }
        this.SetContextMenu(options, false);
        this.SetFileAssociation(options, false);
    }

    public virtual bool OpenDefaultAppsSettings() => false;
}

internal sealed class UnsupportedShellIntegration : ShellIntegration {

    public override string Platform => "unsupported";

    public override bool IsSupported => false;

    public override ShellIntegrationStatus GetStatus(ShellIntegrationOptions? options = null) =>
        ShellIntegrationStatus.Unsupported;

    public override void SetContextMenu(ShellIntegrationOptions options, bool enabled) {
        throw new System.NotSupportedException("Shell integration is not supported on this platform.");
    }

    public override void SetFileAssociation(ShellIntegrationOptions options, bool enabled) {
        throw new System.NotSupportedException("Shell integration is not supported on this platform.");
    }
}
