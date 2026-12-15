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
        EditContext context = Load(archivePath, options, cancellationToken, progress);

        ArchiveFolder parent;
        int insertionIndex;
        if (!string.IsNullOrWhiteSpace(beforePagePath) || !string.IsNullOrWhiteSpace(afterPagePath)) {
            string path = !string.IsNullOrWhiteSpace(beforePagePath) ? beforePagePath! : afterPagePath!;
            ArchivePage page = context.Tree.FindPage(path)
                ?? throw new InvalidOperationException("The target page was not found: " + path);
            parent = page.Parent ?? throw new InvalidOperationException("The target page has no parent folder.");
            insertionIndex = parent.Children.ToList().IndexOf(page);
            if (!string.IsNullOrWhiteSpace(afterPagePath)) {
                insertionIndex++;
            }
        } else {
            parent = string.IsNullOrWhiteSpace(folderPath)
                ? context.Tree.Root
                : context.Tree.FindFolder(folderPath!)
                    ?? throw new InvalidOperationException("The target folder was not found: " + folderPath);
            insertionIndex = parent.Children.Count;
        }

        var request = new ImportRequest {
            IncludeRootFolder = false,
            PreserveHierarchy = true,
            Recursive = true,
        };
        foreach (string source in sources) {
            request.Sources.Add(source);
        }

        ImportPlan importPlan = ImportPlanner.Create(request);
        string tempDirectory = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-edit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDirectory);
        try {
            var encoder = new DjVuEncoder(options.EncoderOptions);
            Dictionary<ArchivePage, byte[]> importedPages = EncodeImportPlan(
                importPlan,
                options,
                tempDirectory,
                encoder,
                cancellationToken);
            int targetIndex = insertionIndex;
            foreach (ArchiveNode child in importPlan.Tree.Root.Children) {
                CloneNode(parent, ref targetIndex, child, importedPages, context.Pages);
            }
        } finally {
            DeleteDirectory(tempDirectory);
        }
        return Save(context, archivePath, options, cancellationToken, progress);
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
        EditContext context = Load(archivePath, options, cancellationToken);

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
        return Save(context, archivePath, options, cancellationToken);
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
        EditContext context = Load(archivePath, options, cancellationToken);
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
        return Save(context, archivePath, options, cancellationToken);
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
        EditContext context = Load(archivePath, options, cancellationToken);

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

        int position = destinationChildren.Count;
        string? anchorPath = !string.IsNullOrWhiteSpace(beforePath) ? beforePath : afterPath;
        if (!string.IsNullOrWhiteSpace(anchorPath)) {
            ArchiveNode anchor = context.Tree.FindNode(anchorPath!)
                ?? throw new InvalidOperationException("The anchor node was not found: " + anchorPath);
            if (!ReferenceEquals(anchor.Parent, destination)) {
                throw new InvalidOperationException("The anchor node is not in the destination folder.");
            }
            if (movingSet.Contains(anchor)) {
                if (moving.Count == 1 && ReferenceEquals(moving[0], anchor)) {
                    return Save(context, archivePath, options, cancellationToken);
                }
                throw new InvalidOperationException("The anchor node cannot be moved.");
            }
            position = destinationChildren.IndexOf(anchor);
            if (!string.IsNullOrWhiteSpace(afterPath)) {
                position++;
            }
        }

        int removedBefore = moving.Count(
            node => ReferenceEquals(node.Parent, destination)
                && destinationChildren.IndexOf(node) < position);
        foreach (ArchiveNode node in moving) {
            node.Parent!.Remove(node);
        }
        position -= removedBefore;
        if (position < 0 || position > destination.Children.Count) {
            position = destination.Children.Count;
        }
        foreach (ArchiveNode node in moving) {
            destination.Insert(position++, node);
            SyncOriginalPaths(node);
        }
        return Save(context, archivePath, options, cancellationToken);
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
        EditContext context = Load(archivePath, options, cancellationToken);
        ArchiveNode node = context.Tree.FindNode(path)
            ?? throw new InvalidOperationException("The archive node was not found: " + path);
        if (node.Parent == null) {
            throw new InvalidOperationException("The root folder cannot be removed.");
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

        if (context.Pages.Count == 0) {
            throw new InvalidOperationException("The archive must contain at least one page.");
        }
        return Save(context, archivePath, options, cancellationToken);
    }

    private static Dictionary<ArchivePage, byte[]> EncodeImportPlan(
        ImportPlan plan,
        ArchiveCreationOptions options,
        string tempDirectory,
        DjVuEncoder encoder,
        CancellationToken cancellationToken) {

        var pageMap = new Dictionary<ArchivePage, byte[]>();
        var claimed = new HashSet<ArchivePage>();
        int index = 0;
        foreach (SourceFile file in plan.Files) {
            cancellationToken.ThrowIfCancellationRequested();
            string expected = ArchivePage.NormalizePath(file.RelativePath);
            ArchivePage? page = plan.Tree.EnumeratePages().FirstOrDefault(
                item => !claimed.Contains(item)
                    && string.Equals(item.OriginalPath, expected, StringComparison.Ordinal));
            if (page == null) {
                throw new InvalidOperationException(
                    "The import plan does not contain a page for source: " + file.FullPath);
            }
            claimed.Add(page);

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
            string name = i == 0
                ? page.Name
                : baseName + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + extension;
            string original = i == 0
                ? page.OriginalPath
                : (string.IsNullOrEmpty(originalDirectory)
                    ? originalBase + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + originalExtension
                    : originalDirectory + "/" + originalBase + " (" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" + originalExtension);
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
        Dictionary<ArchivePage, byte[]> destinationPages) {

        if (source is ArchivePage page) {
            string name = EnsureUniqueNodeName(destination, page.Name, isPage: true);
            var clone = new ArchivePage(name, page.OriginalPath) {
                SourceSize = page.SourceSize,
                SourceModifiedUtc = page.SourceModifiedUtc,
            };
            destination.Insert(index++, clone);
            clone.OriginalPath = clone.Path;
            if (!sourcePages.TryGetValue(page, out byte[]? bytes)) {
                throw new InvalidOperationException("Missing encoded page data for: " + page.Path);
            }
            destinationPages[clone] = bytes;
            return;
        }

        var folder = (ArchiveFolder)source;
        string folderName = EnsureUniqueNodeName(destination, folder.Name, isPage: false);
        var folderClone = new ArchiveFolder(folderName);
        destination.Insert(index++, folderClone);
        int childIndex = folderClone.Children.Count;
        foreach (ArchiveNode child in folder.Children) {
            CloneNode(folderClone, ref childIndex, child, sourcePages, destinationPages);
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

    private static EditContext Load(
        string archivePath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        if (info.IsIndirect) {
            throw new NotSupportedException(
                "Editing indirect DjVu documents is not supported in this milestone.");
        }

        var encoder = new DjVuEncoder(options.EncoderOptions);
        var pages = new Dictionary<ArchivePage, byte[]>();
        int loaded = 0;
        int total = info.PageCount;
        foreach (ArchivePage page in info.Tree.EnumeratePages()) {
            cancellationToken.ThrowIfCancellationRequested();
            pages[page] = encoder.ExtractPage(
                info.Path,
                page.PageIndex,
                new DjVuEncodeOptions { CancellationToken = cancellationToken });
            loaded++;
            progress?.Report(new ArchiveProgress("read", loaded, total, page.Path));
        }
        return new EditContext(info, encoder, pages);
    }

    private static ArchiveEditResult Save(
        EditContext context,
        string archivePath,
        ArchiveCreationOptions options,
        CancellationToken cancellationToken,
        IProgress<ArchiveProgress>? progress = null) {

        context.Tree.RefreshPageIndices();
        var ordered = context.Tree.EnumeratePages().ToList();
        context.Tree.Validate(ordered.Count, allowEmptyFolders: true);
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
        AtomicFile.WriteAllBytes(archivePath, writeResult.Document);
        return new ArchiveEditResult(
            Path.GetFullPath(archivePath),
            pages.Count,
            writeResult.Warnings);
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
        return RemapBookmarks(context.Info.ExternalBookmarks, pageMap);
    }

    private static IReadOnlyList<DjVuBookmark> RemapBookmarks(
        IReadOnlyList<DjVuBookmark> bookmarks,
        IReadOnlyDictionary<int, int> pageMap) {

        var result = new List<DjVuBookmark>(bookmarks.Count);
        foreach (DjVuBookmark bookmark in bookmarks) {
            IReadOnlyList<DjVuBookmark> children = RemapBookmarks(bookmark.Children, pageMap);
            int? targetPage = bookmark.PageNumber;
            if (targetPage.HasValue) {
                if (!pageMap.TryGetValue(targetPage.Value, out int newPage)) {
                    continue;
                }
                result.Add(new DjVuBookmark(
                    bookmark.Title,
                    "#" + newPage.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    children));
            } else {
                result.Add(new DjVuBookmark(bookmark.Title, bookmark.Target, children));
            }
        }
        return result;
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

    private sealed class EditContext {

        public EditContext(ArchiveInfo info, DjVuEncoder encoder, Dictionary<ArchivePage, byte[]> pages) {
            this.Info = info;
            this.Encoder = encoder;
            this.Pages = pages;
            this.OriginalPages = info.Tree.EnumeratePages().ToList();
        }

        public ArchiveInfo Info { get; }

        public ArchiveTree Tree => this.Info.Tree;

        public DjVuEncoder Encoder { get; }

        public Dictionary<ArchivePage, byte[]> Pages { get; }

        public IReadOnlyList<ArchivePage> OriginalPages { get; }
    }
}
