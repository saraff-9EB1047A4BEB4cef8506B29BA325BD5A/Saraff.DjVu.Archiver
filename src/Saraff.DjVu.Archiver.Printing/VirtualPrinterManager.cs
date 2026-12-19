using System;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// State of the OS virtual printer queue.
/// </summary>
public sealed record VirtualPrinterStatus {
    public bool IsSupported { get; init; } = true;

    public bool IsInstalled { get; init; }

    public string PrinterName { get; init; } = PrintPaths.DefaultPrinterName;

    public string? PortName { get; init; }

    public string? DriverName { get; init; }

    public string? Message { get; init; }
}

/// <summary>
/// Installs and removes an OS print queue that writes PDF jobs into the print inbox.
/// </summary>
public abstract class VirtualPrinterManager {

    public static VirtualPrinterManager CreateDefault() {
        if (OperatingSystem.IsWindows()) {
            return new Windows.WindowsVirtualPrinterManager();
        }
        if (OperatingSystem.IsLinux()) {
            return new Linux.LinuxVirtualPrinterManager();
        }
        return new UnsupportedVirtualPrinterManager();
    }

    public abstract string Platform { get; }

    public virtual bool IsSupported => true;

    public abstract string GetPortName(string inboxDirectory);

    public abstract VirtualPrinterStatus GetStatus(string printerName, string inboxDirectory);

    public abstract void Install(string printerName, string inboxDirectory);

    public abstract void Uninstall(string printerName, string inboxDirectory);
}

internal sealed class UnsupportedVirtualPrinterManager : VirtualPrinterManager {

    public override string Platform => "unsupported";

    public override bool IsSupported => false;

    public override string GetPortName(string inboxDirectory) => inboxDirectory;

    public override VirtualPrinterStatus GetStatus(string printerName, string inboxDirectory) {
        return new VirtualPrinterStatus {
            IsSupported = false,
            IsInstalled = false,
            PrinterName = printerName,
            Message = "Virtual printer is not supported on this platform.",
        };
    }

    public override void Install(string printerName, string inboxDirectory) {
        throw new NotSupportedException("Virtual printer is not supported on this platform.");
    }

    public override void Uninstall(string printerName, string inboxDirectory) {
        throw new NotSupportedException("Virtual printer is not supported on this platform.");
    }
}
