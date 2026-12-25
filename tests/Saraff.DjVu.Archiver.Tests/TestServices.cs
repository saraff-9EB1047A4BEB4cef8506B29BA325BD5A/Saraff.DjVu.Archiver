using System;
using System.IO;
using Saraff.DjVu.Archiver.App.Services;
using Saraff.DjVu.Archiver.Composition;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Tests;

internal static class TestServices {

    public static ServiceContainer CreateContainer(
        Action<ServiceContainer>? configure = null,
        AppSettings? settings = null) {

        var container = ArchiverContainer.Create(new ArchiverCompositionOptions {
            CompressionProfilesPath = Path.Combine(
                Path.GetTempPath(),
                "dvfolio-tests-" + Guid.NewGuid().ToString("N"),
                "profiles.json"),
        });
        AppServices.Register(
            container,
            settings ?? new AppSettings(),
            new InMemorySettingsStore());
        configure?.Invoke(container);
        return container;
    }

    private sealed class InMemorySettingsStore : IAppSettingsStore {
        public string FilePath { get; } = Path.Combine(
            Path.GetTempPath(),
            "dvfolio-tests-" + Guid.NewGuid().ToString("N"),
            "settings.json");

        public AppSettings Load() => new();

        public void Save(AppSettings settings) {
        }
    }
}
