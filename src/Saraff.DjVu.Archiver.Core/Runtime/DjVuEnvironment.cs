using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Saraff.DjVu.Cli;
using Saraff.DjVu.Native;

namespace Saraff.DjVu.Archiver.Runtime;

/// <summary>
/// Describes the availability of a DjVuLibre command-line tool.
/// </summary>
public sealed record ToolStatus(string Name, string? Path) {
    /// <summary>
    /// Gets a value indicating whether the tool is available.
    /// </summary>
    public bool IsAvailable => !string.IsNullOrEmpty(this.Path);
}

/// <summary>
/// Describes the DjVu runtime environment.
/// </summary>
public sealed class EnvironmentReport {

    /// <summary>
    /// Gets or sets a value indicating whether libdjvulibre is available.
    /// </summary>
    public bool IsDjVuLibreAvailable { get; init; }

    /// <summary>
    /// Gets or sets the libdjvulibre version.
    /// </summary>
    public string? DjVuLibreVersion { get; init; }

    /// <summary>
    /// Gets or sets a value indicating whether the native shim is available.
    /// </summary>
    public bool IsShimAvailable { get; init; }

    /// <summary>
    /// Gets or sets the native shim ABI version.
    /// </summary>
    public int ShimAbiVersion { get; init; }

    /// <summary>
    /// Gets or sets the configured native library directory.
    /// </summary>
    public string? LibraryDirectory { get; init; }

    /// <summary>
    /// Gets or sets the DjVuLibre tool directory.
    /// </summary>
    public string? ToolDirectory { get; init; }

    /// <summary>
    /// Gets the tool statuses.
    /// </summary>
    public IReadOnlyList<ToolStatus> Tools { get; init; } = Array.Empty<ToolStatus>();

    /// <summary>
    /// Gets a value indicating whether page rendering is available.
    /// </summary>
    public bool CanRender => this.IsDjVuLibreAvailable;

    /// <summary>
    /// Gets a value indicating whether page composition can use the native shim.
    /// </summary>
    public bool CanUseNativeComposition => this.IsShimAvailable;

    /// <summary>
    /// Gets a value indicating whether page extraction can use djvused.
    /// </summary>
    public bool CanExtractPages => this.Tools.Any(
        tool => tool.Name == "djvused" && tool.IsAvailable);
}

/// <summary>
/// Probes the local DjVu environment.
/// </summary>
public static class DjVuEnvironment {

    private static readonly string[] ToolNames = {
        "cjb2", "c44", "cpaldjvu", "djvm", "djvused", "ddjvu",
    };

    /// <summary>
    /// Probes the environment.
    /// </summary>
    public static EnvironmentReport Probe() {
        string? toolDirectory = FindToolDirectory();
        var cli = new DjVuCliOptions { ToolDirectory = toolDirectory };
        var tools = ToolNames
            .Select(name => new ToolStatus(name, cli.ResolveTool(name)))
            .ToList();

        return new EnvironmentReport {
            IsDjVuLibreAvailable = NativeLibraryLoader.IsDjVuLibreAvailable,
            DjVuLibreVersion = NativeLibraryLoader.DjVuLibreVersion,
            IsShimAvailable = NativeLibraryLoader.IsShimAvailable,
            ShimAbiVersion = NativeLibraryLoader.ShimAbiVersion,
            LibraryDirectory = NativeLibraryLoader.LibraryDirectory,
            ToolDirectory = toolDirectory,
            Tools = tools,
        };
    }

    /// <summary>
    /// Creates encoder options using the detected tool directory.
    /// </summary>
    public static DjVuEncoderOptions CreateEncoderOptions() {
        return new DjVuEncoderOptions {
            Cli = CreateCliOptions(),
        };
    }

    /// <summary>
    /// Creates CLI options using the detected tool directory.
    /// </summary>
    public static DjVuCliOptions CreateCliOptions() {
        return new DjVuCliOptions {
            ToolDirectory = FindToolDirectory(),
        };
    }

    /// <summary>
    /// Finds a directory that contains the DjVuLibre tools.
    /// </summary>
    public static string? FindToolDirectory() {
        string? configured = System.Environment.GetEnvironmentVariable("SARAFF_DJVU_TOOL_DIR");
        if (!string.IsNullOrWhiteSpace(configured) && Directory.Exists(configured)) {
            return configured;
        }

        var candidates = new List<string>();
        if (OperatingSystem.IsWindows()) {
            string? programFiles = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFiles);
            string? programFilesX86 = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrEmpty(programFilesX86)) {
                candidates.Add(Path.Combine(programFilesX86!, "DjVuLibre"));
            }
            if (!string.IsNullOrEmpty(programFiles)) {
                candidates.Add(Path.Combine(programFiles!, "DjVuLibre"));
            }
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools", "djvulibre"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "djvulibre"));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "tools"));

        foreach (string candidate in candidates) {
            if (!Directory.Exists(candidate)) {
                continue;
            }
            if (ToolNames.Any(name => File.Exists(Path.Combine(candidate, ExecutableName(name))))) {
                return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// Returns the executable file name for the current platform.
    /// </summary>
    public static string ExecutableName(string name) {
        return OperatingSystem.IsWindows() ? name + ".exe" : name;
    }
}
