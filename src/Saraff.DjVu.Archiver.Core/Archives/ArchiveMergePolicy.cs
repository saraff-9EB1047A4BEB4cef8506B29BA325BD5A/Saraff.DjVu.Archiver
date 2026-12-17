namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Defines how an imported subtree is combined with an existing folder.
/// </summary>
public enum ArchiveMergePolicy {
    /// <summary>Add colliding nodes with a numeric suffix.</summary>
    Suffix,
    /// <summary>Merge folders recursively; colliding pages get a numeric suffix.</summary>
    Merge,
    /// <summary>Replace colliding folders and pages.</summary>
    Replace,
}
