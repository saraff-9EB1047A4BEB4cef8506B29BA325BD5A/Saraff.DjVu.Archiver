using System;
using System.IO;
using System.Linq;
using Saraff.DjVu.Archiver.Compression;

namespace Saraff.DjVu.Archiver.Tests;

public sealed class CompressionProfileStoreTests {

    [Fact]
    public void CustomProfile_RoundTripsThroughJson() {
        using var temp = new TempDirectory();
        string path = Path.Combine(temp.Root, "profiles.json");
        var store = new CompressionProfileStore(path);
        var custom = new CompressionProfile(
            "my-profile",
            "Мой профиль",
            "Описание",
            Lossless: false,
            Quality: 82,
            LossLevel: 10,
            Clean: true,
            PaletteColors: 16);

        store.AddOrUpdate(custom);
        store.Save();

        var reloaded = new CompressionProfileStore(path);
        CompressionProfile restored = reloaded.Get("my-profile");
        Assert.Equal(custom, restored);
        Assert.Equal(8, reloaded.All.Count);
    }

    [Fact]
    public void Validate_RejectsBuiltInOverrideAndInvalidValues() {
        Assert.False(CompressionProfileStore.TryValidate(
            new CompressionProfile("auto", "x", "", true, 75, 0, false, 8),
            out _));
        Assert.False(CompressionProfileStore.TryValidate(
            new CompressionProfile("bad name", "x", "", true, 75, 0, false, 8),
            out _));
        Assert.False(CompressionProfileStore.TryValidate(
            new CompressionProfile("custom", "x", "", true, 200, 0, false, 8),
            out _));
    }

    [Fact]
    public void ExportImport_CopiesCustomProfiles() {
        using var temp = new TempDirectory();
        string firstPath = Path.Combine(temp.Root, "first.json");
        string exportPath = Path.Combine(temp.Root, "export.json");
        string secondPath = Path.Combine(temp.Root, "second.json");
        var first = new CompressionProfileStore(firstPath);
        first.AddOrUpdate(new CompressionProfile("custom", "Custom", "", true, 80, 0, false, 8));
        first.Save();
        first.Export(exportPath, includeBuiltIns: false);

        var second = new CompressionProfileStore(secondPath);
        int imported = second.Import(exportPath);

        Assert.Equal(1, imported);
        Assert.Contains(second.All, profile => profile.Name == "custom");
        Assert.DoesNotContain(second.Custom, profile => profile.Name == "auto");
    }
}
