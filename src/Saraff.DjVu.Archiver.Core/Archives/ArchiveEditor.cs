using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.Storage;
using Saraff.DjVu.Tiff;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the result of an archive edit.
/// </summary>
public sealed record ArchiveEditResult(
    string ArchivePath,
    int PageCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Edits the tree and pages of an existing archive.
/// </summary>
public static class ArchiveEditor {

    /// <summary>
    /// Adds pages from TIFF sources to a folder or before/after a page.
    /// </summary>
    public static ArchiveEditResult AddPages(
        string archivePath,
        IReadOnlyList<string> sources,
        string? folderPath = null,
        string? beforePagePath = null,
        string? afterPagePath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (sources == null || sources.Count == 0) {
            throw new ArgumentException("At least one source is required.", nameof(sources));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        AddPagesCore(
            context,
            sources,
            folderPath,
            beforePagePath,
            afterPagePath,
            options,
            cancellationToken);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Adds pages and returns the resulting page index for each source file.
    /// </summary>
    public static (ArchiveEditResult Result, IReadOnlyDictionary<string, int> PageIndices) AddPagesWithPageIndices(
        string archivePath,
        IReadOnlyList<string> sources,
        string? folderPath,
        ArchiveCreationOptions? options,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (sources == null || sources.Count == 0) {
            throw new ArgumentException("At least one source is required.", nameof(sources));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        var imported = new Dictionary<string, ArchivePage>(StringComparer.OrdinalIgnoreCase);
        AddPagesCore(
            context,
            sources,
            folderPath,
            null,
            null,
            options,
            cancellationToken,
            imported);
        ArchiveEditResult result = SaveContext(
            context,
            archivePath,
            options,
            cancellationToken,
            progress);
        var indices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var current = context.Tree.EnumeratePages().ToDictionary(page => page, page => page.PageIndex);
        foreach (KeyValuePair<string, ArchivePage> pair in imported) {
            if (current.TryGetValue(pair.Value, out int index)) {
                indices[pair.Key] = index;
            }
        }
        return (result, indices);
    }

    internal static void AddPagesCore(
        EditContext context,
        IReadOnlyList<string> sources,
        string? folderPath,
        string? beforePagePath,
        string? afterPagePath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IDictionary<string, ArchivePage>? importedPageMap = null,
        IProgress<ArchiveProgress>? progress = null) {

        if (sources == null || sources.Count == 0) {
            throw new ArgumentException("At least one source is required.", nameof(sources));
        }
        ArchiveFolder parent;
        int anchorInsertionIndex = -1;
        if (!string.IsNullOrWhiteSpace(beforePagePath) || !string.IsNullOrWhiteSpace(afterPagePath)) {
            string path = !string.IsNullOrWhiteSpace(beforePagePath) ? beforePagePath! : afterPagePath!;
            ArchivePage page = context.Tree.FindPage(path)
                ?? throw new InvalidOperationException("The target page was not found: " + path);
            parent = page.Parent ?? throw new InvalidOperationException("The target page has no parent folder.");
            anchorInsertionIndex = parent.Children.ToList().IndexOf(page);
            if (!string.IsNullOrWhiteSpace(afterPagePath)) {
                anchorInsertionIndex++;
            }
        } else {
            parent = string.IsNullOrWhiteSpace(folderPath)
                ? context.Tree.Root
                : context.Tree.FindFolder(folderPath!)
                    ?? throw new InvalidOperationException("The target folder was not found: " + folderPath);
        }

        var request = new ImportRequest {
            IncludeRootFolder = false,
            PreserveHierarchy = true,
            Recursive = true,
            SortOrder = options.SortOrder,
            NoReencode = options.NoReencode,
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }

        ImportPlan importPlan = ImportPlanner.Create(request);
        string tempRoot = string.IsNullOrWhiteSpace(options.TempDirectory)
            ? Path.GetTempPath()
            : Path.GetFullPath(options.TempDirectory!);
        Directory.CreateDirectory(tempRoot);
        string tempDirectory = Path.Combine(
            tempRoot,
            "dvfolio-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try {
            var encoder = new DjVuEncoder(options.EncoderOptions);
            Dictionary<ArchivePage, byte[]> importedPageData = EncodeImportPlan(
                importPlan,
                options,
                tempDirectory,
                encoder,
                cancellationToken,
                progress);
            List<ArchiveNode> importedFolders = importPlan.Tree.Root.Children
                .Where(child => child.Kind == ArchiveNodeKind.Folder)
                .ToList();
            List<ArchiveNode> importedPages = importPlan.Tree.Root.Children
                .Where(child => child.Kind == ArchiveNodeKind.Page)
                .ToList();
            if (anchorInsertionIndex >= 0) {
                int pageIndex = Math.Max(anchorInsertionIndex, GetFolderInsertionIndex(parent));
                foreach (ArchiveNode child in importedPages) {
                    CloneNode(
                        parent,
                        ref pageIndex,
                        child,
                        importedPageData,
                        context.Pages,
                        options.MergePolicy,
                        importedPageMap);
                }
                int folderIndex = GetFolderInsertionIndex(parent);
                foreach (ArchiveNode child in importedFolders) {
                    CloneNode(
                        parent,
                        ref folderIndex,
                        child,
                        importedPageData,
                        context.Pages,
                        options.MergePolicy,
                        importedPageMap);
                }
            } else {
                int folderIndex = GetFolderInsertionIndex(parent);
                foreach (ArchiveNode child in importedFolders) {
                    CloneNode(
                        parent,
                        ref folderIndex,
                        child,
                        importedPageData,
                        context.Pages,
                        options.MergePolicy,
                        importedPageMap);
                }
                int pageIndex = parent.Children.Count;
                foreach (ArchiveNode child in importedPages) {
                    CloneNode(
                        parent,
                        ref pageIndex,
                        child,
                        importedPageData,
                        context.Pages,
                        options.MergePolicy,
                        importedPageMap);
                }
            }
        } finally {
            DeleteDirectory(tempDirectory);
        }
        context.Tree.RefreshPageIndices();
    }

    /// <summary>
    /// Creates an empty folder.
    /// </summary>
    public static ArchiveEditResult CreateFolder(
        string archivePath,
        string folderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        if (string.IsNullOrWhiteSpace(folderPath)) {
            throw new ArgumentException("A folder path is required.", nameof(folderPath));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken);
        CreateFolderCore(context, folderPath);
        return SaveContext(context, archivePath, options, cancellationToken);
    }

    internal static void CreateFolderCore(EditContext context, string folderPath) {
        if (string.IsNullOrWhiteSpace(folderPath)) {
            throw new ArgumentException("A folder path is required.", nameof(folderPath));
        }
        string normalized = folderPath.Replace('\\', '/').Trim('/');
        int slash = normalized.LastIndexOf('/');
        string parentPath = slash < 0 ? "" : normalized.Substring(0, slash);
        string name = slash < 0 ? normalized : normalized.Substring(slash + 1);
        ArchiveFolder parent = string.IsNullOrEmpty(parentPath)
            ? context.Tree.Root
            : context.Tree.FindFolder(parentPath)
                ?? throw new InvalidOperationException("The parent folder was not found: " + parentPath);
        if (parent.Children.Any(child => string.Equals(child.Name, name, StringComparison.Ordinal))) {
            throw new InvalidOperationException("The folder already exists: " + normalized);
        }
        int index = 0;
        while (index < parent.Children.Count && parent.Children[index].Kind == ArchiveNodeKind.Folder) {
            index++;
        }
        parent.Insert(index, new ArchiveFolder(name));
        context.Tree.RefreshPageIndices();
    }

    /// <summary>
    /// Renames a folder or page.
    /// </summary>
    public static ArchiveEditResult Rename(
        string archivePath,
        string path,
        string newName,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        if (string.IsNullOrWhiteSpace(newName)
            || newName.IndexOf('/') >= 0
            || newName.IndexOf('\\') >= 0) {
            throw new ArgumentException("The new name is not valid.", nameof(newName));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken);
        RenameCore(context, path, newName);
        return SaveContext(context, archivePath, options, cancellationToken);
    }

    internal static void RenameCore(EditContext context, string path, string newName) {
        if (string.IsNullOrWhiteSpace(newName)
            || newName.IndexOf('/') >= 0
            || newName.IndexOf('\\') >= 0) {
            throw new ArgumentException("The new name is not valid.", nameof(newName));
        }
        ArchiveNode node = context.Tree.FindNode(path)
            ?? throw new InvalidOperationException("The archive node was not found: " + path);
        if (node.Parent == null) {
            throw new InvalidOperationException("The root folder cannot be renamed.");
        }
        if (node.Parent.Children.Any(
            child => !ReferenceEquals(child, node)
                && string.Equals(child.Name, newName, StringComparison.Ordinal))) {
            throw new InvalidOperationException("The name already exists in the parent folder: " + newName);
        }
        node.Name = newName;
        SyncOriginalPaths(node);
        context.Tree.RefreshPageIndices();
    }

    /// <summary>
    /// Moves a folder or page into another folder.
    /// </summary>
    public static ArchiveEditResult Move(
        string archivePath,
        string path,
        string destinationFolderPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        return MoveRelative(
            archivePath,
            path,
            destinationFolderPath,
            beforePath: null,
            afterPath: null,
            options,
            cancellationToken);
    }

    /// <summary>
    /// Moves a folder or page into a folder at a specific position.
    /// </summary>
    public static ArchiveEditResult MoveRelative(
        string archivePath,
        string path,
        string destinationFolderPath,
        string? beforePath,
        string? afterPath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        return MoveMany(
            archivePath,
            new[] { path },
            destinationFolderPath,
            beforePath,
            afterPath,
            options,
            cancellationToken);
    }

    /// <summary>
    /// Moves multiple folders and/or pages into a folder at a specific position.
    /// </summary>
    public static ArchiveEditResult MoveMany(
        string archivePath,
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath = null,
        string? afterPath = null,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        if (paths == null || paths.Count == 0) {
            throw new ArgumentException("At least one source node is required.", nameof(paths));
        }
        if (!string.IsNullOrWhiteSpace(beforePath) && !string.IsNullOrWhiteSpace(afterPath)) {
            throw new ArgumentException("Specify either beforePath or afterPath, not both.");
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken);
        MoveManyCore(context, paths, destinationFolderPath, beforePath, afterPath);
        return SaveContext(context, archivePath, options, cancellationToken);
    }

    internal static void MoveManyCore(
        EditContext context,
        IReadOnlyList<string> paths,
        string destinationFolderPath,
        string? beforePath,
        string? afterPath) {

        if (paths == null || paths.Count == 0) {
            throw new ArgumentException("At least one source node is required.", nameof(paths));
        }
        if (!string.IsNullOrWhiteSpace(beforePath) && !string.IsNullOrWhiteSpace(afterPath)) {
            throw new ArgumentException("Specify either beforePath or afterPath, not both.");
        }

        var requested = new HashSet<ArchiveNode>();
        foreach (string path in paths) {
            if (string.IsNullOrWhiteSpace(path)) {
                throw new ArgumentException("A source node path is required.", nameof(paths));
            }
            ArchiveNode node = context.Tree.FindNode(path)
                ?? throw new InvalidOperationException("The archive node was not found: " + path);
            if (node.Parent == null) {
                throw new InvalidOperationException("The root folder cannot be moved.");
            }
            requested.Add(node);
        }

        var moving = new List<ArchiveNode>();
        var movingSet = new HashSet<ArchiveNode>();
        foreach (ArchiveNode node in OrderNodes(context.Tree.Root, requested)) {
            bool hasSelectedAncestor = false;
            for (ArchiveNode? parent = node.Parent; parent != null; parent = parent.Parent) {
                if (requested.Contains(parent)) {
                    hasSelectedAncestor = true;
                    break;
                }
            }
            if (!hasSelectedAncestor) {
                moving.Add(node);
                movingSet.Add(node);
            }
        }

        ArchiveFolder destination = string.IsNullOrWhiteSpace(destinationFolderPath)
            ? context.Tree.Root
            : context.Tree.FindFolder(destinationFolderPath)
                ?? throw new InvalidOperationException("The destination folder was not found: " + destinationFolderPath);

        foreach (ArchiveNode node in moving) {
            if (ReferenceEquals(node, destination) || IsDescendant(destination, node)) {
                throw new InvalidOperationException("A folder cannot be moved into itself or its descendant.");
            }
        }

        List<ArchiveNode> destinationChildren = destination.Children.ToList();
        var movingNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (ArchiveNode node in moving) {
            if (destinationChildren.Any(
                child => !ReferenceEquals(child, node)
                    && !movingSet.Contains(child)
                    && string.Equals(child.Name, node.Name, StringComparison.Ordinal))) {
                throw new InvalidOperationException("The destination already contains a node with this name.");
            }
            if (!movingNames.Add(node.Name)) {
                throw new InvalidOperationException("The destination already contains a node with this name.");
            }
        }

        int folderBoundary = GetFolderInsertionIndex(destinationChildren);
        int folderInsertion = folderBoundary;
        int pageInsertion = destinationChildren.Count;
        string? anchorPath = !string.IsNullOrWhiteSpace(beforePath) ? beforePath : afterPath;
        if (!string.IsNullOrWhiteSpace(anchorPath)) {
            ArchiveNode anchor = context.Tree.FindNode(anchorPath!)
                ?? throw new InvalidOperationException("The anchor node was not found: " + anchorPath);
            if (!ReferenceEquals(anchor.Parent, destination)) {
                throw new InvalidOperationException("The anchor node is not in the destination folder.");
            }
            if (movingSet.Contains(anchor)) {
                if (moving.Count == 1 && ReferenceEquals(moving[0], anchor)) {
                    context.Tree.RefreshPageIndices();
                    return;
                }
                throw new InvalidOperationException("The anchor node cannot be moved.");
            }
            int anchorPosition = destinationChildren.IndexOf(anchor);
            if (!string.IsNullOrWhiteSpace(afterPath)) {
                anchorPosition++;
            }
            if (anchor.Kind == ArchiveNodeKind.Folder) {
                folderInsertion = Math.Min(anchorPosition, folderBoundary);
                pageInsertion = folderBoundary;
            } else {
                folderInsertion = folderBoundary;
                pageInsertion = Math.Max(anchorPosition, folderBoundary);
            }
        }
        folderInsertion = Math.Clamp(folderInsertion, 0, destinationChildren.Count);
        pageInsertion = Math.Clamp(pageInsertion, folderBoundary, destinationChildren.Count);

        int folderRemovedBefore = CountMovingBefore(moving, destinationChildren, destination, folderInsertion);
        int pageRemovedBefore = CountMovingBefore(moving, destinationChildren, destination, pageInsertion);
        foreach (ArchiveNode node in moving) {
            node.Parent!.Remove(node);
        }
        int folderPosition = Math.Clamp(folderInsertion - folderRemovedBefore, 0, destination.Children.Count);
        int pagePosition = Math.Clamp(pageInsertion - pageRemovedBefore, 0, destination.Children.Count);

        var movingFolders = moving.Where(node => node.Kind == ArchiveNodeKind.Folder).ToList();
        var movingPages = moving.Where(node => node.Kind == ArchiveNodeKind.Page).ToList();
        if (folderPosition <= pagePosition) {
            foreach (ArchiveNode node in movingFolders) {
                destination.Insert(folderPosition++, node);
            }
            pagePosition = Math.Min(
                pagePosition + movingFolders.Count,
                destination.Children.Count);
            foreach (ArchiveNode node in movingPages) {
                destination.Insert(pagePosition++, node);
            }
        } else {
            foreach (ArchiveNode node in movingPages) {
                destination.Insert(pagePosition++, node);
            }
            folderPosition = Math.Min(
                folderPosition + movingPages.Count,
                destination.Children.Count);
            foreach (ArchiveNode node in movingFolders) {
                destination.Insert(folderPosition++, node);
            }
        }
        foreach (ArchiveNode node in moving) {
            SyncOriginalPaths(node);
        }
        context.Tree.RefreshPageIndices();
    }

    /// <summary>
    /// Removes a folder or page.
    /// </summary>
    public static ArchiveEditResult Remove(
        string archivePath,
        string path,
        bool keepPages = false,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken);
        RemoveCore(context, path, keepPages);
        return SaveContext(context, archivePath, options, cancellationToken);
    }

    internal static void RemoveCore(EditContext context, string path, bool keepPages) {
        ArchiveNode node = context.Tree.FindNode(path)
            ?? throw new InvalidOperationException("The archive node was not found: " + path);
        if (node.Parent == null) {
            throw new InvalidOperationException("The root folder cannot be removed.");
        }
        int pageCount = context.Tree.EnumeratePages().Count();
        if (node is ArchivePage && pageCount <= 1) {
            throw new InvalidOperationException("The archive must contain at least one page.");
        }
        if (node is ArchiveFolder folderToCheck
            && !keepPages
            && context.Tree.EnumeratePages(folderToCheck).Count() == pageCount) {
            throw new InvalidOperationException("The archive must contain at least one page.");
        }

        if (node is ArchivePage page) {
            page.Parent!.Remove(page);
            context.Pages.Remove(page);
        } else if (node is ArchiveFolder folder) {
            if (keepPages) {
                ArchiveFolder parent = folder.Parent!;
                ArchivePage[] pages = context.Tree.EnumeratePages(folder).ToArray();
                foreach (ArchivePage childPage in pages) {
                    childPage.Parent?.Remove(childPage);
                    string name = EnsureUniqueName(parent, childPage.Name);
                    childPage.Name = name;
                    parent.Add(childPage);
                    SyncOriginalPaths(childPage);
                }
            } else {
                foreach (ArchivePage childPage in context.Tree.EnumeratePages(folder).ToArray()) {
                    context.Pages.Remove(childPage);
                }
            }
            folder.Parent!.Remove(folder);
        }
        context.Tree.RefreshPageIndices();
    }

    private static Dictionary<ArchivePage, byte[]> EncodeImportPlan(
        ImportPlan plan,
        ArchiveCreationOptions options,
        string tempDirectory,
        DjVuEncoder encoder,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        var pageMap = new Dictionary<ArchivePage, byte[]>();
        var claimed = new HashSet<ArchivePage>();
        int index = 0;
        int processed = 0;
        foreach (SourceFile file in plan.Files) {
            cancellationToken.ThrowIfCancellationRequested();
            processed++;
            progress?.Report(new ArchiveProgress(
                "encode",
                processed,
                plan.Files.Count,
                Path.GetFileName(file.FullPath)));
            string expected = ArchivePage.NormalizePath(file.RelativePath);
            ArchivePage? page = plan.Tree.EnumeratePages().FirstOrDefault(
                item => !claimed.Contains(item)
                    && string.Equals(item.OriginalPath, expected, StringComparison.Ordinal));
            if (page == null) {
                throw new InvalidOperationException(
                    "The import plan does not contain a page for source: " + file.FullPath);
            }
            claimed.Add(page);

            if (DjVuPageSource.IsDjVu(file.FullPath)) {
                byte[][] rawPages = DjVuPageSource.ReadPages(
                    file.FullPath,
                    encoder,
                    options.EncodeOptions,
                    options.NoReencode,
                    cancellationToken);
                if (rawPages.Length == 0) {
                    throw new InvalidDataException(
                        "The DjVu source contains no pages: " + file.FullPath);
                }
                if (rawPages.Length == 1) {
                    pageMap[page] = rawPages[0];
                } else {
                    ArchivePage[] djvuPages = ExpandPlannedPage(page, rawPages.Length, file);
                    for (int pageIndex = 0; pageIndex < djvuPages.Length; pageIndex++) {
                        pageMap[djvuPages[pageIndex]] = rawPages[pageIndex];
                    }
                }
                continue;
            }

            if (!IsTiff(file.FullPath)) {
                pageMap[page] = ImagePageEncoder.EncodeFile(
                    file.FullPath,
                    encoder,
                    options.EncodeOptions);
                continue;
            }

            string tempPath = Path.Combine(
                tempDirectory,
                "source-" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + ".djvu");
            index++;
            var tiffOptions = new TiffToDjVuOptions {
                EncoderOptions = options.EncoderOptions,
                DpiOverride = options.EncodeOptions.Dpi,
                TempDirectory = tempDirectory,
            };
            var converter = new TiffToDjVuConverter(tiffOptions);
            converter.ConvertFile(file.FullPath, tempPath, options.EncodeOptions);

            int pageCount;
            using (DjVuDocument document = DjVuDocument.Open(tempPath)) {
                pageCount = document.PageCount;
            }
            if (pageCount <= 0) {
                continue;
            }

            byte[] sourceBytes = File.ReadAllBytes(tempPath);
            if (pageCount == 1) {
                pageMap[page] = sourceBytes;
                continue;
            }

            ArchivePage[] expanded = ExpandPlannedPage(page, pageCount, file);
            for (int pageIndex = 0; pageIndex < expanded.Length; pageIndex++) {
                pageMap[expanded[pageIndex]] = encoder.ExtractPage(
                    sourceBytes,
                    pageIndex,
                    options.EncodeOptions);
            }
        }

        plan.Tree.RefreshPageIndices();
        return pageMap;
    }

    private static bool IsTiff(string path) {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".tif", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".tiff", StringComparison.OrdinalIgnoreCase);
    }

    private static ArchivePage[] ExpandPlannedPage(ArchivePage page, int pageCount, SourceFile file) {
        ArchiveFolder parent = page.Parent
            ?? throw new InvalidOperationException("A page must have a parent folder.");
        int index = parent.Children.ToList().IndexOf(page);
        if (index < 0) {
            throw new InvalidOperationException("The page is not in its parent folder.");
        }
        parent.Remove(page);

        string baseName = Path.GetFileNameWithoutExtension(page.Name);
        string extension = Path.GetExtension(page.Name);
        string originalDirectory = Path.GetDirectoryName(page.OriginalPath)?.Replace('\\', '/') ?? "";
        string originalBase = Path.GetFileNameWithoutExtension(page.OriginalPath);
        string originalExtension = Path.GetExtension(page.OriginalPath);

        var expanded = new ArchivePage[pageCount];
        for (int i = 0; i < pageCount; i++) {
            string name;
            string original;
            if (i == 0) {
                name = page.Name;
                original = page.OriginalPath;
            } else {
                int suffix = i + 1;
                while (true) {
                    string suffixText = " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")";
                    string candidateName = baseName + suffixText + extension;
                    string candidateOriginal = string.IsNullOrEmpty(originalDirectory)
                        ? originalBase + suffixText + originalExtension
                        : originalDirectory + "/" + originalBase + suffixText + originalExtension;
                    bool nameUsed = parent.Children.Any(
                        child => string.Equals(child.Name, candidateName, StringComparison.Ordinal));
                    bool originalUsed = parent.Children
                        .OfType<ArchivePage>()
                        .Any(child => string.Equals(
                            ArchivePage.NormalizePath(child.OriginalPath),
                            ArchivePage.NormalizePath(candidateOriginal),
                            StringComparison.Ordinal));
                    if (!nameUsed && !originalUsed) {
                        name = candidateName;
                        original = candidateOriginal;
                        break;
                    }
                    suffix++;
                }
            }
            var item = new ArchivePage(name, original) {
                SourceSize = file.Length,
                SourceModifiedUtc = file.LastWriteTimeUtc,
            };
            parent.Insert(index + i, item);
            expanded[i] = item;
        }
        return expanded;
    }

    private static void CloneNode(
        ArchiveFolder destination,
        ref int index,
        ArchiveNode source,
        IReadOnlyDictionary<ArchivePage, byte[]> sourcePages,
        Dictionary<ArchivePage, byte[]> destinationPages,
        ArchiveMergePolicy policy,
        IDictionary<string, ArchivePage>? importedPageMap) {

        if (source is ArchivePage page) {
            if (!sourcePages.TryGetValue(page, out byte[]? bytes)) {
                throw new InvalidOperationException("Missing encoded page data for: " + page.Path);
            }
            string sourceOriginalPath = ArchivePage.NormalizePath(page.OriginalPath);
            if (policy == ArchiveMergePolicy.Replace) {
                ArchivePage? existingPage = destination.Children
                    .OfType<ArchivePage>()
                    .FirstOrDefault(child => string.Equals(child.Name, page.Name, StringComparison.Ordinal));
                if (existingPage != null) {
                    int position = destination.Children.ToList().IndexOf(existingPage);
                    destinationPages.Remove(existingPage);
                    destination.Remove(existingPage);
                    var replacement = new ArchivePage(page.Name, page.OriginalPath) {
                        SourceSize = page.SourceSize,
                        SourceModifiedUtc = page.SourceModifiedUtc,
                    };
                    destination.Insert(position, replacement);
                    replacement.OriginalPath = replacement.Path;
                    destinationPages[replacement] = bytes;
                    importedPageMap?[sourceOriginalPath] = replacement;
                    if (position >= index) {
                        index = position + 1;
                    }
                    return;
                }
            }
            string name = EnsureUniqueNodeName(destination, page.Name, isPage: true);
            var clone = new ArchivePage(name, page.OriginalPath) {
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
            destination.Insert(index++, clone);
            clone.OriginalPath = clone.Path;
            destinationPages[clone] = bytes;
            importedPageMap?[sourceOriginalPath] = clone;
            return;
        }

        var folder = (ArchiveFolder)source;
        ArchiveFolder? existingFolder = policy == ArchiveMergePolicy.Suffix
            ? null
            : destination.Children
                .OfType<ArchiveFolder>()
                .FirstOrDefault(child => string.Equals(child.Name, folder.Name, StringComparison.Ordinal));
        if (existingFolder != null && policy == ArchiveMergePolicy.Merge) {
            int mergedIndex = existingFolder.Children.Count;
            foreach (ArchiveNode child in folder.Children) {
                CloneNode(
                    existingFolder,
                    ref mergedIndex,
                    child,
                    sourcePages,
                    destinationPages,
                    policy,
                    importedPageMap);
            }
            return;
        }
        if (existingFolder != null && policy == ArchiveMergePolicy.Replace) {
            int position = destination.Children.ToList().IndexOf(existingFolder);
            RemoveDestinationPages(existingFolder, destinationPages);
            destination.Remove(existingFolder);
            var replacementFolder = new ArchiveFolder(folder.Name);
            destination.Insert(position, replacementFolder);
            int replacementIndex = 0;
            foreach (ArchiveNode child in folder.Children) {
                CloneNode(
                    replacementFolder,
                    ref replacementIndex,
                    child,
                    sourcePages,
                    destinationPages,
                    policy,
                    importedPageMap);
            }
            if (position >= index) {
                index = position + 1;
            }
            return;
        }

        string folderName = EnsureUniqueNodeName(destination, folder.Name, isPage: false);
        var folderClone = new ArchiveFolder(folderName);
        destination.Insert(index++, folderClone);
        int childIndex = folderClone.Children.Count;
        foreach (ArchiveNode child in folder.Children) {
            CloneNode(folderClone, ref childIndex, child, sourcePages, destinationPages, policy, importedPageMap);
        }
    }

    private static void RemoveDestinationPages(
        ArchiveFolder folder,
        Dictionary<ArchivePage, byte[]> destinationPages) {

        foreach (ArchiveNode child in folder.Children) {
            if (child is ArchivePage page) {
                destinationPages.Remove(page);
            } else if (child is ArchiveFolder nested) {
                RemoveDestinationPages(nested, destinationPages);
            }
        }
    }

    private static string EnsureUniqueNodeName(ArchiveFolder folder, string name, bool isPage) {
        if (!folder.Children.Any(child => string.Equals(child.Name, name, StringComparison.Ordinal))) {
            return name;
        }
        string baseName = isPage ? Path.GetFileNameWithoutExtension(name) : name;
        string extension = isPage ? Path.GetExtension(name) : "";
        int suffix = 2;
        while (true) {
            string candidate = baseName + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            if (!folder.Children.Any(child => string.Equals(child.Name, candidate, StringComparison.Ordinal))) {
                return candidate;
            }
            suffix++;
        }
    }

    private static void SyncOriginalPaths(ArchiveNode node) {
        if (node is ArchivePage page) {
            page.OriginalPath = page.Path;
            return;
        }
        if (node is ArchiveFolder folder) {
            foreach (ArchiveNode child in folder.Children) {
                SyncOriginalPaths(child);
            }
        }
    }

    internal static EditContext LoadContext(
        string archivePath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        var encoder = new DjVuEncoder(options.EncoderOptions);
        var pages = new Dictionary<ArchivePage, byte[]>();
        if (!info.IsIndirect
            && DjVuShim.IsAvailable
            && DjVuBundledLayout.TryRead(info.Path, info.PageCount, out DjVuBundledLayout? layout)
            && layout != null) {
            return new EditContext(info, encoder, pages, layout, null);
        }
        if (info.IsIndirect
            && DjVuShim.IsAvailable
            && DjVuIndirectLayout.TryRead(info.Path, info.PageCount, out DjVuIndirectLayout? indirectLayout)
            && indirectLayout != null) {
            return new EditContext(info, encoder, pages, null, indirectLayout);
        }
        byte[][]? rawPages = null;
        if (!info.IsIndirect
            && DjVuPageContainer.TryReadPages(info.Path, out byte[][] containerPages)
            && containerPages.Length == info.PageCount) {
            rawPages = containerPages;
        }
        int loaded = 0;
        int total = info.PageCount;
        void LoadPages(string sourcePath) {
            foreach (ArchivePage page in info.Tree.EnumeratePages()) {
                cancellationToken.ThrowIfCancellationRequested();
                if (rawPages != null && page.PageIndex >= 0 && page.PageIndex < rawPages.Length) {
                    pages[page] = rawPages[page.PageIndex];
                } else {
                    pages[page] = encoder.ExtractPage(
                        sourcePath,
                        page.PageIndex,
                        new DjVuEncodeOptions { CancellationToken = cancellationToken });
                }
                loaded++;
                progress?.Report(new ArchiveProgress("read", loaded, total, page.Path));
            }
        }
        if (info.IsIndirect) {
            DocumentAccess.WithReadPath(info.Path, LoadPages);
        } else {
            LoadPages(info.Path);
        }
        return new EditContext(info, encoder, pages, null, null);
    }

    /// <summary>
    /// Merges document metadata into an existing archive while preserving its tree and pages.
    /// </summary>
    public static ArchiveEditResult SetDocumentMetadata(
        string archivePath,
        IReadOnlyDictionary<string, string> metadata,
        bool overwriteExisting = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (metadata == null) {
            throw new ArgumentNullException(nameof(metadata));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, string> item in context.Info.Metadata) {
            if (string.Equals(item.Key, ArchiveManifestSerializer.TreeMetadataKey, StringComparison.Ordinal)
                || string.Equals(item.Key, ArchiveManifestSerializer.PagePathMetadataKey, StringComparison.Ordinal)) {
                continue;
            }
            merged[item.Key] = item.Value;
        }
        foreach (KeyValuePair<string, string> item in metadata) {
            if (string.IsNullOrWhiteSpace(item.Key) || item.Value == null) {
                continue;
            }
            if (!overwriteExisting
                && merged.Any(pair => string.Equals(pair.Key, item.Key, StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(pair.Value))) {
                continue;
            }
            if (overwriteExisting) {
                foreach (string existingKey in merged.Keys
                    .Where(key => string.Equals(key, item.Key, StringComparison.OrdinalIgnoreCase))
                    .ToArray()) {
                    merged.Remove(existingKey);
                }
            }
            merged[item.Key] = item.Value;
        }
        context.Info = context.Info with { Metadata = merged };
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Sets the rotation stored in the INFO chunk of an existing page without re-encoding it.
    /// </summary>
    public static ArchiveEditResult SetPageRotation(
        string archivePath,
        string pagePath,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (string.IsNullOrWhiteSpace(pagePath)) {
            throw new ArgumentException("A page path is required.", nameof(pagePath));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        SetPageRotationCore(context, pagePath!, rotation, cancellationToken);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Sets the rotation stored in the INFO chunk of an existing page without re-encoding it.
    /// </summary>
    public static ArchiveEditResult SetPageRotation(
        string archivePath,
        int pageIndex,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        ArchivePage page = context.Tree.EnumeratePages().ElementAtOrDefault(pageIndex)
            ?? throw new ArgumentOutOfRangeException(nameof(pageIndex));
        SetPageRotationCore(context, page, rotation, existingBytes: null, cancellationToken);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Sets the rotation of several existing pages without re-encoding them.
    /// </summary>
    public static ArchiveEditResult SetPageRotations(
        string archivePath,
        IEnumerable<string> pagePaths,
        DjVuRotation rotation,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (pagePaths == null) {
            throw new ArgumentNullException(nameof(pagePaths));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        foreach (string pagePath in pagePaths) {
            cancellationToken.ThrowIfCancellationRequested();
            SetPageRotationCore(context, pagePath, rotation, cancellationToken);
        }
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Rotates an existing page clockwise or counter-clockwise by 90 degrees without re-encoding it.
    /// </summary>
    public static ArchiveEditResult RotatePage(
        string archivePath,
        string pagePath,
        bool clockwise = true,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (string.IsNullOrWhiteSpace(pagePath)) {
            throw new ArgumentException("A page path is required.", nameof(pagePath));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        ArchivePage page = context.Tree.FindPage(pagePath)
            ?? throw new InvalidOperationException("The page was not found: " + pagePath);
        byte[] bytes = GetEditablePageBytes(context, page, cancellationToken);
        if (!DjVuIff.TryGetRotation(bytes, out DjVuRotation current)) {
            throw new InvalidOperationException("The page does not contain a valid INFO chunk: " + pagePath);
        }
        DjVuRotation next = CombineRotation(
            current,
            clockwise ? DjVuRotation.Rotate270 : DjVuRotation.Rotate90);
        SetPageRotationCore(context, page, next, bytes);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Reads the rotation stored in the INFO chunk of an existing page.
    /// </summary>
    public static DjVuRotation GetPageRotation(
        string archivePath,
        string pagePath,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default) {

        if (string.IsNullOrWhiteSpace(pagePath)) {
            throw new ArgumentException("A page path is required.", nameof(pagePath));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken);
        ArchivePage page = context.Tree.FindPage(pagePath)
            ?? throw new InvalidOperationException("The page was not found: " + pagePath);
        byte[] bytes = GetEditablePageBytes(context, page, cancellationToken);
        if (!DjVuIff.TryGetRotation(bytes, out DjVuRotation rotation)) {
            throw new InvalidOperationException("The page does not contain a valid INFO chunk: " + pagePath);
        }
        return rotation;
    }

    internal static void SetPageRotationCore(
        EditContext context,
        string pagePath,
        DjVuRotation rotation,
        CancellationToken cancellationToken = default) {

        ArchivePage page = context.Tree.FindPage(pagePath)
            ?? throw new InvalidOperationException("The page was not found: " + pagePath);
        byte[] bytes = GetEditablePageBytes(context, page, cancellationToken);
        SetPageRotationCore(context, page, rotation, bytes);
    }

    internal static void SetPageRotationCore(
        EditContext context,
        ArchivePage page,
        DjVuRotation rotation,
        byte[]? existingBytes = null,
        CancellationToken cancellationToken = default) {

        byte[] bytes = existingBytes ?? GetEditablePageBytes(context, page, cancellationToken);
        if (!DjVuIff.TrySetRotation(bytes, rotation, out byte[] updated)) {
            throw new InvalidOperationException("The page does not contain a valid INFO chunk: " + page.Path);
        }
        context.Pages[page] = updated;
    }

    internal static void RotatePageCore(
        EditContext context,
        string pagePath,
        bool clockwise,
        CancellationToken cancellationToken = default) {

        ArchivePage page = context.Tree.FindPage(pagePath)
            ?? throw new InvalidOperationException("The page was not found: " + pagePath);
        byte[] bytes = GetEditablePageBytes(context, page, cancellationToken);
        if (!DjVuIff.TryGetRotation(bytes, out DjVuRotation current)) {
            throw new InvalidOperationException("The page does not contain a valid INFO chunk: " + pagePath);
        }
        DjVuRotation next = CombineRotation(
            current,
            clockwise ? DjVuRotation.Rotate270 : DjVuRotation.Rotate90);
        SetPageRotationCore(context, page, next, bytes);
    }

    internal static byte[] GetEditablePageBytes(
        EditContext context,
        ArchivePage page,
        CancellationToken cancellationToken) {

        if (context.Pages.TryGetValue(page, out byte[]? pending)) {
            return pending;
        }
        if (context.OriginalPageIndices.TryGetValue(page, out int originalIndex)) {
            if (context.Layout != null) {
                using var sourceStream = new FileStream(
                    context.Info.Path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                return context.Layout.ReadStandalonePage(sourceStream, originalIndex);
            }
            if (context.IndirectLayout != null) {
                return context.IndirectLayout.ReadStandalonePage(originalIndex);
            }
            byte[]? extracted = null;
            void Extract(string sourcePath) {
                extracted = context.Encoder.ExtractPage(
                    sourcePath,
                    originalIndex,
                    new DjVuEncodeOptions { CancellationToken = cancellationToken });
            }
            if (context.Info.IsIndirect) {
                DocumentAccess.WithReadPath(context.Info.Path, Extract);
            } else {
                Extract(context.Info.Path);
            }
            if (extracted != null) {
                return extracted;
            }
        }
        throw new InvalidOperationException("Page data is not available for: " + page.Path);
    }

    internal static DjVuRotation CombineRotation(DjVuRotation left, DjVuRotation right) {
        int leftDegrees = RotationDegrees(left);
        int rightDegrees = RotationDegrees(right);
        int total = ((leftDegrees + rightDegrees) % 360 + 360) % 360;
        return total switch {
            90 => DjVuRotation.Rotate90,
            180 => DjVuRotation.Rotate180,
            270 => DjVuRotation.Rotate270,
            _ => DjVuRotation.None,
        };
    }

    private static int RotationDegrees(DjVuRotation rotation) {
        return rotation switch {
            DjVuRotation.Rotate90 => 90,
            DjVuRotation.Rotate180 => 180,
            DjVuRotation.Rotate270 => 270,
            _ => 0,
        };
    }

    /// <summary>
    /// Sets the display title of a page or folder without changing its path or file name.
    /// </summary>
    public static ArchiveEditResult SetNodeTitle(
        string archivePath,
        string nodePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (string.IsNullOrWhiteSpace(nodePath)) {
            throw new ArgumentException("An archive node path is required.", nameof(nodePath));
        }
        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        SetNodeTitleCore(context, nodePath, title);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    /// <summary>
    /// Sets the display title of a page without changing its path or file name.
    /// </summary>
    public static ArchiveEditResult SetPageTitle(
        string archivePath,
        string pagePath,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        return SetNodeTitle(archivePath, pagePath, title, options, cancellationToken, progress);
    }

    /// <summary>
    /// Sets the display title of a page by its zero-based index without changing its path or file name.
    /// </summary>
    public static ArchiveEditResult SetPageTitle(
        string archivePath,
        int pageIndex,
        string? title,
        ArchiveCreationOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        options ??= new ArchiveCreationOptions();
        EditContext context = LoadContext(archivePath, options, cancellationToken, progress);
        ArchiveNode node = context.Tree.EnumeratePages().ElementAtOrDefault(pageIndex)
            ?? throw new ArgumentOutOfRangeException(nameof(pageIndex));
        SetNodeTitleCore(context, node.Path, title);
        return SaveContext(context, archivePath, options, cancellationToken, progress);
    }

    internal static void SetNodeTitleCore(EditContext context, string nodePath, string? title) {
        ArchiveNode node = context.Tree.FindNode(nodePath)
            ?? throw new InvalidOperationException("The archive node was not found: " + nodePath);
        node.Title = string.IsNullOrWhiteSpace(title) ? null : title;
    }

    internal static ArchiveEditResult SaveContext(
        EditContext context,
        string archivePath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        context.Tree.RefreshPageIndices();
        var ordered = context.Tree.EnumeratePages().ToList();
        context.Tree.Validate(ordered.Count, allowEmptyFolders: true);
        ArchiveEditResult? direct = TrySaveDirect(
            context,
            archivePath,
            ordered,
            options,
            cancellationToken,
            progress);
        ArchiveEditResult result;
        if (direct != null) {
            result = direct;
        } else {
            EnsurePagesLoaded(
                context,
                archivePath,
                cancellationToken,
                progress);
            var pages = new List<byte[]>(ordered.Count);
            foreach (ArchivePage page in ordered) {
                cancellationToken.ThrowIfCancellationRequested();
                if (!context.Pages.TryGetValue(page, out byte[]? bytes)) {
                    throw new InvalidOperationException("Missing page data for: " + page.Path);
                }
                pages.Add(bytes);
                progress?.Report(new ArchiveProgress("write", pages.Count, ordered.Count, page.Path));
            }

            byte[] document = pages.Count == 1
                ? pages[0]
                : context.Encoder.EncodeDocument(pages, options.EncodeOptions);
            ArchiveWriteResult writeResult = ArchiveDocumentWriter.Apply(
                document,
                context.Tree,
                context.Encoder,
                options.EncodeOptions,
                context.Info.Metadata,
                options.RequireOutline,
                cancellationToken,
                RemapPreservedBookmarks(context, ordered));
            AtomicFile.WriteAllBytesAllowLocked(archivePath, writeResult.Document);
            result = new ArchiveEditResult(
                Path.GetFullPath(archivePath),
                pages.Count,
                writeResult.Warnings);
        }
        RefreshAfterSave(context, archivePath, ordered, result.Warnings, direct != null);
        return result;
    }

    internal static ArchiveEditResult SaveCopy(
        EditContext context,
        string targetPath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        string fullTarget = Path.GetFullPath(targetPath);
        var protectedPaths = new HashSet<string>(StringComparer.Ordinal);
        protectedPaths.Add(Path.GetFullPath(context.Info.Path));
        if (context.IndirectLayout != null) {
            foreach (DjVuIndirectEntry entry in context.IndirectLayout.AllEntries) {
                protectedPaths.Add(Path.GetFullPath(entry.FilePath));
            }
        } else if (context.Info.IsIndirect) {
            foreach (string dependency in DocumentAccess.GetIndirectDependencyPaths(context.Info.Path)) {
                protectedPaths.Add(Path.GetFullPath(dependency));
            }
        }
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        foreach (string protectedPath in protectedPaths) {
            if (string.Equals(protectedPath, fullTarget, pathComparison)) {
                throw new InvalidOperationException(
                    "The copy target matches a source archive component: " + fullTarget);
            }
        }
        if (File.Exists(fullTarget) && !options.AllowOverwrite) {
            throw new IOException("The target file already exists: " + fullTarget);
        }
        context.Tree.RefreshPageIndices();
        var ordered = context.Tree.EnumeratePages().ToList();
        context.Tree.Validate(ordered.Count, allowEmptyFolders: true);
        var pages = new List<byte[]>(ordered.Count);
        MemoryStream? sourceStream = null;
        try {
            if (context.Layout != null) {
                byte[] bundledSnapshot = File.ReadAllBytes(context.Info.Path);
                sourceStream = new MemoryStream(bundledSnapshot, writable: false);
            }
            int loaded = 0;
            foreach (ArchivePage page in ordered) {
                cancellationToken.ThrowIfCancellationRequested();
                byte[]? standalone;
                if (context.Pages.TryGetValue(page, out byte[]? pending)) {
                    standalone = pending;
                } else if (context.Layout != null
                    && context.OriginalPageIndices.TryGetValue(page, out int originalIndex)) {
                    standalone = context.Layout.ReadStandalonePage(sourceStream!, originalIndex);
                } else if (context.IndirectLayout != null
                    && context.OriginalPageIndices.TryGetValue(page, out int indirectIndex)) {
                    standalone = context.IndirectLayout.ReadStandalonePage(indirectIndex);
                } else if (context.OriginalPageIndices.TryGetValue(page, out int fallbackIndex)) {
                    standalone = context.Encoder.ExtractPage(
                        context.Info.Path,
                        fallbackIndex,
                        new DjVuEncodeOptions { CancellationToken = cancellationToken });
                } else {
                    throw new InvalidOperationException("Missing page data for: " + page.Path);
                }
                if (DjVuIff.ContainsInclude(standalone)) {
                    Func<string, byte[]?> resolver = context.IndirectLayout != null
                        ? context.IndirectLayout.ResolveComponent
                        : _ => null;
                    if (!DjVuIff.TryMaterializePage(standalone, resolver, out byte[] materialized)) {
                        throw new InvalidDataException(
                            "A page dependency could not be resolved for: " + page.Path);
                    }
                    standalone = materialized;
                }
                pages.Add(standalone);
                loaded++;
                progress?.Report(new ArchiveProgress("read", loaded, ordered.Count, page.Path));
            }
        } finally {
            sourceStream?.Dispose();
        }
        byte[] document = pages.Count == 1
            ? pages[0]
            : context.Encoder.EncodeDocument(pages, options.EncodeOptions);
        ArchiveWriteResult writeResult = ArchiveDocumentWriter.Apply(
            document,
            context.Tree,
            context.Encoder,
            options.EncodeOptions,
            context.Info.Metadata,
            options.RequireOutline,
            cancellationToken,
            RemapPreservedBookmarks(context, ordered));
        string? directory = Path.GetDirectoryName(fullTarget);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        AtomicFile.WriteAllBytesAllowLocked(fullTarget, writeResult.Document);
        progress?.Report(new ArchiveProgress("write", pages.Count, pages.Count, Path.GetFileName(fullTarget)));
        return new ArchiveEditResult(fullTarget, pages.Count, writeResult.Warnings);
    }

    private static void RefreshAfterSave(
        EditContext context,
        string archivePath,
        IReadOnlyList<ArchivePage> ordered,
        IReadOnlyList<string> warnings,
        bool directPath) {

        IReadOnlyList<DjVuBookmark>? preserved = context.Info.ExternalBookmarks == null
            ? null
            : RemapPreservedBookmarks(context, ordered);
        IReadOnlyList<DjVuBookmark>? originalBookmarks;
        try {
            originalBookmarks = ArchiveOutlineBuilder.Build(context.Tree, preserved);
        } catch (Exception exception) when (
            exception is DjVuException
            || exception is ArgumentException
            || exception is InvalidOperationException) {
            originalBookmarks = context.Info.OriginalBookmarks;
        }
        if (directPath && context.PendingMetadata != null) {
            foreach (KeyValuePair<ArchivePage, Dictionary<string, string>> item
                in context.PendingMetadata) {
                context.MetadataCache[item.Key] = item.Value;
            }
        } else if (!directPath) {
            context.MetadataCache.Clear();
        }
        bool savedAsIndirect = directPath && context.IndirectLayout != null;
        context.PendingMetadata = null;
        context.Pages.Clear();
        var currentPages = context.Tree.EnumeratePages().ToList();
        context.OriginalPages = currentPages;
        context.OriginalPageIndices.Clear();
        foreach (ArchivePage page in currentPages) {
            context.OriginalPageIndices[page] = page.PageIndex;
        }
        context.Layout = null;
        context.IndirectLayout = null;
        bool fileIsIndirect;
        try {
            fileIsIndirect = DocumentAccess.IsIndirectDocument(archivePath);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            fileIsIndirect = savedAsIndirect;
        }
        int pageCount = currentPages.Count;
        if (DjVuShim.IsAvailable) {
            if (fileIsIndirect) {
                if (DjVuIndirectLayout.TryRead(archivePath, pageCount, out DjVuIndirectLayout? indirect)) {
                    context.IndirectLayout = indirect;
                }
            } else if (DjVuBundledLayout.TryRead(archivePath, pageCount, out DjVuBundledLayout? bundled)) {
                context.Layout = bundled;
            }
        }
        bool isIndirect = context.IndirectLayout != null
            || (context.Layout == null && fileIsIndirect);
        IReadOnlyList<string>? indirectIds = context.IndirectLayout?.Entries
            .Select(entry => entry.Name)
            .ToArray();
        context.Info = context.Info with {
            PageCount = pageCount,
            Tree = context.Tree,
            HasManifest = true,
            IsIndirect = isIndirect,
            ExternalBookmarks = preserved ?? context.Info.ExternalBookmarks,
            Warnings = warnings,
            IndirectPageIds = isIndirect ? indirectIds : null,
            OriginalBookmarks = originalBookmarks,
        };
    }

    private static ArchiveEditResult? TrySaveDirect(
        EditContext context,
        string archivePath,
        IReadOnlyList<ArchivePage> ordered,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        DjVuBundledLayout? layout = context.Layout;
        DjVuIndirectLayout? indirectLayout = context.IndirectLayout;
        if ((layout == null && indirectLayout == null) || ordered.Count == 0) {
            return null;
        }
        foreach (ArchivePage page in ordered) {
            if (!context.Pages.ContainsKey(page)
                && !context.OriginalPageIndices.ContainsKey(page)) {
                return null;
            }
        }
        byte[]? bundledSnapshot = null;
        if (layout != null) {
            bundledSnapshot = File.ReadAllBytes(archivePath);
            if (!DjVuBundledLayout.TryRead(bundledSnapshot, layout.PageCount, out DjVuBundledLayout? freshLayout)
                || freshLayout == null
                || !layout.HasSamePageRanges(freshLayout)) {
                throw new IOException("The archive was modified on disk during editing: " + archivePath);
            }
            layout = freshLayout;
        }
        if (indirectLayout != null) {
            if (!DjVuIndirectLayout.TryRead(archivePath, indirectLayout.PageCount, out DjVuIndirectLayout? freshLayout)
                || freshLayout == null
                || !HasSameIndirectLayout(indirectLayout, freshLayout)) {
                throw new IOException("The archive was modified on disk during editing: " + archivePath);
            }
            indirectLayout = freshLayout;
        }
        int sourcePageCount = layout != null ? layout.PageCount : indirectLayout!.PageCount;
        if (!TryBuildMetadataPlan(
            context,
            archivePath,
            ordered,
            sourcePageCount,
            bundledSnapshot,
            cancellationToken,
            out List<Dictionary<string, string>> desired,
            out HashSet<int> changed)) {
            return null;
        }
        if (indirectLayout != null) {
            return TrySaveIndirect(
                context,
                indirectLayout,
                archivePath,
                ordered,
                desired,
                changed,
                options,
                cancellationToken,
                progress);
        }

        var outputs = new DjVuOutputPage?[ordered.Count];
        using (var sourceStream = new MemoryStream(bundledSnapshot!, writable: false)) {
            for (int i = 0; i < ordered.Count; i++) {
                cancellationToken.ThrowIfCancellationRequested();
                ArchivePage page = ordered[i];
                byte[]? standalone = null;
                if (context.Pages.TryGetValue(page, out byte[]? newBytes)) {
                    standalone = changed.Contains(i)
                        ? context.Encoder.SetMetadata(newBytes, desired[i], options.EncodeOptions)
                        : newBytes;
                } else {
                    int originalIndex = context.OriginalPageIndices[page];
                    if (changed.Contains(i)) {
                        byte[] raw = layout!.ReadStandalonePage(sourceStream, originalIndex);
                        standalone = context.Encoder.SetMetadata(raw, desired[i], options.EncodeOptions);
                    } else {
                        outputs[i] = DjVuOutputPage.FromSource(layout!.GetPageRange(originalIndex));
                        continue;
                    }
                }
                if (!DjVuOutputPage.TryFromStandalone(standalone, out DjVuOutputPage? output)
                    || output == null) {
                    return null;
                }
                outputs[i] = output;
            }
        }
        var outputPages = new DjVuOutputPage[ordered.Count];
        for (int i = 0; i < outputs.Length; i++) {
            if (outputs[i] == null) {
                return null;
            }
            outputPages[i] = outputs[i]!;
        }

        var warnings = new List<string>();
        byte[]? navmData = TryBuildOutlineData(
            context,
            ordered,
            layout!.NavmData,
            options.RequireOutline,
            warnings);

        bool preserveDirectory = HasOriginalPageOrder(context, ordered);
        DjVuBundledPlan? plan = null;
        bool planned = preserveDirectory
            ? DjVuBundledPlan.TryCreatePreservingDirectory(
                outputPages,
                layout!.DirmData,
                navmData,
                out plan)
            : DjVuBundledPlan.TryCreate(outputPages, navmData, out plan);
        if ((!planned || plan == null) && preserveDirectory) {
            planned = DjVuBundledPlan.TryCreate(outputPages, navmData, out plan);
        }
        if (!planned || plan == null) {
            return null;
        }
        AtomicFile.WriteAllowLocked(archivePath, destination => {
            using var sourceStream = new MemoryStream(bundledSnapshot!, writable: false);
            DjVuBundledWriter.Write(
                destination,
                sourceStream,
                plan,
                index => progress?.Report(new ArchiveProgress(
                    "write",
                    index + 1,
                    ordered.Count,
                    ordered[index].Path)),
                cancellationToken);
        });
        return new ArchiveEditResult(
            Path.GetFullPath(archivePath),
            ordered.Count,
            warnings);
    }

    private static bool TryBuildMetadataPlan(
        EditContext context,
        string archivePath,
        IReadOnlyList<ArchivePage> ordered,
        int sourcePageCount,
        byte[]? sourceBytes,
        CancellationToken cancellationToken,
        out List<Dictionary<string, string>> desired,
        out HashSet<int> changed) {

        desired = new List<Dictionary<string, string>>();
        changed = new HashSet<int>();
        var pending = new Dictionary<ArchivePage, Dictionary<string, string>>();
        var existingMetadata = new List<Dictionary<string, string>>(ordered.Count);
        DjVuDocument? source = null;
        MemoryStream? sourceStream = null;
        try {
            foreach (ArchivePage page in ordered) {
                cancellationToken.ThrowIfCancellationRequested();
                if (context.MetadataCache.TryGetValue(page, out Dictionary<string, string>? cached)) {
                    existingMetadata.Add(cached);
                    continue;
                }
                if (context.Pages.TryGetValue(page, out byte[]? newBytes)) {
                    using var pageStream = new MemoryStream(newBytes, writable: false);
                    using DjVuDocument pageDocument = DjVuDocument.Open(pageStream);
                    existingMetadata.Add(new Dictionary<string, string>(
                        pageDocument.GetPageMetadata(0),
                        StringComparer.Ordinal));
                } else {
                    if (sourceBytes != null) {
                        sourceStream ??= new MemoryStream(sourceBytes, writable: false);
                        source ??= DjVuDocument.Open(sourceStream);
                    } else {
                        source ??= DocumentAccess.Open(archivePath);
                    }
                    if (source.PageCount != sourcePageCount) {
                        return false;
                    }
                    int originalIndex = context.OriginalPageIndices[page];
                    existingMetadata.Add(new Dictionary<string, string>(
                        source.GetPageMetadata(originalIndex),
                        StringComparer.Ordinal));
                }
            }
        } finally {
            source?.Dispose();
            sourceStream?.Dispose();
        }
        string manifest = ArchiveManifestSerializer.Serialize(context.Tree);
        for (int i = 0; i < ordered.Count; i++) {
            Dictionary<string, string> values = ArchiveDocumentWriter.CreateDesiredMetadata(
                ordered[i],
                i,
                existingMetadata[i],
                context.Info.Metadata,
                manifest);
            desired.Add(values);
            pending[ordered[i]] = values;
            if (!ArchiveDocumentWriter.MetadataEquals(existingMetadata[i], values)) {
                changed.Add(i);
            }
        }
        context.PendingMetadata = pending;
        return true;
    }

    private static byte[]? TryBuildOutlineData(
        EditContext context,
        IReadOnlyList<ArchivePage> ordered,
        byte[]? fallbackNavm,
        bool requireOutline,
        List<string> warnings,
        IReadOnlyDictionary<string, string>? targetNameMap = null) {

        try {
            IReadOnlyList<DjVuBookmark> bookmarks = ArchiveOutlineBuilder.Build(
                context.Tree,
                RemapPreservedBookmarks(context, ordered));
            if (targetNameMap != null && targetNameMap.Count != 0) {
                bookmarks = RemapBookmarkTargetNames(bookmarks, targetNameMap);
            }
            if (!DjVuShim.TryEncodeOutline(bookmarks, out byte[] encoded, out string? error)) {
                throw new DjVuException(error ?? "The document outline could not be encoded.");
            }
            return encoded;
        } catch (Exception exception) when (
            exception is DjVuException
            || exception is ArgumentException
            || exception is InvalidOperationException) {
            if (requireOutline) {
                throw;
            }
            warnings.Add("The document outline could not be written: " + exception.Message);
            return fallbackNavm;
        }
    }

    private static ArchiveEditResult? TrySaveIndirect(
        EditContext context,
        DjVuIndirectLayout layout,
        string archivePath,
        IReadOnlyList<ArchivePage> ordered,
        IReadOnlyList<Dictionary<string, string>> desired,
        HashSet<int> changed,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        var pages = new List<byte[]>(ordered.Count);
        var changedIndices = new List<int>();
        for (int i = 0; i < ordered.Count; i++) {
            cancellationToken.ThrowIfCancellationRequested();
            ArchivePage page = ordered[i];
            if (context.Pages.TryGetValue(page, out byte[]? newBytes)) {
                byte[] standalone = changed.Contains(i)
                    ? context.Encoder.SetMetadata(newBytes, desired[i], options.EncodeOptions)
                    : newBytes;
                if (!IsValidStandalonePage(standalone)) {
                    return null;
                }
                pages.Add(standalone);
                changedIndices.Add(i);
                continue;
            }
            int originalIndex = context.OriginalPageIndices[page];
            byte[] raw = layout.ReadStandalonePage(originalIndex);
            byte[] pageBytes = changed.Contains(i)
                ? context.Encoder.SetMetadata(raw, desired[i], options.EncodeOptions)
                : raw;
            if (!IsValidStandalonePage(pageBytes)) {
                return null;
            }
            pages.Add(pageBytes);
            if (changed.Contains(i)) {
                changedIndices.Add(i);
            }
        }
        var warnings = new List<string>();
        string[] oldNames = layout.Entries.Select(entry => entry.Name).ToArray();
        Action<int>? pageWritten = progress == null
            ? null
            : index => progress.Report(new ArchiveProgress(
                "write",
                index + 1,
                ordered.Count,
                ordered[index].Path));
        bool preserveStructure = HasOriginalPageOrder(context, ordered)
            && ordered.Count == layout.PageCount;
        bool written = preserveStructure
            && DjVuIndirectUpdater.TryWritePreservingStructure(
                layout,
                pages,
                changedIndices,
                newNames => TryBuildOutlineData(
                    context,
                    ordered,
                    layout.NavmData,
                    options.RequireOutline,
                    warnings,
                    targetNameMap: null),
                cancellationToken,
                pageWritten);
        if (!written && !DjVuIndirectUpdater.TryWriteFresh(
            layout,
            pages,
            newNames => TryBuildOutlineData(
                context,
                ordered,
                layout.NavmData,
                options.RequireOutline,
                warnings,
                BuildTargetNameMap(oldNames, newNames)),
            cancellationToken,
            pageWritten)) {
            return null;
        }
        return new ArchiveEditResult(
            Path.GetFullPath(archivePath),
            ordered.Count,
            warnings);
    }

    private static bool IsValidStandalonePage(byte[] bytes) {
        return DjVuIndirectLayout.TryValidateStandalonePage(bytes, out _);
    }

    private static bool HasSameIndirectLayout(DjVuIndirectLayout left, DjVuIndirectLayout right) {
        if (!string.Equals(left.MainPath, right.MainPath, StringComparison.Ordinal)
            || !left.DirmData.AsSpan().SequenceEqual(right.DirmData)
            || !left.MainBytes.AsSpan().SequenceEqual(right.MainBytes)) {
            return false;
        }
        if (left.AllEntries.Count != right.AllEntries.Count) {
            return false;
        }
        for (int i = 0; i < left.AllEntries.Count; i++) {
            DjVuIndirectEntry first = left.AllEntries[i];
            DjVuIndirectEntry second = right.AllEntries[i];
            if (!string.Equals(first.Name, second.Name, StringComparison.Ordinal)
                || first.Type != second.Type
                || first.StoredSize != second.StoredSize
                || first.ActualSize != second.ActualSize) {
                return false;
            }
        }
        if ((left.NavmData == null) != (right.NavmData == null)) {
            return false;
        }
        if (left.NavmData != null
            && !left.NavmData.AsSpan().SequenceEqual(right.NavmData!.AsSpan())) {
            return false;
        }
        if (left.Entries.Count != right.Entries.Count) {
            return false;
        }
        StringComparison pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        for (int i = 0; i < left.Entries.Count; i++) {
            DjVuIndirectEntry first = left.Entries[i];
            DjVuIndirectEntry second = right.Entries[i];
            if (!string.Equals(first.Name, second.Name, StringComparison.Ordinal)
                || !string.Equals(first.FilePath, second.FilePath, pathComparison)
                || first.StoredSize != second.StoredSize
                || first.ActualSize != second.ActualSize) {
                return false;
            }
        }
        return true;
    }

    private static bool HasOriginalPageOrder(
        EditContext context,
        IReadOnlyList<ArchivePage> ordered) {

        if (context.OriginalPageIndices.Count != ordered.Count) {
            return false;
        }
        for (int i = 0; i < ordered.Count; i++) {
            if (!context.OriginalPageIndices.TryGetValue(ordered[i], out int originalIndex)
                || originalIndex != i) {
                return false;
            }
        }
        return true;
    }

    private static IReadOnlyDictionary<string, string>? BuildTargetNameMap(
        IReadOnlyList<string> oldNames,
        IReadOnlyList<string> newNames) {

        var mapping = new Dictionary<string, string>(StringComparer.Ordinal);
        int count = Math.Min(oldNames.Count, newNames.Count);
        for (int i = 0; i < count; i++) {
            if (string.IsNullOrEmpty(oldNames[i])
                || string.IsNullOrEmpty(newNames[i])
                || string.Equals(oldNames[i], newNames[i], StringComparison.Ordinal)) {
                continue;
            }
            mapping[oldNames[i]] = newNames[i];
        }
        return mapping.Count == 0 ? null : mapping;
    }

    private static IReadOnlyList<DjVuBookmark> RemapBookmarkTargetNames(
        IReadOnlyList<DjVuBookmark> bookmarks,
        IReadOnlyDictionary<string, string> mapping) {

        var result = new List<DjVuBookmark>(bookmarks.Count);
        foreach (DjVuBookmark bookmark in bookmarks) {
            IReadOnlyList<DjVuBookmark> children = RemapBookmarkTargetNames(bookmark.Children, mapping);
            string target = bookmark.Target ?? "";
            string updated = target;
            if (target.Length > 1 && target[0] == '#') {
                int fragment = target.IndexOf('#', 1);
                string id = fragment < 0
                    ? target.Substring(1)
                    : target.Substring(1, fragment - 1);
                if (mapping.TryGetValue(id, out string? mapped)) {
                    updated = "#" + mapped + (fragment < 0 ? "" : target.Substring(fragment));
                }
            }
            result.Add(new DjVuBookmark(bookmark.Title, updated, children));
        }
        return result;
    }

    private static void EnsurePagesLoaded(
        EditContext context,
        string archivePath,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress) {

        var missing = context.OriginalPages
            .Where(page => !context.Pages.ContainsKey(page))
            .ToList();
        if (missing.Count == 0) {
            return;
        }
        if (context.Layout != null) {
            using var sourceStream = new FileStream(
                archivePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            int loaded = 0;
            foreach (ArchivePage page in missing) {
                cancellationToken.ThrowIfCancellationRequested();
                int originalIndex = context.OriginalPageIndices[page];
                context.Pages[page] = context.Layout.ReadStandalonePage(sourceStream, originalIndex);
                loaded++;
                progress?.Report(new ArchiveProgress("read", loaded, missing.Count, page.Path));
            }
            return;
        }
        if (context.IndirectLayout != null) {
            int loaded = 0;
            foreach (ArchivePage page in missing) {
                cancellationToken.ThrowIfCancellationRequested();
                int originalIndex = context.OriginalPageIndices[page];
                context.Pages[page] = context.IndirectLayout.ReadStandalonePage(originalIndex);
                loaded++;
                progress?.Report(new ArchiveProgress("read", loaded, missing.Count, page.Path));
            }
            return;
        }
        int count = 0;
        void LoadMissingPages(string sourcePath) {
            foreach (ArchivePage page in missing) {
                cancellationToken.ThrowIfCancellationRequested();
                context.Pages[page] = context.Encoder.ExtractPage(
                    sourcePath,
                    context.OriginalPageIndices[page],
                    new DjVuEncodeOptions { CancellationToken = cancellationToken });
                count++;
                progress?.Report(new ArchiveProgress("read", count, missing.Count, page.Path));
            }
        }
        if (context.Info.IsIndirect) {
            DocumentAccess.WithReadPath(context.Info.Path, LoadMissingPages);
        } else {
            LoadMissingPages(context.Info.Path);
        }
    }

    private static IReadOnlyList<DjVuBookmark>? RemapPreservedBookmarks(
        EditContext context,
        IReadOnlyList<ArchivePage> ordered) {

        if (context.Info.ExternalBookmarks == null) {
            return null;
        }
        var newIndices = new Dictionary<ArchivePage, int>(ordered.Count);
        for (int i = 0; i < ordered.Count; i++) {
            newIndices[ordered[i]] = i;
        }
        var pageMap = new Dictionary<int, int>(context.OriginalPages.Count);
        for (int i = 0; i < context.OriginalPages.Count; i++) {
            if (newIndices.TryGetValue(context.OriginalPages[i], out int newIndex)) {
                pageMap[i + 1] = newIndex + 1;
            }
        }
        IReadOnlyDictionary<string, int>? targetMap = ArchiveBookmarkMapper.CreateTargetPageMap(context.Info);
        if (targetMap == null
            && context.Layout != null
            && DjVuShim.TryDecodeDirm(context.Layout.DirmData, out IReadOnlyList<DjVuDirmEntry> entries, out _)) {
            var bundledNames = new Dictionary<string, int>(StringComparer.Ordinal);
            int pageNumber = 0;
            foreach (DjVuDirmEntry entry in entries) {
                if (entry.Type != 1) {
                    continue;
                }
                pageNumber++;
                if (!string.IsNullOrWhiteSpace(entry.Name)) {
                    bundledNames[entry.Name] = pageNumber;
                }
            }
            if (bundledNames.Count != 0) {
                targetMap = bundledNames;
            }
        }
        return ArchiveBookmarkMapper.RemapBookmarks(
            context.Info.ExternalBookmarks,
            pageMap,
            targetMap);
    }

    private static int GetFolderInsertionIndex(ArchiveFolder folder) {
        return GetFolderInsertionIndex(folder.Children);
    }

    private static int GetFolderInsertionIndex(IReadOnlyList<ArchiveNode> children) {
        int index = 0;
        while (index < children.Count && children[index].Kind == ArchiveNodeKind.Folder) {
            index++;
        }
        return index;
    }

    private static int CountMovingBefore(
        List<ArchiveNode> moving,
        List<ArchiveNode> destinationChildren,
        ArchiveFolder destination,
        int position) {

        int count = 0;
        foreach (ArchiveNode node in moving) {
            if (ReferenceEquals(node.Parent, destination)) {
                int index = destinationChildren.IndexOf(node);
                if (index >= 0 && index < position) {
                    count++;
                }
            }
        }
        return count;
    }

    private static List<ArchiveNode> OrderNodes(ArchiveFolder folder, HashSet<ArchiveNode> selected) {
        var result = new List<ArchiveNode>();
        CollectOrderedNodes(folder, selected, result);
        return result;
    }

    private static void CollectOrderedNodes(
        ArchiveFolder folder,
        HashSet<ArchiveNode> selected,
        List<ArchiveNode> result) {

        foreach (ArchiveNode child in folder.Children) {
            if (selected.Contains(child)) {
                result.Add(child);
            }
            if (child is ArchiveFolder childFolder) {
                CollectOrderedNodes(childFolder, selected, result);
            }
        }
    }

    private static bool IsDescendant(ArchiveFolder candidate, ArchiveNode node) {
        if (ReferenceEquals(candidate, node)) {
            return true;
        }
        ArchiveNode? current = candidate;
        while (current != null) {
            if (ReferenceEquals(current, node)) {
                return true;
            }
            current = current.Parent;
        }
        return false;
    }

    private static string EnsureUniqueName(ArchiveFolder folder, string name) {
        if (!folder.Children.Any(child => string.Equals(child.Name, name, StringComparison.Ordinal))) {
            return name;
        }
        string baseName = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        int suffix = 2;
        while (true) {
            string candidate = baseName + " (" + suffix.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            if (!folder.Children.Any(child => string.Equals(child.Name, candidate, StringComparison.Ordinal))) {
                return candidate;
            }
            suffix++;
        }
    }

    private static string AddSuffix(string name, int index) {
        string baseName = Path.GetFileNameWithoutExtension(name);
        string extension = Path.GetExtension(name);
        return baseName + " (" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
    }

    private static void DeleteDirectory(string directory) {
        try {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        } catch (IOException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    internal sealed class EditContext {

        public EditContext(
            ArchiveInfo info,
            DjVuEncoder encoder,
            Dictionary<ArchivePage, byte[]> pages,
            DjVuBundledLayout? layout,
            DjVuIndirectLayout? indirectLayout) {

            this.Info = info;
            this.Encoder = encoder;
            this.Pages = pages;
            this.Layout = layout;
            this.IndirectLayout = indirectLayout;
            this.OriginalPages = info.Tree.EnumeratePages().ToList();
            this.OriginalPageIndices = new Dictionary<ArchivePage, int>(this.OriginalPages.Count);
            foreach (ArchivePage page in this.OriginalPages) {
                this.OriginalPageIndices[page] = page.PageIndex;
            }
        }

        public ArchiveInfo Info { get; set; }

        public ArchiveTree Tree => this.Info.Tree;

        public DjVuEncoder Encoder { get; }

        public Dictionary<ArchivePage, byte[]> Pages { get; }

        public DjVuBundledLayout? Layout { get; set; }

        public DjVuIndirectLayout? IndirectLayout { get; set; }

        public IReadOnlyList<ArchivePage> OriginalPages { get; set; }

        public Dictionary<ArchivePage, int> OriginalPageIndices { get; set; }

        public Dictionary<ArchivePage, Dictionary<string, string>> MetadataCache { get; } = new();

        public Dictionary<ArchivePage, Dictionary<string, string>>? PendingMetadata { get; set; }
    }
}
