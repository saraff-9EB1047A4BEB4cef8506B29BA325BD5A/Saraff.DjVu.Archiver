using System;
using System.Collections.Generic;

namespace Saraff.DjVu.Archiver.App.Services;

public enum CreateArchiveSourceKind {
    File,
    Folder,
    Pdf,
    Scanner,
}

public sealed class CreateArchiveSource {

    public CreateArchiveSource(
        CreateArchiveSourceKind kind,
        string displayName,
        string? path = null,
        IReadOnlyList<string>? scannedFiles = null) {

        this.Kind = kind;
        this.DisplayName = displayName;
        this.Path = path;
        this.ScannedFiles = scannedFiles ?? Array.Empty<string>();
    }

    public CreateArchiveSourceKind Kind { get; }

    public string DisplayName { get; }

    public string? Path { get; }

    public IReadOnlyList<string> ScannedFiles { get; }

    public bool IsScanner => this.Kind == CreateArchiveSourceKind.Scanner;
}
