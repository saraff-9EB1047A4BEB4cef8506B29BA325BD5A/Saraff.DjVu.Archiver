namespace Saraff.DjVu.Archiver.App.ViewModels;

public sealed record ExtractionOptions(
    bool AllPages,
    bool RestoreOriginalPaths,
    bool StripRoot,
    bool Flat,
    bool Overwrite);
