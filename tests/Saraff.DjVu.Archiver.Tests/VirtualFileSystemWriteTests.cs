using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class VirtualFileSystemWriteTests {

    [Fact]
    public void WriteOptions_RequireOriginalViewAndAllowDeleteRequiresWritable() {
        Assert.Throws<ArgumentException>(() => new MountOptions {
            ArchivePath = "a.djvu",
            Writable = true,
            View = MountView.DjVu,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new MountOptions {
            ArchivePath = "a.djvu",
            AllowDelete = true,
        }.Validate());
        new MountOptions {
            ArchivePath = "a.djvu",
            Writable = true,
            View = MountView.Original,
            Dpi = 150,
        }.Validate();
    }

    [SkippableFact]
    public void Writable_CreateFolderAndAddPage_PersistsAfterFlush() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        using (var session = new MountSession(ArchiveInspector.Read(archive), CreateOptions(archive, temp, work))) {
            Assert.True(session.IsWritable);
            MountEntry folderEntry = session.CreateDirectory("new");
            Assert.True(folderEntry.IsDirectory);
            Assert.False(folderEntry.IsReadOnly);
            Assert.NotNull(session.FindNode("new"));

            byte[] png = CreatePngBytes("ADDED");
            using (MountWriteLease lease = session.CreateFile("new/added.png")) {
                Assert.NotNull(lease);
                lease.Write(0, png);
                Assert.Equal(png.Length, lease.Length);
            }

            MountNode? added = session.FindNode("new/added.png");
            Assert.NotNull(added);
            MountEntry entry = session.GetEntry(added!, ensureSize: true);
            Assert.True(entry.Size > 0);
            Assert.False(entry.IsReadOnly);

            session.Flush();
            Assert.Null(session.LastWriteError);
            Assert.False(Directory.Exists(Path.Combine(work)) && Directory.EnumerateFiles(work, "journal.json", SearchOption.AllDirectories).Any());
        }

        ArchiveInfo reopened = ArchiveInspector.Read(archive);
        Assert.Equal(2, reopened.PageCount);
        Assert.NotNull(reopened.Tree.FindPage("new/added.png"));
    }

    [SkippableFact]
    public void Writable_ReplaceExistingPage_RespectsConflictPolicy() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        byte[] originalPage;
        using (var content = new ArchivePageContentService(ArchiveInspector.Read(archive))) {
            originalPage = ReadAll(content, 0);
        }

        using (var session = new MountSession(ArchiveInspector.Read(archive), CreateOptions(archive, temp, work))) {
            MountWriteException error = Assert.Throws<MountWriteException>(
                () => session.OpenWriteFile("input/page-1.png", overwrite: true, truncate: true));
            Assert.Equal(MountWriteError.Conflict, error.Code);
            MountWriteException openError = Assert.Throws<MountWriteException>(
                () => session.OpenWriteFile("input/page-1.png", overwrite: false, truncate: false));
            Assert.Equal(MountWriteError.Conflict, openError.Code);
        }

        var replaceOptions = CreateOptions(archive, temp, work) with {
            ConflictPolicy = MountConflictPolicy.Replace,
        };
        using (var session = new MountSession(ArchiveInspector.Read(archive), replaceOptions)) {
            byte[] png = CreatePngBytes("REPLACED");
            using (MountWriteLease lease = session.OpenWriteFile("input/page-1.png", overwrite: true, truncate: true)) {
                lease.Write(0, png);
            }
            MountNode? node = session.FindNode("input/page-1.png");
            Assert.NotNull(node);
            Assert.True(session.GetEntry(node!, ensureSize: true).Size > 0);
            session.Flush();
            Assert.Equal(1, ArchiveInspector.Read(archive).PageCount);
        }

        using var updated = new ArchivePageContentService(ArchiveInspector.Read(archive));
        byte[] newPage = ReadAll(updated, 0);
        Assert.False(originalPage.AsSpan().SequenceEqual(newPage));
    }

    [SkippableFact]
    public void Writable_RenameMoveAndDelete_UpdatesArchive() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        byte[] png = CreatePngBytes("MOVED");

        using (var session = new MountSession(
            ArchiveInspector.Read(archive),
            CreateOptions(archive, temp, work) with { AllowDelete = true })) {
            session.CreateDirectory("a");
            session.CreateDirectory("b");
            using (MountWriteLease lease = session.CreateFile("a/file.png")) {
                lease.Write(0, png);
            }
            session.Rename("a/file.png", "a/renamed.png");
            Assert.Null(session.FindNode("a/file.png"));
            Assert.NotNull(session.FindNode("a/renamed.png"));
            session.Rename("a/renamed.png", "b/renamed.png");
            Assert.Null(session.FindNode("a/renamed.png"));
            Assert.NotNull(session.FindNode("b/renamed.png"));
            session.Delete("a");
            Assert.Null(session.FindNode("a"));
            session.Delete("b/renamed.png");
            Assert.Null(session.FindNode("b/renamed.png"));
            session.Flush();
        }

        ArchiveInfo reopened = ArchiveInspector.Read(archive);
        Assert.Equal(1, reopened.PageCount);
        Assert.Null(reopened.Tree.FindFolder("a"));
        Assert.NotNull(reopened.Tree.FindFolder("b"));
        Assert.Empty(reopened.Tree.FindFolder("b")!.Children);
    }

    [SkippableFact]
    public void Writable_DeleteWithoutAllowDelete_IsDenied() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        using var session = new MountSession(
            ArchiveInspector.Read(archive),
            CreateOptions(archive, temp, Path.Combine(temp.Root, "work")));
        MountWriteException error = Assert.Throws<MountWriteException>(
            () => session.Delete("input/page-1.png"));
        Assert.Equal(MountWriteError.AccessDenied, error.Code);
    }

    [SkippableFact]
    public void Writable_ConcurrentWriteMount_IsRejected() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        MountOptions options = CreateOptions(archive, temp, work);
        using var first = new MountSession(ArchiveInspector.Read(archive), options);
        Assert.Throws<MountException>(() => new MountSession(ArchiveInspector.Read(archive), options));
        first.CreateDirectory("temp");
        first.Flush();
    }

    [SkippableFact]
    public void Writable_FailedReplacementRename_PreservesExistingTarget() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 3);
        string work = Path.Combine(temp.Root, "work");
        using var session = new MountSession(
            ArchiveInspector.Read(archive),
            CreateOptions(archive, temp, work) with {
                AllowDelete = true,
                ConflictPolicy = MountConflictPolicy.Replace,
            });
        session.CreateDirectory("a");
        session.CreateDirectory("b");
        session.Rename("input/page-1.png", "a/book.png");
        session.Rename("input/page-2.png", "b/other.png");
        session.Rename("input/page-3.png", "b/book.png");

        MountWriteException error = Assert.Throws<MountWriteException>(
            () => session.Rename("a/book.png", "b/other.png", replaceIfExists: true));

        Assert.Equal(MountWriteError.Conflict, error.Code);
        Assert.NotNull(session.FindNode("a/book.png"));
        Assert.NotNull(session.FindNode("b/book.png"));
        Assert.NotNull(session.FindNode("b/other.png"));
        session.Flush();
        ArchiveInfo reopened = ArchiveInspector.Read(archive);
        Assert.NotNull(reopened.Tree.FindPage("a/book.png"));
        Assert.NotNull(reopened.Tree.FindPage("b/book.png"));
        Assert.NotNull(reopened.Tree.FindPage("b/other.png"));
    }

    [SkippableFact]
    public void Writable_ReplaceRename_RequiresConflictReplacePolicy() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string work = Path.Combine(temp.Root, "work");
        using var session = new MountSession(
            ArchiveInspector.Read(archive),
            CreateOptions(archive, temp, work));
        session.CreateDirectory("a");
        session.CreateDirectory("b");
        session.Rename("input/page-1.png", "a/source.png");
        session.Rename("input/page-2.png", "b/target.png");

        MountWriteException error = Assert.Throws<MountWriteException>(
            () => session.Rename("a/source.png", "b/target.png", replaceIfExists: true));

        Assert.Equal(MountWriteError.Conflict, error.Code);
        Assert.NotNull(session.FindNode("a/source.png"));
        Assert.NotNull(session.FindNode("b/target.png"));
    }

    [SkippableFact]
    public void Writable_RenamePendingOverPending_PreservesSource() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        using var session = new MountSession(
            ArchiveInspector.Read(archive),
            CreateOptions(archive, temp, work));
        using (MountWriteLease first = session.CreateFile("first.png")) {
            first.Write(0, System.Text.Encoding.UTF8.GetBytes("not an image"));
        }
        Assert.NotNull(session.LastWriteError);
        using (MountWriteLease second = session.CreateFile("second.png")) {
            second.Write(0, System.Text.Encoding.UTF8.GetBytes("not an image either"));
        }
        Assert.NotNull(session.FindNode("first.png"));
        Assert.NotNull(session.FindNode("second.png"));

        session.Rename("first.png", "second.png", replaceIfExists: true);

        Assert.Null(session.FindNode("first.png"));
        MountNode? renamed = session.FindNode("second.png");
        Assert.NotNull(renamed);
        Assert.NotNull(renamed!.PendingFile);
    }

    [SkippableFact]
    public void Writable_FlushWhileOpen_PersistsImportForRecovery() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        MountOptions options = CreateOptions(archive, temp, work);
        byte[] png = CreatePngBytes("FLUSHED");

        var crashed = new MountSession(ArchiveInspector.Read(archive), options);
        MountWriteLease lease = crashed.CreateFile("flushed.png");
        lease.Write(0, png);
        lease.Flush();
        crashed.AbandonForRecoveryTest();
        lease.Dispose();

        using (var recovered = new MountSession(ArchiveInspector.Read(archive), options)) {
            Assert.NotNull(recovered.FindNode("flushed.png"));
            recovered.Flush();
        }
        ArchiveInfo reopened = ArchiveInspector.Read(archive);
        Assert.NotNull(reopened.Tree.FindPage("flushed.png"));
    }

    [SkippableFact]
    public void Writable_JournalsAndRecoversPendingChangesAfterCrash() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        MountOptions options = CreateOptions(archive, temp, work);
        byte[] png = CreatePngBytes("JOURNAL");

        var crashed = new MountSession(ArchiveInspector.Read(archive), options);
        crashed.CreateDirectory("journaldir");
        using (MountWriteLease lease = crashed.CreateFile("journaldir/page.png")) {
            lease.Write(0, png);
        }
        Assert.Contains(
            Directory.EnumerateFiles(work, "journal.json", SearchOption.AllDirectories),
            _ => true);
        crashed.AbandonForRecoveryTest();

        using (var recovered = new MountSession(ArchiveInspector.Read(archive), options)) {
            Assert.NotNull(recovered.FindNode("journaldir"));
            Assert.NotNull(recovered.FindNode("journaldir/page.png"));
            recovered.Flush();
        }
        ArchiveInfo reopened = ArchiveInspector.Read(archive);
        Assert.NotNull(reopened.Tree.FindPage("journaldir/page.png"));
        Assert.False(Directory.EnumerateFiles(work, "journal.json", SearchOption.AllDirectories).Any());
    }

    [SkippableFact]
    public void Writable_ExternalArchiveChange_BlocksSaveAndPreservesJournal() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        MountOptions options = CreateOptions(archive, temp, work);
        var session = new MountSession(ArchiveInspector.Read(archive), options);
        session.CreateDirectory("changed");
        File.AppendAllText(archive, "external");
        MountWriteException error = Assert.Throws<MountWriteException>(() => session.Flush());
        Assert.Equal(MountWriteError.Stale, error.Code);
        Assert.True(session.IsStale);
        Assert.Contains(
            Directory.EnumerateFiles(work, "journal.json", SearchOption.AllDirectories),
            _ => true);
        session.AbandonForRecoveryTest();
    }

    [SkippableFact]
    public async Task Writable_AutoSaveUpdatesRegistryIdentityForOtherProcesses() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string work = Path.Combine(temp.Root, "work");
        string state = Path.Combine(temp.Root, "state");
        MountSession? mountedSession = null;
        using var owner = new MountService(
            new CapturingMountDriver(session => mountedSession = session),
            state,
            enableControlServer: false);
        using MountLease lease = owner.Mount(new MountOptions {
            ArchivePath = archive,
            MountPoint = "FAKE:",
            View = MountView.Original,
            Dpi = 100,
            Writable = true,
            WorkDirectory = work,
            CacheDirectory = Path.Combine(temp.Root, "cache"),
            AutoSaveDelay = TimeSpan.FromMilliseconds(50),
        });
        Assert.NotNull(mountedSession);
        long originalLength = new FileInfo(archive).Length;
        mountedSession!.CreateDirectory("autosaved");

        using var observer = new MountService(
            new UnsupportedMountDriver(),
            state,
            enableControlServer: false);
        MountStatus? status = null;
        for (int attempt = 0; attempt < 100; attempt++) {
            await Task.Delay(50);
            status = observer.List().SingleOrDefault(item => item.MountPoint == "FAKE:");
            if (status != null
                && status.ArchiveLength == new FileInfo(archive).Length
                && status.ArchiveLength != originalLength
                && !status.IsStale) {
                break;
            }
        }
        Assert.NotNull(status);
        Assert.NotEqual(originalLength, new FileInfo(archive).Length);
        Assert.Equal(new FileInfo(archive).Length, status!.ArchiveLength);
        Assert.False(status.IsStale);
    }

    private static MountOptions CreateOptions(string archive, TempDirectory temp, string work) {
        return new MountOptions {
            ArchivePath = archive,
            View = MountView.Original,
            Dpi = 100,
            Writable = true,
            WorkDirectory = work,
            CacheDirectory = Path.Combine(temp.Root, "cache"),
            AutoSaveDelay = TimeSpan.Zero,
        };
    }

    private static byte[] CreatePngBytes(string text) {
        using var bitmap = new SKBitmap(64, 48);
        using (var canvas = new SKCanvas(bitmap)) {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Black, TextSize = 14 };
            canvas.DrawText(text, 4, 28, paint);
        }
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] ReadAll(ArchivePageContentService content, int pageIndex) {
        using var stream = new MemoryStream();
        content.WriteStandalonePage(pageIndex, stream);
        return stream.ToArray();
    }

    private sealed class CapturingMountDriver : IMountDriver {

        private readonly Action<MountSession> onMount;

        public CapturingMountDriver(Action<MountSession> onMount) {
            this.onMount = onMount;
        }

        public string Name => "capturing";

        public MountAvailability GetAvailability() => new(true, this.Name, "Capturing mount driver.");

        public IMountedVolume Mount(
            MountSession session,
            string? mountPoint,
            CancellationToken cancellationToken = default) {
            this.onMount(session);
            return new FakeVolume(mountPoint ?? "FAKE:");
        }
    }

    private sealed class FakeVolume : IMountedVolume {

        private readonly TaskCompletionSource<bool> terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeVolume(string mountPoint) {
            this.MountPoint = mountPoint;
        }

        public string MountPoint { get; }

        public bool IsReadOnly => false;

        public Task WaitForTerminationAsync(CancellationToken cancellationToken = default) {
            return this.terminated.Task.WaitAsync(cancellationToken);
        }

        public Task UnmountAsync(CancellationToken cancellationToken = default) {
            this.terminated.TrySetResult(true);
            return Task.CompletedTask;
        }

        public void Dispose() {
            this.terminated.TrySetResult(true);
        }
    }

    private static void RequireNative() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
    }
}
