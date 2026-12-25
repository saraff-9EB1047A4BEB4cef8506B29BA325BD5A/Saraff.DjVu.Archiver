using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.Cli;
using Saraff.DjVu.Archiver.Composition;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Archiver.VirtualFileSystem;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Tests;

[Collection("Cli")]
public sealed class MountCliTests {

    [Fact]
    public void Mount_RejectsInvalidWriteAndDetachOptionsBeforeContainerCreation() {
        using var services = new CliServices(
            () => throw new InvalidOperationException("Container must not be created for validation errors."));
        var application = new CliApplication(services);

        (int writableViewCode, _, string writableViewError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--writable", "--view", "rendered", "--format", "png", "--dpi", "150",
        });
        (int deleteCode, _, string deleteError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--allow-delete",
        });
        (int detachCode, _, string detachError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--detach",
        });
        (int formatCode, _, string formatError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--view", "rendered", "--dpi", "150",
        });
        (int dpiCode, _, string dpiError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--view", "original",
        });
        (int readOnlyConflictCode, _, string readOnlyConflictError) = RunCli(application, new[] {
            "mount", "archive.djvu", "--writable", "--dpi", "100", "--readonly",
        });

        Assert.Equal(2, writableViewCode);
        Assert.Contains("original", writableViewError);
        Assert.Equal(2, deleteCode);
        Assert.Contains("--writable", deleteError);
        Assert.Equal(2, detachCode);
        Assert.Contains("--detach", detachError);
        Assert.Equal(2, formatCode);
        Assert.Contains("--format", formatError);
        Assert.Equal(2, dpiCode);
        Assert.Contains("--dpi", dpiError);
        Assert.Equal(2, readOnlyConflictCode);
        Assert.Contains("--readonly", readOnlyConflictError);
    }

    [Fact]
    public void StartupRequest_ParsesMountArguments() {
        using var temp = new TempDirectory();
        string archive = temp.CreateFile("book.djvu");

        var separate = Saraff.DjVu.Archiver.App.Services.StartupRequest.Parse(new[] { "--mount", archive });
        var inline = Saraff.DjVu.Archiver.App.Services.StartupRequest.Parse(new[] { "--mount=" + archive });

        Assert.Equal(Path.GetFullPath(archive), Path.GetFullPath(separate.ArchivePath!));
        Assert.True(separate.MountRequested);
        Assert.Equal(Path.GetFullPath(archive), Path.GetFullPath(inline.ArchivePath!));
        Assert.True(inline.MountRequested);
    }

    [SkippableFact]
    public async Task Mount_WritableForegroundCommand_UsesOriginalView() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(Saraff.DjVu.Native.NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string stateDirectory = Path.Combine(temp.Root, "state");
        using var mountService = new MountService(
            new FakeMountDriver(),
            stateDirectory,
            enableControlServer: false);
        using var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = Path.Combine(temp.Root, "profiles.json"),
            OverrideServices = services => services.RegisterInstance<MountService>(mountService),
        });
        using var cliServices = new CliServices(container);
        var application = new CliApplication(cliServices);
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        Task<int> run;
        try {
            run = Task.Run(() => application.MainCore(new[] {
                "mount", archive, "--writable", "--dpi", "100",
                "--mountpoint", "FAKE:", "--cache", Path.Combine(temp.Root, "cache"),
            }));
            MountStatus? status = null;
            for (int attempt = 0; attempt < 100 && status == null; attempt++) {
                await Task.Delay(50);
                status = mountService.GetStatus("FAKE:");
            }
            Assert.NotNull(status);
            Assert.False(status!.IsReadOnly);
            Assert.Equal("original", status.View);
            Assert.True(await mountService.UnmountAsync("FAKE:"));
            int code = await run.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, code);
        } finally {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
        Assert.Contains("read-write", output.ToString());
        Assert.DoesNotContain("Ошибка", error.ToString());
    }

    [SkippableFact]
    public async Task Mount_ForegroundCommand_MountsAndUnmountsExternally() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(Saraff.DjVu.Native.NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");
        using var temp = new TempDirectory();
        string archive = Stage4EditSessionTests.CreateBundledArchive(temp, 1);
        string stateDirectory = Path.Combine(temp.Root, "state");
        using var mountService = new MountService(
            new FakeMountDriver(),
            stateDirectory,
            enableControlServer: false);
        using var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = Path.Combine(temp.Root, "profiles.json"),
            OverrideServices = services => services.RegisterInstance<MountService>(mountService),
        });
        using var cliServices = new CliServices(container);
        var application = new CliApplication(cliServices);
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        Task<int> run;
        try {
            run = Task.Run(() => application.MainCore(new[] {
                "mount", archive, "--mountpoint", "FAKE:", "--cache", Path.Combine(temp.Root, "cache"),
            }));
            MountStatus? status = null;
            for (int attempt = 0; attempt < 100 && status == null; attempt++) {
                await Task.Delay(50);
                status = mountService.GetStatus("FAKE:");
            }
            Assert.NotNull(status);
            Assert.True(await mountService.UnmountAsync("FAKE:"));
            int code = await run.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(0, code);
        } finally {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
        Assert.Contains("Смонтировано", output.ToString());
        Assert.DoesNotContain("Ошибка", error.ToString());
    }

    private static (int Code, string Output, string Error) RunCli(CliApplication application, string[] args) {
        TextWriter oldOut = Console.Out;
        TextWriter oldError = Console.Error;
        var output = new StringWriter();
        var error = new StringWriter();
        Console.SetOut(output);
        Console.SetError(error);
        try {
            int code = application.MainCore(args);
            return (code, output.ToString(), error.ToString());
        } finally {
            Console.SetOut(oldOut);
            Console.SetError(oldError);
        }
    }

    private sealed class FakeMountDriver : IMountDriver {

        public string Name => "fake";

        public MountAvailability GetAvailability() => new(true, this.Name, "Fake mount driver.");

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
