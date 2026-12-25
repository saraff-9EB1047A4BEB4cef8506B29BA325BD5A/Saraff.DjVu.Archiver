using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Exporting;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using Saraff.DjVu.Native;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class VirtualFileSystemTests {

    [Fact]
    public void NameSanitizer_ReplacesInvalidCharactersAndReservedNames() {
        Assert.Equal("a_b_c_", VfsNameSanitizer.Sanitize("a:b?c*"));
        Assert.Equal("_CON", VfsNameSanitizer.Sanitize("CON"));
        Assert.Equal("_nul.txt", VfsNameSanitizer.Sanitize("nul.txt"));
        Assert.Equal("name", VfsNameSanitizer.Sanitize("name..."));
        Assert.Equal("_", VfsNameSanitizer.Sanitize(" . "));
    }

    [Fact]
    public void NameSanitizer_MakeUniqueHandlesCaseInsensitiveCollisions() {
        var used = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Page.djvu", VfsNameSanitizer.MakeUnique("Page.djvu", used));
        Assert.Equal("page (2).djvu", VfsNameSanitizer.MakeUnique("page.djvu", used));
        Assert.Equal("PAGE (3).djvu", VfsNameSanitizer.MakeUnique("PAGE.djvu", used));
    }

    [Fact]
    public void NameSanitizer_MakeUnique_KeepsSuffixForMaximumLengthNames() {
        var used = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string first = new string('a', 251) + ".txt";
        Assert.Equal(255, first.Length);
        Assert.Equal(first, VfsNameSanitizer.MakeUnique(first, used));
        string second = VfsNameSanitizer.MakeUnique(first, used);
        Assert.True(second.Length <= 255);
        Assert.EndsWith(" (2).txt", second);
        string third = VfsNameSanitizer.MakeUnique(first, used);
        Assert.True(third.Length <= 255);
        Assert.EndsWith(" (3).txt", third);
    }

    [Fact]
    public void MountOptions_ValidatesViewsAndRequiresUserParameters() {
        Assert.Throws<ArgumentException>(() => new MountOptions {
            ArchivePath = "a.djvu",
            View = MountView.Rendered,
            Dpi = 150,
        }.Validate());
        Assert.Throws<ArgumentException>(() => new MountOptions {
            ArchivePath = "a.djvu",
            View = MountView.Rendered,
            Format = MountImageFormat.Png,
        }.Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new MountOptions {
            ArchivePath = "a.djvu",
            View = MountView.Original,
            Dpi = 10,
        }.Validate());
        new MountOptions { ArchivePath = "a.djvu" }.Validate();
    }

    [Fact]
    public void MountService_UnavailableDriverReportsAvailability() {
        using var temp = new TempDirectory();
        using var service = new MountService(
            new UnsupportedMountDriver("Install WinFsp."),
            Path.Combine(temp.Root, "state"));
        MountAvailability availability = service.GetAvailability();
        Assert.False(availability.IsSupported);
        MountUnavailableException error = Assert.Throws<MountUnavailableException>(() => service.Mount(new MountOptions {
            ArchivePath = Path.Combine(temp.Root, "missing.djvu"),
        }));
        Assert.Contains("WinFsp", error.Message);
        Assert.Empty(service.List());
    }

    [SkippableFact]
    public void DjVuView_ExposesTreeAndLazyStandalonePages() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 2);
        string cache = Path.Combine(temp.Root, "cache");
        ArchiveInfo info = ArchiveInspector.Read(archive);
        using var session = new MountSession(info, new MountOptions {
            ArchivePath = archive,
            CacheDirectory = cache,
            View = MountView.DjVu,
        });
        MountNode? folder = session.FindNode("input");
        Assert.NotNull(folder);
        Assert.True(folder!.IsDirectory);
        Assert.Equal(
            new[] { "page-1.png.djvu", "page-2.png.djvu" },
            folder.Children.Select(child => child.Name).ToArray());
        Assert.Empty(Directory.GetFiles(cache));

        MountEntry first = session.GetEntry(folder.Children[0], ensureSize: false);
        Assert.True(first.Size > 4);
        Assert.Empty(Directory.GetFiles(cache));

        using PageLease lease = session.OpenPage(folder.Children[0]);
        Assert.Equal(first.Size, lease.Length);
        byte[] header = new byte[4];
        Assert.Equal(4, lease.Read(0, header));
        Assert.Equal(new byte[] { 0x41, 0x54, 0x26, 0x54 }, header);
        byte[] all = new byte[lease.Length];
        Assert.Equal(all.Length, lease.Read(0, all));
        Assert.True(Directory.GetFiles(cache).Length > 0);
        Assert.NotEmpty(all);
    }

    [SkippableFact]
    public void OriginalAndRenderedViews_UseUserSelectedFormatAndDpi() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        ArchiveInfo info = ArchiveInspector.Read(archive);

        using (var rendered = new MountSession(info, new MountOptions {
            ArchivePath = archive,
            CacheDirectory = Path.Combine(temp.Root, "cache-rendered"),
            View = MountView.Rendered,
            Format = MountImageFormat.Png,
            Dpi = 100,
        })) {
            MountNode page = rendered.FindNode("input/page-1.png")!;
            Assert.NotNull(page);
            using PageLease lease = rendered.OpenPage(page);
            Assert.True(lease.Length > 8);
            byte[] signature = new byte[8];
            Assert.Equal(8, lease.Read(0, signature));
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, signature);
        }

        using (var original = new MountSession(info, new MountOptions {
            ArchivePath = archive,
            CacheDirectory = Path.Combine(temp.Root, "cache-original"),
            View = MountView.Original,
            Dpi = 100,
        })) {
            MountNode page = original.FindNode("input/page-1.png")!;
            Assert.NotNull(page);
            MountEntry entry = original.GetEntry(page, ensureSize: true);
            Assert.True(entry.Size > 8);
        }
    }

    [SkippableFact]
    public void ArchiveChange_MarksMountStaleAndRequiresRemount() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        ArchiveInfo info = ArchiveInspector.Read(archive);
        using var session = new MountSession(info, new MountOptions {
            ArchivePath = archive,
            CacheDirectory = Path.Combine(temp.Root, "cache"),
        });
        MountNode page = session.FindNode("input/page-1.png.djvu")!;
        using PageLease lease = session.OpenPage(page);
        Assert.False(session.IsStale);

        File.AppendAllText(archive, "changed");

        Assert.True(session.IsStale);
        Assert.Throws<MountStaleException>(() => session.FindNode("input"));
        byte[] buffer = new byte[4];
        Assert.Throws<MountStaleException>(() => lease.Read(0, buffer));
    }

    [SkippableFact]
    public async Task MountService_UnmountThroughAnotherServiceUsesControlChannel() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string stateDirectory = Path.Combine(temp.Root, "state");
        string cacheDirectory = Path.Combine(temp.Root, "cache");
        using var owner = new MountService(new FakeDriver(), stateDirectory);
        using var other = new MountService(new FakeDriver(), stateDirectory);
        using MountLease lease = owner.Mount(new MountOptions {
            ArchivePath = archive,
            MountPoint = "FAKE:",
            CacheDirectory = cacheDirectory,
        });
        Assert.Equal("FAKE:", lease.MountPoint);
        MountStatus ownerStatus = Assert.Single(owner.List());
        Assert.True(ownerStatus.IsReadOnly);
        Assert.False(ownerStatus.IsStale);
        Assert.NotNull(ownerStatus.ControlEndpoint);
        Assert.NotEmpty(ownerStatus.ControlToken!);

        bool unmounted = await other.UnmountAsync("FAKE:");
        Assert.True(unmounted);
        await lease.WaitForTerminationAsync(CancellationToken.None);
        Assert.Empty(owner.List());
        Assert.Empty(other.List());
    }

    [SkippableFact]
    public async Task MountService_UnmountAcceptsRelativeArchivePath() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, archive);
        using var service = new MountService(
            new FakeDriver(),
            Path.Combine(temp.Root, "state"),
            enableControlServer: false);
        using MountLease lease = service.Mount(new MountOptions {
            ArchivePath = archive,
            MountPoint = "FAKE:",
            CacheDirectory = Path.Combine(temp.Root, "cache"),
        });

        Assert.NotNull(service.GetStatus(relative));
        Assert.True(await service.UnmountAsync(relative));
        Assert.Empty(service.List());
    }

    [Fact]
    public void MountRegistry_ConcurrentInstancesPreserveAllEntries() {
        using var temp = new TempDirectory();
        string stateDirectory = Path.Combine(temp.Root, "state");
        var entries = Enumerable.Range(0, 24)
            .Select(index => new MountStatus {
                ArchivePath = Path.Combine(temp.Root, "archive-" + index + ".djvu"),
                MountPoint = "M" + index + ":",
                ProcessId = Environment.ProcessId,
                ProcessStartUtcTicks = 0,
            })
            .ToArray();

        Parallel.For(0, entries.Length, index => {
            var registry = new MountRegistry(stateDirectory);
            registry.Add(entries[index]);
        });

        var loaded = new MountRegistry(stateDirectory).Load();
        Assert.Equal(entries.Length, loaded.Count);
        Assert.Equal(
            entries.Select(entry => entry.MountPoint).OrderBy(value => value).ToArray(),
            loaded.Select(entry => entry.MountPoint).OrderBy(value => value).ToArray());
    }

    [Fact]
    public void WinFspMountPoint_RequiresNonExistingDirectory() {
        if (!OperatingSystem.IsWindows()) {
            return;
        }
        using var temp = new TempDirectory();
        string parent = Path.Combine(temp.Root, "parent");
        Directory.CreateDirectory(parent);
        string leaf = Path.Combine(parent, "mount");
        Assert.Equal(leaf, Saraff.DjVu.Archiver.Mounting.Windows.WinFspMountDriver.ResolveMountPoint(leaf));
        Assert.False(Directory.Exists(leaf));

        Directory.CreateDirectory(leaf);
        Assert.Throws<Saraff.DjVu.Archiver.VirtualFileSystem.MountException>(
            () => Saraff.DjVu.Archiver.Mounting.Windows.WinFspMountDriver.ResolveMountPoint(leaf));
    }

    [SkippableFact]
    public void MountRegistry_PersistsStateAndSkipsDeadProcesses() {
        RequireNative();
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string stateDirectory = Path.Combine(temp.Root, "state");
        using var service = new MountService(new FakeDriver(), stateDirectory, enableControlServer: false);
        using MountLease lease = service.Mount(new MountOptions {
            ArchivePath = archive,
            MountPoint = "FAKE:",
            CacheDirectory = Path.Combine(temp.Root, "cache"),
        });
        var registry = new MountRegistry(stateDirectory);
        MountStatus stored = Assert.Single(registry.Load());
        Assert.Equal("FAKE:", stored.MountPoint);
        Assert.Equal(archive, stored.ArchivePath);
        Assert.Equal(stored.ProcessId, Environment.ProcessId);

        registry.Save(new[] {
            stored,
            stored with { MountPoint = "DEAD:", ProcessId = int.MaxValue, ProcessStartUtcTicks = 0 },
        });
        Assert.Equal("FAKE:", Assert.Single(service.List()).MountPoint);
        Assert.DoesNotContain(registry.Load(), entry => entry.MountPoint == "DEAD:");
    }

    private static void RequireNative() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
    }

    private sealed class FakeDriver : IMountDriver {

        public string Name => "fake";

        public MountAvailability GetAvailability() => new(true, this.Name, "Fake in-memory mount.");

        public IMountedVolume Mount(
            MountSession session,
            string? mountPoint,
            CancellationToken cancellationToken = default) {

            return new FakeVolume(mountPoint ?? "FAKE:");
        }
    }

    private sealed class FakeVolume : IMountedVolume {

        private readonly TaskCompletionSource<bool> terminated = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public FakeVolume(string mountPoint) {
            this.MountPoint = mountPoint;
        }

        public string MountPoint { get; }

        public bool IsReadOnly => true;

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
}
