using System;
using System.Collections.Generic;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;

namespace Saraff.DjVu.Archiver.Archives;

public interface IArchiveInspector {
    ArchiveInfo Read(string path);
}

public interface IArchiveCreator {
    ArchiveCreationResult Create(
        ImportPlan plan,
        string outputPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveBatchCreationResult CreateBatch(
        ImportBatchPlan batch,
        string outputDirectory,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyCollection<string>? approvedOverwritePaths = null);
}

public interface IArchiveEditSessionFactory {
    ArchiveEditSession Open(
        string archivePath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public interface IArchiveEditor {
    ArchiveEditResult AddPages(
        string archivePath,
        IReadOnlyList<string> sources,
        string? folderPath = null,
        string? beforePagePath = null,
        string? afterPagePath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult CreateFolder(
        string archivePath,
        string folderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult Rename(
        string archivePath,
        string path,
        string newName,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult Move(
        string archivePath,
        string path,
        string destinationFolderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult MoveRelative(
        string archivePath,
        string path,
        string destinationFolderPath,
        string? beforePath,
        string? afterPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult MoveMany(
        string archivePath,
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult Remove(
        string archivePath,
        string path,
        bool keepPages = false,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default);

    ArchiveEditResult SetDocumentMetadata(
        string archivePath,
        IReadOnlyDictionary<string, string> metadata,
        bool overwriteExisting = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult SetPageRotation(
        string archivePath,
        string pagePath,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult SetPageRotation(
        string archivePath,
        int pageIndex,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult RotatePage(
        string archivePath,
        string pagePath,
        bool clockwise = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);

    ArchiveEditResult SetNodeTitle(
        string archivePath,
        string nodePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null);
}

public interface IArchiveTester {
    ArchiveTestResult Test(string path, CancellationToken cancellationToken = default);
}

public sealed class ArchiveInspectorAdapter : IArchiveInspector {
    public ArchiveInfo Read(string path) => ArchiveInspector.Read(path);
}

public sealed class ArchiveCreatorAdapter : IArchiveCreator {
    public ArchiveCreationResult Create(
        ImportPlan plan,
        string outputPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveCreator.Create(plan, outputPath, options, cancellationToken, progress);

    public ArchiveBatchCreationResult CreateBatch(
        ImportBatchPlan batch,
        string outputDirectory,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null,
        IReadOnlyCollection<string>? approvedOverwritePaths = null) =>
        ArchiveCreator.CreateBatch(batch, outputDirectory, options, cancellationToken, progress, approvedOverwritePaths);
}

public sealed class ArchiveEditSessionFactory : IArchiveEditSessionFactory {
    public ArchiveEditSession Open(
        string archivePath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditSession.Open(archivePath, options, cancellationToken, progress);
}

public sealed class ArchiveEditorAdapter : IArchiveEditor {
    public ArchiveEditResult AddPages(
        string archivePath,
        IReadOnlyList<string> sources,
        string? folderPath = null,
        string? beforePagePath = null,
        string? afterPagePath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.AddPages(archivePath, sources, folderPath, beforePagePath, afterPagePath, options, cancellationToken, progress);

    public ArchiveEditResult CreateFolder(
        string archivePath,
        string folderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.CreateFolder(archivePath, folderPath, options, cancellationToken);

    public ArchiveEditResult Rename(
        string archivePath,
        string path,
        string newName,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.Rename(archivePath, path, newName, options, cancellationToken);

    public ArchiveEditResult Move(
        string archivePath,
        string path,
        string destinationFolderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.Move(archivePath, path, destinationFolderPath, options, cancellationToken);

    public ArchiveEditResult MoveRelative(
        string archivePath,
        string path,
        string destinationFolderPath,
        string? beforePath,
        string? afterPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.MoveRelative(archivePath, path, destinationFolderPath, beforePath, afterPath, options, cancellationToken);

    public ArchiveEditResult MoveMany(
        string archivePath,
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.MoveMany(archivePath, paths, destinationFolderPath, beforePath, afterPath, options, cancellationToken);

    public ArchiveEditResult Remove(
        string archivePath,
        string path,
        bool keepPages = false,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) =>
        ArchiveEditor.Remove(archivePath, path, keepPages, options, cancellationToken);

    public ArchiveEditResult SetDocumentMetadata(
        string archivePath,
        IReadOnlyDictionary<string, string> metadata,
        bool overwriteExisting = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.SetDocumentMetadata(archivePath, metadata, overwriteExisting, options, cancellationToken, progress);

    public ArchiveEditResult SetPageRotation(
        string archivePath,
        string pagePath,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.SetPageRotation(archivePath, pagePath, rotation, options, cancellationToken, progress);

    public ArchiveEditResult SetPageRotation(
        string archivePath,
        int pageIndex,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.SetPageRotation(archivePath, pageIndex, rotation, options, cancellationToken, progress);

    public ArchiveEditResult RotatePage(
        string archivePath,
        string pagePath,
        bool clockwise = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.RotatePage(archivePath, pagePath, clockwise, options, cancellationToken, progress);

    public ArchiveEditResult SetNodeTitle(
        string archivePath,
        string nodePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) =>
        ArchiveEditor.SetNodeTitle(archivePath, nodePath, title, options, cancellationToken, progress);
}

public sealed class ArchiveTesterAdapter : IArchiveTester {
    public ArchiveTestResult Test(string path, CancellationToken cancellationToken = default) =>
        ArchiveTester.Test(path, cancellationToken);
}
