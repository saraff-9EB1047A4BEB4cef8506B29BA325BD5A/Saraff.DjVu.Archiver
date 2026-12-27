using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Runtime;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

/// <summary>
/// A snapshot of a mounted archive and its virtual tree.
/// Read-only sessions are immutable; write-mode sessions keep spooled changes
/// in memory/journal and persist them atomically in batches.
/// </summary>
public sealed class MountSession : IDisposable {

    private const string CacheFormatVersion = "v1";
    private static readonly JsonSerializerOptions JournalJsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly MountOptions options;
    private readonly PageContentCache cache;
    private readonly object treeSyncRoot = new();
    private Dictionary<string, MountNode> nodes = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim renderSemaphore;
    private ArchiveInfo info;
    private ArchivePageContentService contentService;
    private MountNode root = null!;
    private long archiveLength;
    private long archiveLastWriteUtcTicks;
    private DateTimeOffset archiveModifiedUtc;
    private volatile bool isStale;
    private volatile bool disposed;
    private volatile bool ownSaveInProgress;
    private int disposeStarted;

    private readonly object writeSyncRoot = new();
    private readonly Dictionary<string, PendingFile> pendingFiles = new(StringComparer.OrdinalIgnoreCase);
    private volatile ArchiveEditSession? editSession;
    private FileStream? writeLock;
    private string? workDirectory;
    private string? spoolRoot;
    private string? journalPath;
    private MountJournal? journal;
    private CancellationTokenSource? autoSaveCts;
    private Task? autoSaveTask;
    private volatile int writeGeneration;
    private volatile string? lastWriteError;
    private bool writableInitialized;

    /// <summary>
    /// Initializes a mount session for an inspected archive.
    /// </summary>
    public MountSession(ArchiveInfo info, MountOptions options) {
        this.info = info ?? throw new ArgumentNullException(nameof(info));
        this.options = options ?? throw new ArgumentNullException(nameof(options));
        this.options.Validate();
        if (!File.Exists(info.Path)) {
            throw new FileNotFoundException("The archive file does not exist.", info.Path);
        }
        var fileInfo = new FileInfo(info.Path);
        this.archiveLength = fileInfo.Length;
        this.archiveLastWriteUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
        this.archiveModifiedUtc = new DateTimeOffset(
            DateTime.SpecifyKind(fileInfo.LastWriteTimeUtc, DateTimeKind.Utc));
        this.ArchivePath = info.Path;
        this.Label = string.IsNullOrWhiteSpace(options.Label) ? MountOptions.DefaultLabel : options.Label;
        this.cache = new PageContentCache(
            options.CacheDirectory ?? GetDefaultCacheDirectory(),
            options.CacheLimitBytes);
        this.contentService = new ArchivePageContentService(info);
        try {
            if (options.Writable) {
                this.InitializeWritable();
            } else {
                var initialNodes = new Dictionary<string, MountNode>(StringComparer.OrdinalIgnoreCase);
                MountNode initialRoot = MountTreeBuilder.Build(
                    this.info,
                    options,
                    this.archiveModifiedUtc,
                    initialNodes);
                lock (this.treeSyncRoot) {
                    this.nodes = initialNodes;
                    this.root = initialRoot;
                }
            }
        } catch {
            this.contentService.Dispose();
            this.ReleaseWriteLock();
            throw;
        }
        this.renderSemaphore = new SemaphoreSlim(options.RenderConcurrency, options.RenderConcurrency);
    }

    public ArchiveInfo Info => this.info;

    public MountOptions Options => this.options;

    public string ArchivePath { get; }

    public string Label { get; }

    public bool IsWritable => this.writableInitialized && this.editSession != null && !this.disposed;

    public bool IsReadOnly => !this.IsWritable;

    public long ArchiveLength => this.archiveLength;

    public long ArchiveLastWriteUtcTicks => this.archiveLastWriteUtcTicks;

    public DateTimeOffset ArchiveModifiedUtc => this.archiveModifiedUtc;

    public MountNode Root {
        get {
            lock (this.treeSyncRoot) {
                return this.root;
            }
        }
    }

    public string? LastWriteError => this.lastWriteError;

    /// <summary>
    /// Raised after pending write changes have been saved to the archive.
    /// </summary>
    public event Action? ArchiveSaved;

    /// <summary>
    /// Gets whether the archive was changed or removed after the mount started.
    /// </summary>
    public bool IsStale => this.CheckStale();

