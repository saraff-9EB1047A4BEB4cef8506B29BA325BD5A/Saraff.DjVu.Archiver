using System;
using Saraff.DjVu.Archiver.Compression;
using Saraff.IoC;

namespace Saraff.DjVu.Archiver.Composition;

public sealed class ArchiverCompositionOptions {
    public CompressionProfileStore? CompressionProfileStore { get; set; }

    public string? CompressionProfilesPath { get; set; }

    public Action<ServiceContainer>? OverrideServices { get; set; }
}
