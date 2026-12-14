namespace Saraff.DjVu.Archiver.App.Services;

public sealed record ArchiveCreationSettings(
    string ProfileName,
    int Dpi,
    bool IncludeRootFolder,
    bool Recursive,
    bool PreserveHierarchy) {
    public static ArchiveCreationSettings Default { get; } = new(
        "auto",
        0,
        IncludeRootFolder: true,
        Recursive: true,
        PreserveHierarchy: true);
}
