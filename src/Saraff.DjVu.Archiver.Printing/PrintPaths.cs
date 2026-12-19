using System;
using System.IO;

namespace Saraff.DjVu.Archiver.Printing;

/// <summary>
/// Resolves locations used by the print inbox and virtual printer.
/// </summary>
public static class PrintPaths {

    public const string DefaultPrinterName = "SARAFF DjVuFolio";
    public const string IncomingFileName = "print.pdf";
    internal const string WorkDirectoryName = "work";
    internal const string ProcessedDirectoryName = "processed";
    internal const string FailedDirectoryName = "failed";

    public static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "SARAFF",
        "DjVuFolio");

    public static string DefaultInboxDirectory => Path.Combine(DataDirectory, "PrintInbox");

    public static string DefaultPrinterPortFile => Path.Combine(DefaultInboxDirectory, IncomingFileName);

    public static string SettingsFilePath => Path.Combine(DataDirectory, "printing.json");

    public static string ResolveInboxDirectory(string? configured) {
        if (!TryResolveInboxDirectory(configured, out string resolved, out string? error)) {
            throw new ArgumentException(error ?? "The print inbox path is invalid.", nameof(configured));
        }
        return resolved;
    }

    public static bool TryResolveInboxDirectory(
        string? configured,
        out string resolved,
        out string? error) {

        try {
            resolved = string.IsNullOrWhiteSpace(configured)
                ? DefaultInboxDirectory
                : Path.GetFullPath(configured!.Trim());
            if (ContainsControlCharacters(resolved)) {
                resolved = "";
                error = "The print inbox path must not contain control characters.";
                return false;
            }
            error = null;
            return true;
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is NotSupportedException
            || exception is PathTooLongException
            || exception is System.Security.SecurityException) {
            resolved = "";
            error = exception.Message;
            return false;
        }
    }

    public static bool TryGetFullPath(string? path, out string fullPath) {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(path)) {
            return false;
        }
        try {
            fullPath = Path.GetFullPath(path!.Trim());
            return true;
        } catch (Exception exception) when (
            exception is ArgumentException
            || exception is NotSupportedException
            || exception is PathTooLongException
            || exception is System.Security.SecurityException) {
            return false;
        }
    }

    public static bool ContainsControlCharacters(string? value) {
        if (string.IsNullOrEmpty(value)) {
            return false;
        }
        foreach (char character in value!) {
            if (character < ' ' || character == '\u007f') {
                return true;
            }
        }
        return false;
    }

    public static void EnsureInboxDirectories(string inboxDirectory) {
        string inbox = Path.GetFullPath(inboxDirectory);
        Directory.CreateDirectory(inbox);
        Directory.CreateDirectory(Path.Combine(inbox, WorkDirectoryName));
        Directory.CreateDirectory(Path.Combine(inbox, ProcessedDirectoryName));
        Directory.CreateDirectory(Path.Combine(inbox, FailedDirectoryName));
    }
}