    /// <summary>
    /// Gets the default per-user cache directory.
    /// </summary>
    public static string GetDefaultCacheDirectory() {
        if (OperatingSystem.IsWindows()) {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SARAFF",
                "DjVuFolio",
                "MountCache");
        }
        string? xdgCache = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
        string root = !string.IsNullOrWhiteSpace(xdgCache)
            ? xdgCache!
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".cache");
        return Path.Combine(root, "saraff-djvufolio", "mount-cache");
    }

    /// <summary>
    /// Gets the default directory for mount journals and spool files.
    /// </summary>
    public static string GetDefaultWorkDirectory() {
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "SARAFF",
            "DjVuFolio",
            "MountWork");
    }

    /// <summary>
    /// Finds a node by its virtual path. Returns null when the path does not exist.
    /// </summary>
    public MountNode? FindNode(string path) {
        this.ThrowIfStale();
        return this.ResolveNode(path);
    }

    /// <summary>
    /// Gets metadata for a node.
    /// </summary>
    public MountEntry GetEntry(MountNode node, bool ensureSize = true, CancellationToken cancellationToken = default) {
        if (node == null) {
            throw new ArgumentNullException(nameof(node));
        }
        this.ThrowIfStale();
        return this.CreateEntry(node, ensureSize, cancellationToken);
    }

    /// <summary>
    /// Lists direct children of a folder.
    /// </summary>
    public IReadOnlyList<MountEntry> ReadDirectory(
        MountNode folder,
        bool ensureSizes = false,
        CancellationToken cancellationToken = default) {

        if (folder == null) {
            throw new ArgumentNullException(nameof(folder));
        }
        if (!folder.IsDirectory) {
            throw new ArgumentException("The node is not a directory.", nameof(folder));
        }
        this.ThrowIfStale();
        var result = new List<MountEntry>(folder.Children.Count);
        foreach (MountNode child in folder.Children) {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(this.CreateEntry(child, ensureSizes, cancellationToken));
        }
        return result;
    }

    /// <summary>
    /// Opens read-only content for a page or pending file node.
    /// </summary>
    public PageLease OpenPage(MountNode node, CancellationToken cancellationToken = default) {
        if (node == null) {
            throw new ArgumentNullException(nameof(node));
        }
        if (node.IsDirectory) {
            throw new ArgumentException("The node is not a page.", nameof(node));
        }
        this.ThrowIfStale();
        PendingFile? pending;
        lock (this.writeSyncRoot) {
            pending = node.PendingFile;
        }
        if (pending != null) {
            string spoolPath;
            lock (this.writeSyncRoot) {
                spoolPath = pending.SpoolPath;
            }
            try {
                var stream = new FileStream(
                    spoolPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 64 * 1024,
                    FileOptions.RandomAccess);
                return new PageLease(this, node, stream, stream.Length, NoopDisposable.Instance);
            } catch (FileNotFoundException exception) {
                throw new MountWriteException(MountWriteError.Io, "Pending file content is missing.", exception);
            }
        }
        if (node.PageIndex == null) {
            throw new ArgumentException("The node is not a page.", nameof(node));
        }
        (string contentPath, IDisposable pin) = this.EnsureContentPinned(node, cancellationToken);
        try {
            var stream = new FileStream(
                contentPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 64 * 1024,
                FileOptions.RandomAccess);
            return new PageLease(this, node, stream, stream.Length, pin);
        } catch {
            pin.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Checks whether the archive identity still matches the mounted snapshot.
    /// </summary>
    public bool CheckStale() {
        if (this.isStale) {
            return true;
        }
        if (this.ownSaveInProgress) {
            return false;
        }
        try {
            var fileInfo = new FileInfo(this.ArchivePath);
            if (!fileInfo.Exists
                || fileInfo.Length != this.archiveLength
                || fileInfo.LastWriteTimeUtc.Ticks != this.archiveLastWriteUtcTicks) {
                this.isStale = true;
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            this.isStale = true;
        }
        return this.isStale;
    }

    /// <summary>
    /// Throws when the archive changed after the mount started.
    /// </summary>
    public void ThrowIfStale() {
        this.ThrowIfDisposed();
        if (this.CheckStale()) {
            throw new MountStaleException(this.ArchivePath);
        }
    }

    /// <summary>
    /// Creates an empty folder in write mode.
    /// </summary>
    public MountEntry CreateDirectory(string virtualPath) {
        lock (this.writeSyncRoot) {
            this.ThrowIfWritable();
            string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
            SplitVirtualPath(path, out string parentPath, out string name);
            if (name.Length == 0) {
                throw new MountWriteException(MountWriteError.InvalidName, "A folder name is required.");
            }
            if (!IsSafeArchiveFileName(name)) {
                throw new MountWriteException(MountWriteError.InvalidName, "The folder name is not valid: " + name);
            }
            if (!this.nodes.TryGetValue(parentPath, out MountNode? parent)) {
                throw new MountWriteException(MountWriteError.NotFound, "The parent folder was not found: " + parentPath);
            }
            if (!parent.IsDirectory) {
                throw new MountWriteException(MountWriteError.NotDirectory, "The parent is not a folder.");
            }
            if (this.nodes.ContainsKey(path)) {
                throw new MountWriteException(MountWriteError.AlreadyExists, "The folder already exists: " + path);
            }
            string parentArchivePath = GetFolderArchivePath(parent);
            string archivePath = CombineArchivePath(parentArchivePath, name);
            var command = new MountJournalCommand { Kind = "mkdir", Path = archivePath };
            this.ApplyCommandLocked(command, session => session.CreateFolder(archivePath));
            return this.CreateEntry(this.nodes[path], ensureSize: false, CancellationToken.None);
        }
    }

    /// <summary>
    /// Creates a new file in write mode. The returned lease must be disposed to commit it.
    /// </summary>
    public MountWriteLease CreateFile(string virtualPath) {
        lock (this.writeSyncRoot) {
            return this.OpenWriteCoreLocked(virtualPath, allowExisting: false, overwrite: false, truncate: true, out _);
        }
    }

    /// <summary>
    /// Opens an existing file for writing, spooling its current content.
    /// </summary>
    public MountWriteLease OpenWriteFile(string virtualPath, bool overwrite = false, bool truncate = false) {
        lock (this.writeSyncRoot) {
            return this.OpenWriteCoreLocked(virtualPath, allowExisting: true, overwrite: overwrite, truncate: truncate, out _);
        }
    }

    /// <summary>
    /// Truncates an existing or pending file in write mode.
    /// </summary>
    public void TruncateFile(string virtualPath, long length) {
        if (length < 0) {
            throw new ArgumentOutOfRangeException(nameof(length));
        }
        lock (this.writeSyncRoot) {
            this.ThrowIfWritable();
            string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
            if (!this.nodes.ContainsKey(path)) {
                throw new MountWriteException(MountWriteError.NotFound, "The file was not found: " + path);
            }
            MountWriteLease? active = this.GetActiveWriteLeaseLocked(path);
            if (active != null) {
                active.SetLength(length);
                return;
            }
            using MountWriteLease lease = this.OpenWriteCoreLocked(
                path,
                allowExisting: true,
                overwrite: false,
                truncate: false,
                out _);
            lease.SetLength(length);
        }
    }

    /// <summary>
    /// Checks whether a node can be deleted without modifying the mount.
    /// </summary>
    public void ValidateDelete(string virtualPath, MountWriteLease? ownerLease = null) {
        lock (this.writeSyncRoot) {
            this.ThrowIfWritable();
            string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
            this.ValidateDeleteLocked(path, ownerLease);
        }
    }

    /// <summary>
    /// Deletes a page, a pending file or an empty folder in write mode.
    /// </summary>
    public void Delete(string virtualPath) {
        lock (this.writeSyncRoot) {
            this.ThrowIfWritable();
            string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
            MountNode node = this.ValidateDeleteLocked(path, ownerLease: null);
            if (node.PendingFile != null) {
                PendingFile pending = node.PendingFile;
                this.pendingFiles.Remove(pending.VirtualPath);
                DeleteDirectorySafe(pending.SpoolDirectory);
                this.writeGeneration++;
                if (pending.Journaled) {
                    this.PersistOrDeleteJournalLocked();
                }
                this.rebuildTreeLocked();
                return;
            }
            string archivePath = node.ArchiveNode!.Path;
            var command = new MountJournalCommand { Kind = "remove", Path = archivePath };
            this.ApplyCommandLocked(command, session => session.Remove(archivePath));
        }
    }

    private MountNode ValidateDeleteLocked(string path, MountWriteLease? ownerLease) {
        if (!this.options.AllowDelete) {
            throw new MountWriteException(
                MountWriteError.AccessDenied,
                "Deleting is disabled; mount with --allow-delete to enable it.");
        }
        MountNode node = this.ResolveNode(path)
            ?? throw new MountWriteException(MountWriteError.NotFound, "The node was not found: " + path);
        if (node.Parent == null) {
            throw new MountWriteException(MountWriteError.AccessDenied, "The root folder cannot be deleted.");
        }
        if (node.PendingFile != null) {
            if (node.PendingFile.ActiveLease != null
                && !ReferenceEquals(node.PendingFile.ActiveLease, ownerLease)) {
                throw new MountWriteException(MountWriteError.Busy, "The file is open for writing: " + path);
            }
            return node;
        }
        if (node.IsDirectory) {
            if (node.Children.Count > 0) {
                throw new MountWriteException(MountWriteError.DirectoryNotEmpty, "The folder is not empty: " + path);
            }
        } else if (node.ArchiveNode == null) {
            throw new MountWriteException(MountWriteError.NotSupported, "The node cannot be deleted.");
        }
        return node;
    }

    /// <summary>
    /// Renames or moves a node in write mode.
    /// </summary>
    public void Rename(string virtualPath, string newVirtualPath, bool replaceIfExists = false) {
        lock (this.writeSyncRoot) {
            this.ThrowIfWritable();
            string oldPath = NormalizeVirtualPath(virtualPath, allowRoot: false);
            string newPath = NormalizeVirtualPath(newVirtualPath, allowRoot: false);
            if (string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) {
                return;
            }
            MountNode node = this.ResolveNode(oldPath)
                ?? throw new MountWriteException(MountWriteError.NotFound, "The node was not found: " + oldPath);
            if (node.Parent == null) {
                throw new MountWriteException(MountWriteError.AccessDenied, "The root folder cannot be renamed.");
            }
            SplitVirtualPath(newPath, out string newParentPath, out string newName);
            if (newName.Length == 0) {
                throw new MountWriteException(MountWriteError.InvalidName, "A name is required.");
            }
            if (!IsSafeArchiveFileName(newName)) {
                throw new MountWriteException(MountWriteError.InvalidName, "The name is not valid: " + newName);
            }
            if (!this.nodes.TryGetValue(newParentPath, out MountNode? newParent)) {
                throw new MountWriteException(MountWriteError.NotFound, "The destination folder was not found: " + newParentPath);
            }
            if (!newParent.IsDirectory) {
                throw new MountWriteException(MountWriteError.NotDirectory, "The destination is not a folder.");
            }
            if (node.IsDirectory
                && (string.Equals(newParentPath, oldPath, StringComparison.OrdinalIgnoreCase)
                    || newParentPath.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase))) {
                throw new MountWriteException(MountWriteError.InvalidName, "A folder cannot be moved into itself.");
            }

            MountNode? existingTarget = this.ResolveNode(newPath);
            bool replacingTarget = existingTarget != null && !ReferenceEquals(existingTarget, node);
            if (replacingTarget) {
                if (!replaceIfExists) {
                    throw new MountWriteException(MountWriteError.AlreadyExists, "The target already exists: " + newPath);
                }
                if (existingTarget!.IsDirectory) {
                    throw new MountWriteException(MountWriteError.IsDirectory, "A folder cannot be replaced: " + newPath);
                }
                if (existingTarget.PendingFile != null) {
                    if (existingTarget.PendingFile.ActiveLease != null) {
                        throw new MountWriteException(MountWriteError.Busy, "The target file is open for writing.");
                    }
                } else if (!this.CanReplaceExisting) {
                    throw new MountWriteException(
                        MountWriteError.Conflict,
                        "Replacing an existing page is disabled; mount with --conflict replace.");
                }
            }

            if (node.PendingFile != null) {
                PendingFile sourcePending = node.PendingFile;
                PendingFile? targetPending = existingTarget?.PendingFile;
                string? replacementArchiveName = existingTarget?.ArchiveNode?.Name;
                this.RenamePendingLocked(sourcePending, oldPath, newPath, newName);
                if (replacingTarget) {
                    if (targetPending != null) {
                        DeleteDirectorySafe(targetPending.SpoolDirectory);
                    } else {
                        sourcePending.IsReplacement = true;
                        sourcePending.TargetArchiveName = replacementArchiveName ?? newName;
                    }
                    this.writeGeneration++;
                    if (sourcePending.Journaled || targetPending?.Journaled == true) {
                        this.SyncPendingJournalLocked();
                        this.PersistJournalLocked();
                    }
                    this.rebuildTreeLocked();
                }
                return;
            }
            if (this.pendingFiles.Any(
                pair => pair.Key.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase)
                    && pair.Value.ActiveLease != null)) {
                throw new MountWriteException(MountWriteError.Busy, "A pending file inside the folder is open for writing.");
            }
            string oldArchivePath = node.ArchiveNode!.Path;
            string oldArchiveName = node.ArchiveNode.Name;
            string oldParentArchivePath = GetFolderArchivePath(node.Parent);
            string newParentArchivePath = GetFolderArchivePath(newParent);
            bool sameParent = string.Equals(oldParentArchivePath, newParentArchivePath, StringComparison.Ordinal);
            bool sameName = string.Equals(oldArchiveName, newName, StringComparison.Ordinal);
            if (sameParent && sameName && !replacingTarget) {
                return;
            }
            string? replacementArchivePath = existingTarget?.ArchiveNode?.Path;
            var command = new MountJournalCommand {
                Kind = "move-replace",
                Path = oldArchivePath,
                Destination = newParentArchivePath,
                NewName = newName,
                ReplacePath = replacementArchivePath,
            };
            this.ApplyCommandLocked(
                command,
                session => session.MoveReplacing(oldArchivePath, newParentArchivePath, newName, replacementArchivePath));
            if (existingTarget?.PendingFile != null) {
                this.pendingFiles.Remove(existingTarget.PendingFile.VirtualPath);
                DeleteDirectorySafe(existingTarget.PendingFile.SpoolDirectory);
                this.writeGeneration++;
            }
            if (node.IsDirectory) {
                this.UpdatePendingPathsAfterMoveLocked(oldPath, newPath);
            }
            this.rebuildTreeLocked();
        }
    }

    /// <summary>
    /// Persists all pending write changes to the archive immediately.
    /// </summary>
    public void Flush() {
        if (!this.writableInitialized) {
            return;
        }
        lock (this.writeSyncRoot) {
            if (this.disposed) {
                return;
            }
            this.CancelAutoSaveLocked();
            this.SaveNowLocked(CancellationToken.None);
        }
    }

    /// <summary>
    /// Gets whether write-mode opening/replacing existing pages is allowed.
    /// </summary>
    public bool CanReplaceExisting => this.options.ConflictPolicy == MountConflictPolicy.Replace;

    /// <summary>
    /// Finds an active write handle by virtual path (used by path-based drivers).
    /// </summary>
    public MountWriteLease? GetActiveWriteLease(string virtualPath) {
        lock (this.writeSyncRoot) {
            string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
            return this.GetActiveWriteLeaseLocked(path);
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        if (Interlocked.Exchange(ref this.disposeStarted, 1) != 0) {
            return;
        }
        if (this.writableInitialized) {
            lock (this.writeSyncRoot) {
                this.CancelAutoSaveLocked();
                foreach (PendingFile pending in this.pendingFiles.Values.ToArray()) {
                    try {
                        pending.ActiveLease?.Dispose();
                    } catch (Exception) {
                    }
                }
            }
            try {
                this.Flush();
            } catch (Exception exception) {
                this.lastWriteError = exception.Message;
            }
            lock (this.writeSyncRoot) {
                this.CancelAutoSaveLocked();
                this.pendingFiles.Clear();
                try {
                    this.autoSaveTask?.Wait(TimeSpan.FromSeconds(2));
                } catch (Exception) {
                }
                this.editSession = null;
            }
        }
        this.disposed = true;
        this.ReleaseWriteLock();
        this.contentService.Dispose();
        this.renderSemaphore.Dispose();
    }

    internal void AbandonForRecoveryTest() {
        if (Interlocked.Exchange(ref this.disposeStarted, 1) != 0) {
            return;
        }
        lock (this.writeSyncRoot) {
            this.CancelAutoSaveLocked();
            this.editSession = null;
            this.writableInitialized = false;
        }
        this.disposed = true;
        this.ReleaseWriteLock();
        this.contentService.Dispose();
        this.renderSemaphore.Dispose();
    }

    internal void MarkPendingFlushed(PendingFile pending) {
        lock (this.writeSyncRoot) {
            if (this.disposed
                || !this.pendingFiles.TryGetValue(pending.VirtualPath, out PendingFile? current)
                || !ReferenceEquals(current, pending)
                || !pending.Dirty) {
                return;
            }
            pending.Journaled = true;
            this.PersistJournalLocked();
        }
    }

    internal void CloseWriteLease(PendingFile pending, MountWriteLease lease) {
        lock (this.writeSyncRoot) {
            if (this.disposed) {
                return;
            }
            if (ReferenceEquals(pending.ActiveLease, lease)) {
                pending.ActiveLease = null;
            }
            if (!this.pendingFiles.TryGetValue(pending.VirtualPath, out PendingFile? current)
                || !ReferenceEquals(current, pending)) {
                return;
            }
            try {
                if (pending.Dirty) {
                    this.CommitPendingLocked(pending);
                } else {
                    bool wasJournaled = pending.Journaled;
                    this.pendingFiles.Remove(pending.VirtualPath);
                    DeleteDirectorySafe(pending.SpoolDirectory);
                    this.writeGeneration++;
                    if (wasJournaled) {
                        this.PersistOrDeleteJournalLocked();
                    }
                    this.rebuildTreeLocked();
                }
            } catch (Exception exception) {
                this.lastWriteError = exception.Message;
            }
        }
    }

    private void InitializeWritable() {
        string workRoot = this.options.WorkDirectory ?? GetDefaultWorkDirectory();
        string archiveKey = ComputeStableHash(GetCanonicalLockKey(this.ArchivePath));
        string directory = Path.Combine(Path.GetFullPath(workRoot), archiveKey);
        Directory.CreateDirectory(directory);
        this.workDirectory = directory;
        this.spoolRoot = Path.Combine(directory, "spool");
        Directory.CreateDirectory(this.spoolRoot);
        this.journalPath = Path.Combine(directory, "journal.json");
        string lockPath = Path.Combine(directory, "lock");
        try {
            this.writeLock = new FileStream(
                lockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.None);
        } catch (IOException exception) {
            throw new MountException(
                "The archive is already mounted for writing (or its write lock is held): " + this.ArchivePath,
                exception);
        }
        this.writableInitialized = true;
        MountJournal? recovered = this.LoadJournal();
        if (recovered != null) {
            this.RecoverJournal(recovered);
        } else {
            this.editSession = ArchiveEditSession.Open(this.ArchivePath, this.CreateEditOptions());
            this.info = this.editSession.Info;
            this.contentService.Dispose();
            this.contentService = new ArchivePageContentService(this.info);
            this.journal = new MountJournal {
                ArchivePath = this.ArchivePath,
                BaseLength = this.archiveLength,
                BaseLastWriteUtcTicks = this.archiveLastWriteUtcTicks,
            };
            this.rebuildTreeLocked();
        }
    }

    private void RecoverJournal(MountJournal recovered) {
        bool samePath = string.Equals(recovered.ArchivePath, this.ArchivePath, StringComparison.OrdinalIgnoreCase);
        bool sameIdentity = recovered.BaseLength == this.archiveLength
            && recovered.BaseLastWriteUtcTicks == this.archiveLastWriteUtcTicks;
        if (!samePath || !sameIdentity) {
            throw new MountException(
                "Pending write changes exist for this archive, but the archive was changed externally and cannot be recovered safely: "
                + this.ArchivePath
                + ". The journal is preserved in " + this.workDirectory + ".");
        }
        ArchiveEditSession session = ArchiveEditSession.Open(this.ArchivePath, this.CreateEditOptions());
        try {
            foreach (MountJournalCommand command in recovered.Commands) {
                this.ReplayCommand(session, command);
            }
            foreach (MountPendingJournalEntry entry in recovered.PendingFiles ?? new()) {
                if (string.IsNullOrWhiteSpace(entry.Source)) {
                    throw new InvalidDataException("Missing pending spool source.");
                }
                string source = this.ResolveJournalSource(entry.Source);
                this.ReplayAdd(session, entry.Folder, source, entry.Replace);
            }
            session.Save(this.CreateEditOptions());
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is ArgumentException
            || exception is UnauthorizedAccessException
            || exception is NotSupportedException) {
            throw new MountException(
                "Failed to recover pending write changes from " + this.workDirectory + ": " + exception.Message,
                exception);
        }
        this.RefreshArchiveIdentityAfterOwnSave();
        this.editSession = session;
        this.info = session.Info;
        this.contentService.Dispose();
        this.contentService = new ArchivePageContentService(this.info);
        this.journal = new MountJournal {
            ArchivePath = this.ArchivePath,
            BaseLength = this.archiveLength,
            BaseLastWriteUtcTicks = this.archiveLastWriteUtcTicks,
        };
        this.DeleteJournalFile();
        this.CleanupSpoolLocked();
        this.isStale = false;
        this.writeGeneration++;
        this.rebuildTreeLocked();
    }

    private ArchiveCreationOptions CreateEditOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions(),
            NoReencode = true,
            TempDirectory = this.workDirectory,
        };
    }

    private MountWriteLease OpenWriteCoreLocked(
        string virtualPath,
        bool allowExisting,
        bool overwrite,
        bool truncate,
        out bool created) {

        this.ThrowIfWritable();
        string path = NormalizeVirtualPath(virtualPath, allowRoot: false);
        SplitVirtualPath(path, out string parentPath, out string name);
        if (name.Length == 0) {
            throw new MountWriteException(MountWriteError.InvalidName, "A file name is required.");
        }
        if (!this.nodes.TryGetValue(parentPath, out MountNode? parent)) {
            throw new MountWriteException(MountWriteError.NotFound, "The parent folder was not found: " + parentPath);
        }
        if (!parent.IsDirectory) {
            throw new MountWriteException(MountWriteError.NotDirectory, "The parent is not a folder.");
        }
        MountNode? existing = this.ResolveNode(path);
        if (existing != null) {
            if (!allowExisting) {
                throw new MountWriteException(MountWriteError.AlreadyExists, "The file already exists: " + path);
            }
            if (existing.IsDirectory) {
                throw new MountWriteException(MountWriteError.IsDirectory, "The path is a folder: " + path);
            }
            if (existing.PendingFile == null && !this.CanReplaceExisting) {
                throw new MountWriteException(
                    MountWriteError.Conflict,
                    "Replacing an existing page is disabled; mount with --conflict replace.");
            }
            if (existing.PendingFile != null) {
                PendingFile existingPending = existing.PendingFile;
                if (existingPending.ActiveLease != null) {
                    throw new MountWriteException(MountWriteError.Busy, "The file is already open for writing: " + path);
                }
                if (truncate || overwrite) {
                    using (var fs = new FileStream(existingPending.SpoolPath, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) {
                        fs.SetLength(0);
                    }
                    existingPending.Dirty = true;
                }
                created = false;
                return this.OpenPendingLeaseLocked(existingPending);
            }
            ArchivePage page = existing.Page
                ?? throw new MountWriteException(MountWriteError.NotSupported, "The node is not a page.");
            if (!IsSafeArchiveFileName(page.Name)) {
                throw new MountWriteException(
                    MountWriteError.NotSupported,
                    "The page name cannot be represented as a spool file: " + page.Name);
            }
            string spoolDirectory = this.CreateSpoolDirectory();
            string spoolPath = Path.Combine(spoolDirectory, page.Name);
            if (truncate || overwrite) {
                using (File.Create(spoolPath)) {
                }
            } else {
                (string sourcePath, IDisposable sourcePin) = this.EnsureContentPinned(existing, CancellationToken.None);
                try {
                    File.Copy(sourcePath, spoolPath, overwrite: true);
                } finally {
                    sourcePin.Dispose();
                }
            }
            var pending = new PendingFile {
                VirtualPath = path,
                TargetFolderArchivePath = page.Parent?.Path ?? "",
                TargetArchiveName = page.Name,
                SpoolDirectory = spoolDirectory,
                SpoolPath = spoolPath,
                IsReplacement = true,
                Dirty = truncate || overwrite,
            };
            this.pendingFiles[path] = pending;
            this.rebuildTreeLocked();
            created = false;
            return this.OpenPendingLeaseLocked(pending);
        }

        if (!allowExisting) {
            // Creating a new file; handled below.
        }
        if (!IsSafeArchiveFileName(name)) {
            throw new MountWriteException(MountWriteError.InvalidName, "The file name is not valid: " + name);
        }
        string parentArchivePath = GetFolderArchivePath(parent);
        string newSpoolDirectory = this.CreateSpoolDirectory();
        string newSpoolPath = Path.Combine(newSpoolDirectory, name);
        using (File.Create(newSpoolPath)) {
        }
        var newPending = new PendingFile {
            VirtualPath = path,
            TargetFolderArchivePath = parentArchivePath,
            TargetArchiveName = name,
            SpoolDirectory = newSpoolDirectory,
            SpoolPath = newSpoolPath,
            IsReplacement = false,
            Dirty = false,
        };
        this.pendingFiles[path] = newPending;
        this.rebuildTreeLocked();
        created = true;
        return this.OpenPendingLeaseLocked(newPending);
    }

    private MountWriteLease OpenPendingLeaseLocked(PendingFile pending) {
        var stream = new FileStream(
            pending.SpoolPath,
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024,
            FileOptions.None);
        var lease = new MountWriteLease(this, pending, stream);
        pending.ActiveLease = lease;
        return lease;
    }

    private void CommitPendingLocked(PendingFile pending) {
        string virtualPath = pending.VirtualPath;
        SplitVirtualPath(virtualPath, out string parentPath, out string virtualName);
        if (!this.nodes.TryGetValue(parentPath, out MountNode? parent) || !parent.IsDirectory) {
            throw new MountWriteException(MountWriteError.NotFound, "The destination folder was not found: " + parentPath);
        }
        string targetFolderArchivePath = GetFolderArchivePath(parent);
        string targetName = pending.IsReplacement
            ? pending.TargetArchiveName
            : virtualName;
        if (!string.Equals(Path.GetFileName(pending.SpoolPath), targetName, StringComparison.Ordinal)) {
            string newSpoolPath = Path.Combine(pending.SpoolDirectory, targetName);
            if (!string.Equals(newSpoolPath, pending.SpoolPath, StringComparison.OrdinalIgnoreCase)) {
                if (File.Exists(newSpoolPath)) {
                    File.Delete(newSpoolPath);
                }
                File.Move(pending.SpoolPath, newSpoolPath);
                pending.SpoolPath = newSpoolPath;
            }
        }
        ArchiveNode? existingArchive = null;
        if (!string.IsNullOrEmpty(targetFolderArchivePath)) {
            ArchiveFolder? targetFolder = this.editSession!.Tree.FindFolder(targetFolderArchivePath);
            existingArchive = targetFolder?.Children.FirstOrDefault(
                child => string.Equals(child.Name, targetName, StringComparison.Ordinal));
        } else {
            existingArchive = this.editSession!.Tree.Root.Children.FirstOrDefault(
                child => string.Equals(child.Name, targetName, StringComparison.Ordinal));
        }
        bool replace = pending.IsReplacement;
        if (existingArchive != null) {
            if (existingArchive is not ArchivePage) {
                throw new MountWriteException(MountWriteError.IsDirectory, "A folder already exists at the target name.");
            }
            if (!this.CanReplaceExisting) {
                throw new MountWriteException(
                    MountWriteError.Conflict,
                    "A page with this name already exists; use --conflict replace to overwrite it.");
            }
            replace = true;
        }
        string relativeSource = Path.GetRelativePath(this.workDirectory!, pending.SpoolPath)
            .Replace('\\', '/');
        var command = new MountJournalCommand {
            Kind = "add",
            Folder = targetFolderArchivePath,
            Source = relativeSource,
            Replace = replace,
        };
        ArchiveCreationOptions editOptions = this.CreateEditOptions();
        editOptions.MergePolicy = replace ? ArchiveMergePolicy.Replace : ArchiveMergePolicy.Suffix;
        this.ThrowIfStale();
        try {
            this.editSession!.AddPages(
                new[] { pending.SpoolPath },
                string.IsNullOrEmpty(targetFolderArchivePath) ? null : targetFolderArchivePath,
                options: editOptions);
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is ArgumentException
            || exception is UnauthorizedAccessException
            || exception is NotSupportedException) {
            this.RefreshTreeAfterRollbackLocked();
            throw new MountWriteException(
                MountWriteError.Io,
                "Failed to import the file into the archive: " + exception.Message,
                exception);
        }
        this.journal!.Commands.Add(command);
        this.pendingFiles.Remove(pending.VirtualPath);
        this.PersistJournalLocked();
        this.writeGeneration++;
        this.rebuildTreeLocked();
        this.ScheduleAutoSaveLocked();
    }

    private void RenamePendingLocked(PendingFile pending, string oldPath, string newPath, string newName) {
        if (pending.IsReplacement) {
            throw new MountWriteException(
                MountWriteError.NotSupported,
                "A pending replacement file cannot be renamed while it is open.");
        }
        if (!IsSafeArchiveFileName(newName)) {
            throw new MountWriteException(MountWriteError.InvalidName, "The file name is not valid: " + newName);
        }
        string newSpoolPath = Path.Combine(pending.SpoolDirectory, newName);
        if (!string.Equals(newSpoolPath, pending.SpoolPath, StringComparison.OrdinalIgnoreCase)) {
            if (File.Exists(newSpoolPath)) {
                throw new MountWriteException(MountWriteError.AlreadyExists, "The target already exists: " + newPath);
            }
            File.Move(pending.SpoolPath, newSpoolPath);
            pending.SpoolPath = newSpoolPath;
        }
        this.pendingFiles.Remove(oldPath);
        pending.VirtualPath = newPath;
        pending.TargetArchiveName = newName;
        this.pendingFiles[newPath] = pending;
        this.writeGeneration++;
        if (pending.Journaled) {
            this.PersistJournalLocked();
        }
        this.rebuildTreeLocked();
    }

    private void UpdatePendingPathsAfterMoveLocked(string oldPrefix, string newPrefix) {
        var updates = new List<(string OldKey, PendingFile Pending)>();
        foreach (KeyValuePair<string, PendingFile> pair in this.pendingFiles) {
            if (pair.Key.StartsWith(oldPrefix + "/", StringComparison.OrdinalIgnoreCase)) {
                updates.Add((pair.Key, pair.Value));
            }
        }
        bool journalChanged = false;
        foreach ((string oldKey, PendingFile pending) in updates) {
            string updated = newPrefix + oldKey.Substring(oldPrefix.Length);
            this.pendingFiles.Remove(oldKey);
            pending.VirtualPath = updated;
            this.pendingFiles[updated] = pending;
            journalChanged |= pending.Journaled;
        }
        if (journalChanged) {
            this.PersistJournalLocked();
        }
    }

    private MountWriteLease? GetActiveWriteLeaseLocked(string path) {
        if (this.pendingFiles.TryGetValue(path, out PendingFile? pending)) {
            return pending.ActiveLease;
        }
        return null;
    }

    private void ApplyCommandLocked(MountJournalCommand command, Action<ArchiveEditSession> apply) {
        this.ThrowIfStale();
        try {
            apply(this.editSession!);
        } catch (MountWriteException) {
            throw;
        } catch (MountStaleException exception) {
            this.isStale = true;
            throw new MountWriteException(MountWriteError.Stale, exception.Message, exception);
        } catch (Exception exception) when (
            exception is IOException
            || exception is InvalidOperationException
            || exception is ArgumentException
            || exception is UnauthorizedAccessException
            || exception is NotSupportedException) {
            MountWriteException mapped = MapCoreWriteException(exception);
            this.RefreshTreeAfterRollbackLocked();
            throw mapped;
        }
        this.journal!.Commands.Add(command);
        this.PersistJournalLocked();
        this.writeGeneration++;
        this.rebuildTreeLocked();
        this.ScheduleAutoSaveLocked();
    }

    private void RefreshTreeAfterRollbackLocked() {
        try {
            if (this.editSession != null) {
                this.info = this.editSession.Info;
                this.rebuildTreeLocked();
            }
        } catch (Exception) {
        }
    }

    private static MountWriteException MapCoreWriteException(Exception exception) {
        string message = exception.Message;
        if (exception is ArgumentException) {
            return new MountWriteException(MountWriteError.InvalidName, message, exception);
        }
        if (exception is NotSupportedException) {
            return new MountWriteException(MountWriteError.NotSupported, message, exception);
        }
        if (exception is UnauthorizedAccessException) {
            return new MountWriteException(MountWriteError.AccessDenied, message, exception);
        }
        if (message.Contains("not found", StringComparison.OrdinalIgnoreCase)
            || message.Contains("was not found", StringComparison.OrdinalIgnoreCase)) {
            return new MountWriteException(MountWriteError.NotFound, message, exception);
        }
        if (message.Contains("already exists", StringComparison.OrdinalIgnoreCase)
            || message.Contains("name already exists", StringComparison.OrdinalIgnoreCase)) {
            return new MountWriteException(MountWriteError.AlreadyExists, message, exception);
        }
        if (message.Contains("not empty", StringComparison.OrdinalIgnoreCase)) {
            return new MountWriteException(MountWriteError.DirectoryNotEmpty, message, exception);
        }
        return new MountWriteException(MountWriteError.Conflict, message, exception);
    }

    private void ReplayCommand(ArchiveEditSession session, MountJournalCommand command) {
        switch (command.Kind) {
            case "mkdir":
                session.CreateFolder(command.Path);
                break;
            case "rename":
                session.Rename(command.Path, command.NewName ?? throw new InvalidDataException("Missing rename target."));
                break;
            case "move":
                session.Move(command.Path, command.Destination ?? throw new InvalidDataException("Missing move destination."));
                break;
            case "remove":
                session.Remove(command.Path);
                break;
            case "move-replace":
                session.MoveReplacing(
                    command.Path,
                    command.Destination ?? throw new InvalidDataException("Missing move destination."),
                    command.NewName,
                    command.ReplacePath);
                break;
            case "add": {
                if (string.IsNullOrWhiteSpace(command.Source)) {
                    throw new InvalidDataException("Missing add source.");
                }
                string source = this.ResolveJournalSource(command.Source!);
                this.ReplayAdd(session, command.Folder, source, command.Replace);
                break;
            }
            default:
                throw new InvalidDataException("Unknown journal command: " + command.Kind);
        }
    }

    private string ResolveJournalSource(string relativeSource) {
        string workRoot = Path.GetFullPath(this.workDirectory!);
        string source = Path.GetFullPath(Path.Combine(workRoot, relativeSource));
        string prefix = workRoot + Path.DirectorySeparatorChar;
        if (!source.StartsWith(prefix, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)) {
            throw new InvalidDataException("The journal source path is outside the work directory.");
        }
        if (!File.Exists(source)) {
            throw new FileNotFoundException("The spooled source file is missing.", source);
        }
        return source;
    }

    private void ReplayAdd(ArchiveEditSession session, string? folder, string source, bool replace) {
        ArchiveCreationOptions editOptions = this.CreateEditOptions();
        editOptions.MergePolicy = replace ? ArchiveMergePolicy.Replace : ArchiveMergePolicy.Suffix;
        session.AddPages(
            new[] { source },
            string.IsNullOrWhiteSpace(folder) ? null : folder,
            options: editOptions);
    }

    private void SaveNowLocked(CancellationToken cancellationToken) {
        if (this.editSession == null || !this.editSession.HasUnsavedChanges) {
            return;
        }
        try {
            this.ThrowIfStale();
        } catch (MountStaleException exception) {
            this.isStale = true;
            this.lastWriteError = exception.Message;
            throw new MountWriteException(MountWriteError.Stale, exception.Message, exception);
        }
        this.ownSaveInProgress = true;
        try {
            try {
                this.editSession.Save(this.CreateEditOptions(), cancellationToken);
            } catch (MountStaleException exception) {
                this.isStale = true;
                this.lastWriteError = exception.Message;
                throw new MountWriteException(MountWriteError.Stale, exception.Message, exception);
            } catch (MountWriteException exception) {
                this.lastWriteError = exception.Message;
                throw;
            } catch (Exception exception) when (
                exception is IOException
                || exception is InvalidOperationException
                || exception is ArgumentException
                || exception is UnauthorizedAccessException
                || exception is NotSupportedException
                || exception is DjVuException) {
                this.lastWriteError = exception.Message;
                throw new MountWriteException(
                    MountWriteError.Io,
                    "Failed to save the mounted archive: " + exception.Message,
                    exception);
            }
            this.RefreshArchiveIdentityAfterOwnSave();
            this.info = this.editSession.Info;
            this.contentService.Dispose();
            this.contentService = new ArchivePageContentService(this.info);
            this.isStale = false;
            this.writeGeneration++;
            this.lastWriteError = null;
            this.journal = new MountJournal {
                ArchivePath = this.ArchivePath,
                BaseLength = this.archiveLength,
                BaseLastWriteUtcTicks = this.archiveLastWriteUtcTicks,
            };
            this.SyncPendingJournalLocked();
            if (this.journal.PendingFiles.Count > 0) {
                this.PersistJournalLocked();
            } else {
                this.DeleteJournalFile();
            }
            this.CleanupSpoolLocked();
            this.rebuildTreeLocked();
            try {
                this.ArchiveSaved?.Invoke();
            } catch (Exception) {
            }
        } finally {
            this.ownSaveInProgress = false;
        }
    }

    private void RefreshArchiveIdentityAfterOwnSave() {
        var fileInfo = new FileInfo(this.ArchivePath);
        this.archiveLength = fileInfo.Length;
        this.archiveLastWriteUtcTicks = fileInfo.LastWriteTimeUtc.Ticks;
        this.archiveModifiedUtc = new DateTimeOffset(
            DateTime.SpecifyKind(fileInfo.LastWriteTimeUtc, DateTimeKind.Utc));
    }

    private void ScheduleAutoSaveLocked() {
        if (this.options.AutoSaveDelay <= TimeSpan.Zero || this.disposed) {
            return;
        }
        this.CancelAutoSaveLocked();
        var cts = new CancellationTokenSource();
        this.autoSaveCts = cts;
        TimeSpan delay = this.options.AutoSaveDelay;
        this.autoSaveTask = Task.Run(async () => {
            try {
                await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                lock (this.writeSyncRoot) {
                    if (this.disposed || cts.IsCancellationRequested) {
                        return;
                    }
                    try {
                        this.SaveNowLocked(CancellationToken.None);
                    } catch (Exception exception) {
                        this.lastWriteError = exception.Message;
                    }
                }
            } catch (OperationCanceledException) {
            } catch (ObjectDisposedException) {
            }
        });
    }

    private void CancelAutoSaveLocked() {
        CancellationTokenSource? cts = this.autoSaveCts;
        this.autoSaveCts = null;
        if (cts != null) {
            try {
                cts.Cancel();
            } catch (ObjectDisposedException) {
            }
            cts.Dispose();
        }
    }

    private MountJournal? LoadJournal() {
        if (this.journalPath == null || !File.Exists(this.journalPath)) {
            return null;
        }
        try {
            string json = File.ReadAllText(this.journalPath);
            if (string.IsNullOrWhiteSpace(json)) {
                return null;
            }
            return JsonSerializer.Deserialize<MountJournal>(json, JournalJsonOptions);
        } catch (Exception exception) when (
            exception is IOException
            || exception is JsonException
            || exception is UnauthorizedAccessException) {
            throw new MountException("Failed to read the mount journal: " + exception.Message, exception);
        }
    }

    private void PersistJournalLocked() {
        if (this.journalPath == null || this.journal == null) {
            return;
        }
        this.SyncPendingJournalLocked();
        try {
            string json = JsonSerializer.Serialize(this.journal, JournalJsonOptions);
            string temporary = this.journalPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, this.journalPath, overwrite: true);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
            throw new MountWriteException(
                MountWriteError.Io,
                "Failed to persist the mount journal: " + exception.Message,
                exception);
        }
    }

    private void PersistOrDeleteJournalLocked() {
        if (this.journalPath == null || this.journal == null) {
            return;
        }
        this.SyncPendingJournalLocked();
        if (this.journal.Commands.Count == 0 && this.journal.PendingFiles.Count == 0) {
            this.DeleteJournalFile();
        } else {
            this.PersistJournalLocked();
        }
    }

    private void SyncPendingJournalLocked() {
        if (this.journal == null) {
            return;
        }
        var entries = new List<MountPendingJournalEntry>();
        if (this.workDirectory != null) {
            foreach (PendingFile pending in this.pendingFiles.Values) {
                if (!pending.Journaled || !pending.Dirty) {
                    continue;
                }
                SplitVirtualPath(pending.VirtualPath, out string parentPath, out string virtualName);
                if (!this.nodes.TryGetValue(parentPath, out MountNode? parent) || !parent.IsDirectory) {
                    continue;
                }
                string folder = GetFolderArchivePath(parent);
                string name = pending.IsReplacement ? pending.TargetArchiveName : virtualName;
                bool replace = pending.IsReplacement;
                if (!replace && this.editSession != null) {
                    ArchiveNode? existing = this.editSession.Tree.FindNode(
                        string.IsNullOrEmpty(folder) ? name : folder + "/" + name);
                    if (existing != null) {
                        replace = this.CanReplaceExisting;
                    }
                }
                entries.Add(new MountPendingJournalEntry {
                    VirtualPath = pending.VirtualPath,
                    Folder = folder,
                    Name = name,
                    Source = Path.GetRelativePath(this.workDirectory, pending.SpoolPath).Replace('\\', '/'),
                    Replace = replace,
                });
            }
        }
        this.journal.PendingFiles = entries;
    }

    private void DeleteJournalFile() {
        if (this.journalPath == null) {
            return;
        }
        try {
            if (File.Exists(this.journalPath)) {
                File.Delete(this.journalPath);
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
        }
    }

    private void CleanupSpoolLocked() {
        if (this.spoolRoot == null || !Directory.Exists(this.spoolRoot)) {
            return;
        }
        var inUse = new HashSet<string>(
            this.pendingFiles.Values.Select(pending => pending.SpoolDirectory),
            StringComparer.OrdinalIgnoreCase);
        foreach (string directory in Directory.EnumerateDirectories(this.spoolRoot)) {
            if (!inUse.Contains(directory)) {
                DeleteDirectorySafe(directory);
            }
        }
    }

    private string CreateSpoolDirectory() {
        string directory = Path.Combine(this.spoolRoot!, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private void ThrowIfWritable() {
        this.ThrowIfStale();
        if (!this.IsWritable) {
            throw new MountWriteException(
                MountWriteError.ReadOnly,
                "The archive is mounted read-only.");
        }
    }

    private void ThrowIfDisposed() {
        if (this.disposed) {
            throw new ObjectDisposedException(nameof(MountSession));
        }
    }

    private void ReleaseWriteLock() {
        FileStream? stream = Interlocked.Exchange(ref this.writeLock, null);
        if (stream != null) {
            try {
                stream.Dispose();
            } catch (Exception) {
            }
        }
    }

    private void rebuildTreeLocked() {
        ArchiveInfo currentInfo = this.editSession != null ? this.editSession.Info : this.info;
        this.info = currentInfo;
        var newNodes = new Dictionary<string, MountNode>(StringComparer.OrdinalIgnoreCase);
        MountNode newRoot = MountTreeBuilder.Build(currentInfo, this.options, this.archiveModifiedUtc, newNodes);
        int nextIndex = newNodes.Values
            .Select(node => node.IndexNumber)
            .DefaultIfEmpty(0)
            .Max() + 1;
        foreach (PendingFile pending in this.pendingFiles.Values.ToArray()) {
            string path = pending.VirtualPath;
            SplitVirtualPath(path, out string parentPath, out string name);
            if (!newNodes.TryGetValue(parentPath, out MountNode? parent) || !parent.IsDirectory) {
                continue;
            }
            if (newNodes.TryGetValue(path, out MountNode? existing)) {
                if (existing.Parent != null) {
                    existing.Parent.RemoveChild(existing);
                }
                newNodes.Remove(path);
            }
            var node = new MountNode(
                name,
                path,
                parent,
                false,
                null,
                nextIndex++,
                pending.ModifiedUtc) {
                PendingFile = pending,
            };
            parent.AddChild(node);
            newNodes[path] = node;
        }
        lock (this.treeSyncRoot) {
            this.nodes = newNodes;
            this.root = newRoot;
        }
    }

    private MountEntry CreateEntry(MountNode node, bool ensureSize, CancellationToken cancellationToken) {
        bool readOnly = !this.IsWritable;
        if (node.IsDirectory) {
            return new MountEntry(
                node.Name,
                node.Path,
                true,
                0,
                node.ModifiedUtc,
                node.IndexNumber,
                readOnly);
        }
        if (node.PendingFile != null) {
            long pendingSize = 0;
            DateTimeOffset modified = node.PendingFile.ModifiedUtc;
            try {
                var fileInfo = new FileInfo(node.PendingFile.SpoolPath);
                if (fileInfo.Exists) {
                    pendingSize = fileInfo.Length;
                    modified = new DateTimeOffset(DateTime.SpecifyKind(fileInfo.LastWriteTimeUtc, DateTimeKind.Utc));
                }
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException) {
            }
            return new MountEntry(
                node.Name,
                node.Path,
                false,
                pendingSize,
                modified,
                node.IndexNumber,
                readOnly);
        }
        long size;
        if (ensureSize) {
            (string path, IDisposable pin) = this.EnsureContentPinned(node, cancellationToken);
            try {
                size = new FileInfo(path).Length;
            } finally {
                pin.Dispose();
            }
            node.KnownSize = size;
        } else {
            size = this.TryGetKnownSize(node) ?? 0;
        }
        return new MountEntry(
            node.Name,
            node.Path,
            false,
            size,
            node.ModifiedUtc,
            node.IndexNumber,
            readOnly);
    }

    private long? TryGetKnownSize(MountNode node) {
        if (node.PendingFile != null) {
            try {
                return new FileInfo(node.PendingFile.SpoolPath).Length;
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException) {
                return null;
            }
        }
        if (node.KnownSize.HasValue) {
            return node.KnownSize;
        }
        if (node.PageIndex == null) {
            return null;
        }
        string key = this.GetCacheKey(node);
        if (this.cache.TryGetExisting(key, out string cachedPath)) {
            try {
                long cachedSize = new FileInfo(cachedPath).Length;
                node.KnownSize = cachedSize;
                return cachedSize;
            } catch (Exception exception) when (
                exception is IOException
                || exception is UnauthorizedAccessException) {
            }
        }
        if (node.Content.Standalone && this.editSession == null) {
            try {
                long? size = this.contentService.TryGetStandalonePageSize(node.PageIndex.Value);
                if (size.HasValue) {
                    node.KnownSize = size;
                    return size;
                }
            } catch (Exception exception) when (
                exception is IOException
                || exception is InvalidOperationException
                || exception is ArgumentException
                || exception is UnauthorizedAccessException
                || exception is InvalidDataException
                || exception is DjVuException) {
                return null;
            }
        }
        return null;
    }

    private (string Path, IDisposable Pin) EnsureContentPinned(MountNode node, CancellationToken cancellationToken) {
        this.ThrowIfStale();
        PendingFile? pending;
        lock (this.writeSyncRoot) {
            pending = node.PendingFile;
        }
        if (pending != null) {
            string spoolPath;
            lock (this.writeSyncRoot) {
                spoolPath = pending.SpoolPath;
            }
            return (spoolPath, NoopDisposable.Instance);
        }
        int pageIndex = node.PageIndex
            ?? throw new InvalidOperationException("The node is not a page.");
        MountContentSpec spec = node.Content;
        string key = this.GetCacheKey(node);
        if (this.cache.TryPinExisting(key, out string existing, out IDisposable existingPin)) {
            return (existing, existingPin);
        }
        this.renderSemaphore.Wait(cancellationToken);
        try {
            ArchiveEditSession? writableSession = this.editSession;
            return this.cache.GetOrCreatePinned(
                key,
                stream => {
                    this.ThrowIfStale();
                    cancellationToken.ThrowIfCancellationRequested();
                    if (spec.Standalone) {
                        if (writableSession != null) {
                            byte[] bytes = writableSession.GetStandalonePageBytes(pageIndex);
                            stream.Write(bytes, 0, bytes.Length);
                        } else {
                            this.contentService.WriteStandalonePage(pageIndex, stream, cancellationToken);
                        }
                    } else {
                        MountImageFormat format = spec.ImageFormat
                            ?? throw new InvalidOperationException("A raster format is required for rendered content.");
                        if (writableSession != null) {
                            writableSession.WriteRenderedPage(
                                pageIndex,
                                stream,
                                format.ToCoreFormat(),
                                spec.Dpi,
                                cancellationToken: cancellationToken);
                        } else {
                            this.contentService.WriteRenderedPage(
                                pageIndex,
                                stream,
                                format.ToCoreFormat(),
                                spec.Dpi,
                                cancellationToken: cancellationToken);
                        }
                    }
                },
                cancellationToken);
        } finally {
            this.renderSemaphore.Release();
        }
    }

    private string GetCacheKey(MountNode node) {
        MountContentSpec spec = node.Content;
        var parts = new List<string> {
            CacheFormatVersion,
            this.ArchivePath,
            this.archiveLength.ToString(System.Globalization.CultureInfo.InvariantCulture),
            this.archiveLastWriteUtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture),
            (node.PageIndex ?? -1).ToString(System.Globalization.CultureInfo.InvariantCulture),
            this.options.View.ToString(),
            spec.Standalone ? "djvu" : (spec.ImageFormat?.ToString() ?? "none"),
            spec.Dpi.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };
        if (this.IsWritable) {
            parts.Add("gen:" + this.writeGeneration.ToString(System.Globalization.CultureInfo.InvariantCulture));
        } else if (spec.Standalone && node.PageIndex.HasValue) {
            string? fingerprint = this.contentService.TryGetStandalonePageFingerprint(node.PageIndex.Value);
            if (!string.IsNullOrEmpty(fingerprint)) {
                parts.Add("src:" + fingerprint);
            }
        }
        return string.Join("|", parts);
    }

    private MountNode? ResolveNode(string path) {
        MountNode currentRoot;
        Dictionary<string, MountNode> currentNodes;
        lock (this.treeSyncRoot) {
            currentRoot = this.root;
            currentNodes = this.nodes;
        }
        if (string.IsNullOrWhiteSpace(path)) {
            return currentRoot;
        }
        string normalized = path.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0) {
            return currentRoot;
        }
        foreach (string segment in normalized.Split('/')) {
            if (segment.Length == 0 || segment == "." || segment == "..") {
                return null;
            }
        }
        return currentNodes.TryGetValue(normalized, out MountNode? node) ? node : null;
    }

    private static string NormalizeVirtualPath(string path, bool allowRoot) {
        if (path == null) {
            throw new ArgumentNullException(nameof(path));
        }
        string normalized = path.Replace('\\', '/').Trim('/');
        if (normalized.Length == 0) {
            if (allowRoot) {
                return "";
            }
            throw new MountWriteException(MountWriteError.InvalidName, "A non-empty path is required.");
        }
        foreach (string segment in normalized.Split('/')) {
            if (segment.Length == 0 || segment == "." || segment == "..") {
                throw new MountWriteException(MountWriteError.InvalidName, "The path is not valid: " + path);
            }
        }
        return normalized;
    }

    private static void SplitVirtualPath(string path, out string parentPath, out string name) {
        int slash = path.LastIndexOf('/');
        if (slash < 0) {
            parentPath = "";
            name = path;
        } else {
            parentPath = path.Substring(0, slash);
            name = path.Substring(slash + 1);
        }
    }

    private static string GetFolderArchivePath(MountNode node) {
        if (node.ArchiveNode is ArchiveFolder folder) {
            return folder.Path;
        }
        throw new MountWriteException(MountWriteError.NotSupported, "The folder cannot be modified: " + node.Path);
    }

    private static string CombineArchivePath(string parent, string name) {
        return string.IsNullOrEmpty(parent) ? name : parent + "/" + name;
    }

    private static bool IsSafeArchiveFileName(string name) {
        if (string.IsNullOrWhiteSpace(name)
            || name.IndexOf('/') >= 0
            || name.IndexOf('\\') >= 0
            || name == "."
            || name == "..") {
            return false;
        }
        if (OperatingSystem.IsWindows()) {
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) {
                return false;
            }
            string baseName = name.Split('.')[0];
            if (baseName.Equals("CON", StringComparison.OrdinalIgnoreCase)
                || baseName.Equals("PRN", StringComparison.OrdinalIgnoreCase)
                || baseName.Equals("AUX", StringComparison.OrdinalIgnoreCase)
                || baseName.Equals("NUL", StringComparison.OrdinalIgnoreCase)) {
                return false;
            }
        }
        return true;
    }

    private static void DeleteDirectorySafe(string? directory) {
        if (string.IsNullOrWhiteSpace(directory)) {
            return;
        }
        try {
            if (Directory.Exists(directory)) {
                Directory.Delete(directory, recursive: true);
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
        }
    }

    private static string GetCanonicalLockKey(string path) {
        string full = Path.GetFullPath(path);
        try {
            FileSystemInfo? target = File.ResolveLinkTarget(full, returnFinalTarget: true);
            if (target != null) {
                full = Path.GetFullPath(target.FullName);
            }
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is NotSupportedException) {
        }
        return OperatingSystem.IsWindows() ? full.ToUpperInvariant() : full;
    }

    private static string ComputeStableHash(string value) {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return Convert.ToHexString(hash).ToLowerInvariant().Substring(0, 24);
    }

    private sealed class NoopDisposable : IDisposable {

        public static readonly NoopDisposable Instance = new();

        public void Dispose() {
        }
    }
}
