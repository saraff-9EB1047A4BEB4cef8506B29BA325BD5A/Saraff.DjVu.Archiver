using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.IoC;
using Saraff.DjVu.Archiver.Archives;
using Saraff.DjVu.Archiver.Import;
using Saraff.DjVu.Archiver.Runtime;
using Saraff.DjVu.Native;
using SkiaSharp;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class Stage4EditSessionTests {

    [SkippableFact]
    public void Session_BatchesMutationsAndSavesOnce() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 3);
        ArchiveCreationOptions options = CreateOptions();
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");

        ArchiveInfo before = ArchiveInspector.Read(archive);
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        Assert.False(session.HasUnsavedChanges);
        session.Rename("input/page-1.png", "cover.png");
        session.CreateFolder("input/folder");
        session.Move("input/page-2.png", "input/folder");
        session.AddPages(new[] { added }, "input/folder", options: options);
        session.Remove("input/page-3.png");

        Assert.True(session.HasUnsavedChanges);
        Assert.Equal(
            new[] { "input/folder/page-2.png", "input/folder/added.png", "input/cover.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.Equal(3, session.Info.PageCount);
        ArchiveInfo onDiskBeforeSave = ArchiveInspector.Read(archive);
        Assert.Equal(before.PageCount, onDiskBeforeSave.PageCount);
        Assert.NotNull(onDiskBeforeSave.Tree.FindPage("input/page-1.png"));
        Assert.Null(onDiskBeforeSave.Tree.FindPage("input/cover.png"));

        ArchiveEditResult result = session.Save(options);

        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(3, result.PageCount);
        ArchiveInfo after = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "input/folder/page-2.png", "input/folder/added.png", "input/cover.png" },
            after.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.Info.HasManifest);
        Assert.Equal(3, session.Info.PageCount);

        session.Rename("input/cover.png", "front.png");
        session.Save(options);
        ArchiveInfo afterSecondSave = ArchiveInspector.Read(archive);
        Assert.True(afterSecondSave.HasManifest);
        Assert.Equal(
            new[] { "input/folder/page-2.png", "input/folder/added.png", "input/front.png" },
            afterSecondSave.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(DjVuBundledLayout.TryRead(archive, 3, out DjVuBundledLayout? layout));
        Assert.Equal(3, layout!.PageCount);
        using DjVuDocument document = DjVuDocument.Open(archive);
        for (int i = 0; i < document.PageCount; i++) {
            Assert.True(document.RenderPage(i, new DjVuRenderOptions()).Width > 0);
        }
    }

    [SkippableFact]
    public void Session_RemapsExternalBookmarksAcrossRepeatedSaves() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 3);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        var custom = new[] {
            new DjVuBookmark("Custom", "#2", new[] { new DjVuBookmark("Custom child", "#3") }),
        };
        File.WriteAllBytes(
            archive,
            encoder.SetBookmarks(File.ReadAllBytes(archive), custom));
        ArchiveInfo initial = ArchiveInspector.Read(archive);
        Assert.True(
            initial.HasManifest,
            "Manifest missing. Bookmarks=" + string.Join(",", initial.OriginalBookmarks?.Select(b => b.Title + ":" + b.Target) ?? Array.Empty<string>())
                + " external=" + (initial.ExternalBookmarks?.Count ?? -1));
        Assert.Contains(initial.ExternalBookmarks ?? Array.Empty<DjVuBookmark>(),
            bookmark => bookmark.Title == "Custom");

        ArchiveCreationOptions options = CreateOptions();
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.MoveRelative(
            "input/page-3.png",
            "input",
            beforePath: "input/page-1.png",
            afterPath: null);
        session.Save(options);
        AssertBookmarkTarget(archive, "Custom", "#3");
        AssertBookmarkTarget(archive, "Custom child", "#1");

        session.MoveRelative(
            "input/page-3.png",
            "input",
            beforePath: null,
            afterPath: "input/page-2.png");
        session.Save(options);
        Assert.Equal(
            new[] { "input/page-1.png", "input/page-2.png", "input/page-3.png" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Path));
        AssertBookmarkTarget(archive, "Custom", "#2");
        AssertBookmarkTarget(archive, "Custom child", "#3");
        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.Contains(info.Tree.EnumeratePages(), page => page.Path == "input/page-1.png");
    }

    [SkippableFact]
    public void Session_PreservesIndirectAcrossRepeatedSaves() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        ArchiveCreationOptions options = CreateOptions();
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.Rename("page-0001", "cover");
        session.Save(options);
        session.Rename("page-0002", "back");
        session.Save(options);
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        session.AddPages(new[] { added }, options: options);
        session.Save(options);
        session.Remove("cover");
        session.Save(options);

        ArchiveInfo info = ArchiveInspector.Read(archive);
        Assert.True(info.IsIndirect);
        Assert.True(info.HasManifest);
        Assert.Equal(new[] { "back", "added.png" },
            info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.Equal(2, info.PageCount);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? layout));
        Assert.Equal(2, layout!.Entries.Count);
        string[] files = Directory.GetFiles(Path.GetDirectoryName(archive)!)
            .Select(Path.GetFileName)
            .Where(name => !string.Equals(name, "archive.djvu", StringComparison.OrdinalIgnoreCase))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray()!;
        Assert.Equal(2, files.Length);
        using DjVuDocument document = DjVuDocument.Open(archive);
        Assert.Equal(2, document.PageCount);
        Assert.True(document.RenderPage(0, new DjVuRenderOptions()).Width > 0);
        Assert.True(document.RenderPage(1, new DjVuRenderOptions()).Width > 0);
    }

    [SkippableFact]
    public void Session_RejectsLastPageRemovalWithoutMutatingTree() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 1);
        ArchiveCreationOptions options = CreateOptions();
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);

        Assert.Throws<InvalidOperationException>(() => session.Remove("input/page-1.png"));

        Assert.Single(session.Tree.EnumeratePages());
        Assert.Equal("input/page-1.png", session.Tree.EnumeratePages().Single().Path);
        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(1, ArchiveInspector.Read(archive).PageCount);
    }

    [SkippableFact]
    public void Session_ProgressFailureBeforeCommit_KeepsRetrySafe() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        byte[][] before = RenderAllPages(archive);
        ArchiveCreationOptions options = CreateOptions();
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.MoveRelative(
            "page-0002",
            "",
            beforePath: "page-0001",
            afterPath: null);

        Assert.Throws<InvalidOperationException>(
            () => session.Save(options, progress: new ThrowingProgress()));
        Assert.True(session.HasUnsavedChanges);
        Assert.Equal(
            new[] { "page-0001", "page-0002" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Name));
        Assert.Equal(2, CountComponentFiles(archive));

        session.Save(options);
        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(
            new[] { "page-0002", "page-0001" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Name));
        byte[][] after = RenderAllPages(archive);
        Assert.Equal(before[1], after[0]);
        Assert.Equal(before[0], after[1]);
        Assert.Equal(2, CountComponentFiles(archive));
    }

    [SkippableFact]
    public void Session_UndoRedoRestoresTreePagesAndDirtyState() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 3);
        ArchiveCreationOptions options = CreateOptions();
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");

        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.False(session.HasUnsavedChanges);

        session.Rename("input/page-1.png", "cover.png");
        session.CreateFolder("input/extra");
        session.MoveRelative("input/page-2.png", "input/extra", beforePath: null, afterPath: null);
        session.AddPages(new[] { added }, "input/extra", options: options);
        session.Remove("input/page-3.png");

        Assert.True(session.CanUndo);
        Assert.True(session.HasUnsavedChanges);
        Assert.Equal(
            new[] { "input/extra/page-2.png", "input/extra/added.png", "input/cover.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));

        Assert.True(session.Undo());
        Assert.Equal(
            new[] { "input/extra/page-2.png", "input/extra/added.png", "input/cover.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.Undo());
        Assert.Equal(
            new[] { "input/extra/page-2.png", "input/cover.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.Undo());
        Assert.Equal(
            new[] { "input/cover.png", "input/page-2.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.Undo());
        Assert.Equal(
            new[] { "input/cover.png", "input/page-2.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.Undo());
        Assert.Equal(
            new[] { "input/page-1.png", "input/page-2.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.False(session.HasUnsavedChanges);
        Assert.False(session.CanUndo);
        Assert.True(session.CanRedo);

        Assert.True(session.Redo());
        Assert.Equal(
            new[] { "input/cover.png", "input/page-2.png", "input/page-3.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.True(session.HasUnsavedChanges);
        Assert.True(session.Redo());
        Assert.True(session.Redo());
        Assert.True(session.Redo());
        Assert.True(session.Redo());
        Assert.Equal(
            new[] { "input/extra/page-2.png", "input/extra/added.png", "input/cover.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.False(session.CanRedo);
        Assert.True(session.Redo() == false);

        ArchiveInfo onDisk = ArchiveInspector.Read(archive);
        Assert.Equal(3, onDisk.PageCount);
        Assert.NotNull(onDisk.Tree.FindPage("input/page-1.png"));

        session.Save(options);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.False(session.HasUnsavedChanges);
        ArchiveInfo saved = ArchiveInspector.Read(archive);
        Assert.Equal(
            new[] { "input/extra/page-2.png", "input/extra/added.png", "input/cover.png" },
            saved.Tree.EnumeratePages().Select(page => page.Path));
    }

    [SkippableFact]
    public void Session_RendersPendingPagesInCurrentOrder() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        byte[][] before = RenderAllPages(archive);
        ArchiveCreationOptions options = CreateOptions();
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");

        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.MoveRelative(
            "input/page-2.png",
            "input",
            beforePath: "input/page-1.png",
            afterPath: null);
        session.AddPages(new[] { added }, "input", options: options);

        byte[] first = RenderPageBytes(session, 0);
        byte[] second = RenderPageBytes(session, 1);
        byte[] third = RenderPageBytes(session, 2);
        Assert.Equal(before[1], first);
        Assert.Equal(before[0], second);
        Assert.NotEqual(before[0], third);
        Assert.NotNull(session.RenderThumbnail(2, new DjVuRenderOptions { ThumbnailSize = 32 }));

        session.Undo();
        Assert.Equal(before[1], RenderPageBytes(session, 0));
        Assert.Equal(before[0], RenderPageBytes(session, 1));
        session.Undo();
        Assert.Equal(before[0], RenderPageBytes(session, 0));
        Assert.Equal(before[1], RenderPageBytes(session, 1));
    }

    [SkippableFact]
    public void Session_DiscardChangesRestoresBaselineAndHistory() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        ArchiveCreationOptions options = CreateOptions();
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        byte[] originalFirst = RenderAllPages(archive)[0];

        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.Rename("input/page-1.png", "cover.png");
        session.AddPages(new[] { added }, "input", options: options);
        Assert.True(session.HasUnsavedChanges);
        Assert.True(session.CanUndo);

        Assert.True(session.DiscardChanges());
        Assert.False(session.HasUnsavedChanges);
        Assert.False(session.CanUndo);
        Assert.False(session.CanRedo);
        Assert.Equal(
            new[] { "input/page-1.png", "input/page-2.png" },
            session.Info.Tree.EnumeratePages().Select(page => page.Path));
        Assert.Equal(originalFirst, RenderPageBytes(session, 0));

        session.Rename("input/page-2.png", "second.png");
        Assert.True(session.HasUnsavedChanges);
        session.Save(options);
        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(
            new[] { "input/page-1.png", "input/second.png" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Path));
    }

    [SkippableFact]
    public void Session_SaveCopyToWritesEditsWithoutChangingSource() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        byte[] originalPages = RenderAllPages(archive)[0];
        ArchiveCreationOptions options = CreateOptions();
        string added = Path.Combine(temp.Root, "added.png");
        WritePng(added, "ADDED");
        string copy = Path.Combine(temp.Root, "copy", "saved-as.djvu");

        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.Rename("input/page-1.png", "cover.png");
        session.AddPages(new[] { added }, "input", options: options);

        ArchiveEditResult result = session.SaveCopyTo(copy, options);
        Assert.Equal(Path.GetFullPath(copy), result.ArchivePath);
        Assert.True(session.HasUnsavedChanges);
        Assert.True(session.CanUndo);
        Assert.Equal(
            new[] { "input/page-1.png", "input/page-2.png" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Path));
        Assert.Equal(originalPages, RenderAllPages(archive)[0]);
        ArchiveInfo copied = ArchiveInspector.Read(copy);
        Assert.Equal(
            new[] { "input/cover.png", "input/page-2.png", "input/added.png" },
            copied.Tree.EnumeratePages().Select(page => page.Path));
    }

    [SkippableFact]
    public void Session_SaveCopyToIndirectCreatesReadableCopy() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        ArchiveCreationOptions options = CreateOptions();
        string copy = Path.Combine(temp.Root, "copies", "indirect-copy.djvu");
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.Rename("page-0001", "first");
        ArchiveEditResult result = session.SaveCopyTo(copy, options);
        Assert.Equal(Path.GetFullPath(copy), result.ArchivePath);
        ArchiveInfo copied = ArchiveInspector.Read(copy);
        Assert.Equal(2, copied.PageCount);
        Assert.Equal(2, RenderAllPages(copy).Length);
        Assert.True(session.HasUnsavedChanges);
    }

    [SkippableFact]
    public void Session_SaveCopyToHonorsOverwriteAndRejectsSourcePath() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        ArchiveCreationOptions options = CreateOptions();
        options.AllowOverwrite = false;
        ArchiveEditSession session = ArchiveEditSession.Open(archive, options);
        session.Rename("input/page-1.png", "cover.png");
        string existing = Path.Combine(temp.Root, "existing.djvu");
        File.WriteAllText(existing, "existing");

        Assert.Throws<IOException>(() => session.SaveCopyTo(existing, options));
        Assert.Throws<InvalidOperationException>(() => session.SaveCopyTo(archive, options));
        var overwriteOptions = new ArchiveCreationOptions {
            AllowOverwrite = true,
            EncoderOptions = options.EncoderOptions,
            EncodeOptions = options.EncodeOptions,
        };
        ArchiveEditResult result = session.SaveCopyTo(existing, overwriteOptions);
        Assert.Equal(Path.GetFullPath(existing), result.ArchivePath);
        Assert.Equal(2, ArchiveInspector.Read(existing).PageCount);
        Assert.True(session.HasUnsavedChanges);
        Assert.NotNull(ArchiveInspector.Read(archive).Tree.FindPage("input/page-1.png"));
    }

    [SkippableFact]
    public async Task ArchiveSession_SaveAsPreservesSourceAndWritesPendingEdits() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        string target = Path.Combine(temp.Root, "copy", "saved-as.djvu");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.WriteAllText(target, "existing");
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var session = testScope.Resolve<ArchiveSession>()!;
        session.Load(archive);
        await session.RenameAsync("input/page-1.png", "cover.png");
        Assert.True(session.HasUnsavedChanges);

        await session.SaveAsAsync(target);
        Assert.False(session.HasUnsavedChanges);
        Assert.Equal(Path.GetFullPath(target), session.ArchivePath);
        Assert.Equal(
            new[] { "input/page-1.png", "input/page-2.png" },
            ArchiveInspector.Read(archive).Tree.EnumeratePages().Select(page => page.Path));
        Assert.Equal(
            new[] { "input/cover.png", "input/page-2.png" },
            ArchiveInspector.Read(target).Tree.EnumeratePages().Select(page => page.Path));
    }

    [SkippableFact]
    public async Task ArchiveSession_SaveAsIndirectSameDirectoryIsReadable() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        string target = Path.Combine(Path.GetDirectoryName(archive)!, "copy.djvu");
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var session = testScope.Resolve<ArchiveSession>()!;
        session.Load(archive);
        await session.SaveAsAsync(target);
        ArchiveInfo copied = ArchiveInspector.Read(target);
        Assert.Equal(2, copied.PageCount);
        Assert.Equal(2, RenderAllPages(target).Length);
        Assert.Equal(2, RenderAllPages(archive).Length);
    }

    [SkippableFact]
    public async Task ArchiveSession_SaveAsOverSourceComponentIsRejected() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateIndirectArchive(temp, 2);
        Assert.True(DjVuIndirectLayout.TryRead(archive, 2, out DjVuIndirectLayout? layout));
        string component = layout!.Entries[0].FilePath;
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var session = testScope.Resolve<ArchiveSession>()!;
        session.Load(archive);

        await Assert.ThrowsAsync<InvalidOperationException>(() => session.SaveAsAsync(component));

        Assert.Equal(2, ArchiveInspector.Read(archive).PageCount);
        Assert.Equal(2, RenderAllPages(archive).Length);
    }

    [SkippableFact]
    public async Task ArchiveSession_FailedLoadPreservesEditsAndSupportsDiscard() {
        EnvironmentReport environment = DjVuEnvironment.Probe();
        Skip.IfNot(NativeLibraryLoader.IsDjVuLibreAvailable, "libdjvulibre is not available.");
        Skip.IfNot(environment.IsShimAvailable, "native shim is not available.");

        using var temp = new TempDirectory();
        string archive = CreateBundledArchive(temp, 2);
        string corrupt = Path.Combine(temp.Root, "corrupt.djvu");
        File.WriteAllText(corrupt, "not a djvu document");
        using var testContainer = TestServices.CreateContainer();
        using var testScope = testContainer.CreateScope();
        var session = testScope.Resolve<ArchiveSession>()!;
        session.Load(archive);
        await session.RenameAsync("input/page-1.png", "cover.png");

        Assert.ThrowsAny<Exception>(() => session.Load(corrupt));
        Assert.True(session.HasUnsavedChanges);
        Assert.Equal(Path.GetFullPath(archive), session.Info!.Path);
        Assert.NotNull(session.Info.Tree.FindPage("input/cover.png"));

        session.DiscardChanges();
        Assert.False(session.HasUnsavedChanges);
        Assert.NotNull(session.Info.Tree.FindPage("input/page-1.png"));
    }

    private static byte[] RenderPageBytes(ArchiveEditSession session, int pageIndex) {
        DjVuBitmap bitmap = session.RenderPage(pageIndex, new DjVuRenderOptions {
            PixelFormat = DjVuPixelFormat.Rgb24,
        });
        return bitmap.Data.ToArray();
    }

    private static int CountComponentFiles(string archive) {
        string mainName = Path.GetFileName(archive);
        return Directory.GetFiles(Path.GetDirectoryName(archive)!)
            .Select(Path.GetFileName)
            .Count(name => !string.Equals(name, mainName, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[][] RenderAllPages(string archive) {
        using DjVuDocument document = DocumentAccess.Open(archive);
        var result = new byte[document.PageCount][];
        for (int i = 0; i < result.Length; i++) {
            DjVuBitmap bitmap = document.RenderPage(i, new DjVuRenderOptions {
                PixelFormat = DjVuPixelFormat.Rgb24,
            });
            result[i] = bitmap.Data.ToArray();
        }
        return result;
    }

    private sealed class ThrowingProgress : IProgress<ArchiveProgress> {

        public void Report(ArchiveProgress value) {
            if (string.Equals(value.Stage, "write", StringComparison.Ordinal)) {
                throw new InvalidOperationException("Progress failure.");
            }
        }
    }

    private static void AssertBookmarkTarget(string archive, string title, string target) {
        using DjVuDocument document = DocumentAccess.Open(archive);
        DjVuBookmark? found = FindBookmark(document.GetBookmarks(), title);
        Assert.NotNull(found);
        Assert.Equal(target, found!.Target);
    }

    private static DjVuBookmark? FindBookmark(IEnumerable<DjVuBookmark> bookmarks, string title) {
        foreach (DjVuBookmark bookmark in bookmarks) {
            if (string.Equals(bookmark.Title, title, StringComparison.Ordinal)) {
                return bookmark;
            }
            DjVuBookmark? nested = FindBookmark(bookmark.Children, title);
            if (nested != null) {
                return nested;
            }
        }
        return null;
    }

    internal static string CreateBundledArchive(TempDirectory temp, int pageCount) {
        string input = Path.Combine(temp.Root, "input");
        Directory.CreateDirectory(input);
        for (int i = 0; i < pageCount; i++) {
            WritePng(Path.Combine(input, "page-" + (i + 1) + ".png"), "PAGE " + (i + 1));
        }
        string archive = Path.Combine(temp.Root, "archive.djvu");
        var request = new ImportRequest {
            IncludeRootFolder = true,
            Recursive = true,
            PreserveHierarchy = true,
        };
        request.Sources.Add(input);
        ArchiveCreator.Create(ImportPlanner.Create(request), archive, CreateOptions());
        return archive;
    }

    private static string CreateIndirectArchive(TempDirectory temp, int pageCount) {
        string directory = Path.Combine(temp.Root, "indirect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var encoder = new DjVuEncoder(DjVuEnvironment.CreateEncoderOptions());
        byte[][] pages = new byte[pageCount][];
        for (int i = 0; i < pageCount; i++) {
            const int width = 64;
            const int height = 48;
            int stride = DjVuBitmap.GetStride(width, DjVuPixelFormat.BilevelMsb);
            var data = new byte[stride * height];
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    if ((x / 3 + y / 2 + i) % 3 == 0) {
                        data[y * stride + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                    }
                }
            }
            pages[i] = encoder.EncodePage(
                new DjVuBitmap(width, height, stride, DjVuPixelFormat.BilevelMsb, data, 300),
                new DjVuEncodeOptions { Lossless = true });
        }
        return encoder.EncodeIndirectDocument(
            directory,
            "archive.djvu",
            pages,
            new DjVuEncodeOptions()).DocumentPath;
    }

    internal static ArchiveCreationOptions CreateOptions() {
        return new ArchiveCreationOptions {
            EncoderOptions = DjVuEnvironment.CreateEncoderOptions(),
            EncodeOptions = new DjVuEncodeOptions { Lossless = true },
        };
    }

    private static void WritePng(string path, string text) {
        using var bitmap = new SKBitmap(64, 48);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint {
            Color = SKColors.Black,
            TextSize = 16,
            Typeface = SKTypeface.Default,
            IsAntialias = true,
        };
        canvas.DrawText(text, 4, 28, paint);
        using SKImage image = SKImage.FromBitmap(bitmap);
        using SKData data = image.Encode(SKEncodedImageFormat.Png, 100);
        using FileStream stream = File.Create(path);
        data.SaveTo(stream);
    }
}
