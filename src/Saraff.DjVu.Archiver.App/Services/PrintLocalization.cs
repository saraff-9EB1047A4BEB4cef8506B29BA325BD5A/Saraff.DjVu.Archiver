using Saraff.DjVu.Archiver.Printing;

namespace Saraff.DjVu.Archiver.App.Services;

internal static class PrintLocalization {

    public static string FormatValidationIssue(PrintSettings settings) {
        PrintSettingsIssue issue = settings.GetValidationIssue(out string? detail);
        return FormatValidationIssue(settings, issue, detail);
    }

    public static string FormatValidationIssue(
        PrintSettings settings,
        PrintSettingsIssue issue,
        string? detail) {

        return issue switch {
            PrintSettingsIssue.DpiOutOfRange => Loc.F("Settings.PrintValidationDpi", settings.Dpi),
            PrintSettingsIssue.InboxPathInvalid => Loc.F(
                "Settings.PrintValidationInbox",
                detail ?? ""),
            PrintSettingsIssue.ArchivePathMissing => Loc.T("Settings.PrintValidationArchiveMissing"),
            PrintSettingsIssue.ArchivePathInvalid => Loc.T("Settings.PrintValidationArchiveInvalid"),
            PrintSettingsIssue.OutputDirectoryMissing => Loc.T("Settings.PrintValidationOutputMissing"),
            PrintSettingsIssue.OutputDirectoryInvalid => Loc.T("Settings.PrintValidationOutputInvalid"),
            _ => "",
        };
    }
}
