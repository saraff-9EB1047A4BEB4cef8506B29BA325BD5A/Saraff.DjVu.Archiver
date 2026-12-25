using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Saraff.DjVu.Archiver.App.Services;

/// <summary>
/// Startup action requested by a shell command line.
/// </summary>
public sealed class StartupRequest {

    public static StartupRequest Empty { get; } = new();

    public string? ArchivePath { get; init; }

    public string[] CreateSources { get; init; } = Array.Empty<string>();

    public bool QuickCreate { get; init; }

    public bool MountRequested { get; init; }

    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(this.ArchivePath) && this.CreateSources.Length == 0;

    public static StartupRequest Parse(string[] args) {
        var sources = new List<string>();
        bool createMode = false;
        bool quickCreate = false;
        bool mountRequested = false;
        string? archivePath = null;

        for (int i = 0; i < args.Length; i++) {
            string arg = args[i];
            if (string.Equals(arg, "--create", StringComparison.Ordinal)) {
                createMode = true;
                continue;
            }
            if (string.Equals(arg, "--create-quick", StringComparison.Ordinal)) {
                createMode = true;
                quickCreate = true;
                continue;
            }
            if (arg.StartsWith("--create=", StringComparison.Ordinal)) {
                createMode = true;
                string value = arg.Substring("--create=".Length);
                if (!string.IsNullOrWhiteSpace(value)) {
                    sources.Add(value);
                }
                continue;
            }
            if (arg.StartsWith("--create-quick=", StringComparison.Ordinal)) {
                createMode = true;
                quickCreate = true;
                string value = arg.Substring("--create-quick=".Length);
                if (!string.IsNullOrWhiteSpace(value)) {
                    sources.Add(value);
                }
                continue;
            }
            if (string.Equals(arg, "--mount", StringComparison.Ordinal)) {
                mountRequested = true;
                continue;
            }
            if (arg.StartsWith("--mount=", StringComparison.Ordinal)) {
                mountRequested = true;
                string value = arg.Substring("--mount=".Length);
                if (!string.IsNullOrWhiteSpace(value)) {
                    archivePath = value;
                }
                continue;
            }
            if (arg.StartsWith("-", StringComparison.Ordinal)) {
                continue;
            }
            if (createMode) {
                sources.Add(arg);
            } else if (archivePath == null && (File.Exists(arg) || mountRequested)) {
                archivePath = arg;
            }
        }

        if (createMode) {
            return new StartupRequest {
                CreateSources = sources.ToArray(),
                QuickCreate = quickCreate,
            };
        }
        return new StartupRequest {
            ArchivePath = archivePath ?? args.FirstOrDefault(File.Exists),
            MountRequested = mountRequested,
        };
    }
}
