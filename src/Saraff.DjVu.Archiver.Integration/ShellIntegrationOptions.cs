using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;

namespace Saraff.DjVu.Archiver.Integration;

/// <summary>
/// Options that describe the application to be registered with the operating system.
/// </summary>
public sealed class ShellIntegrationOptions {

    public const string DefaultApplicationId = "SARAFF.DjVuFolio";
    public const string DefaultProgId = "SARAFF.DjVuFolio.DjVu";
    public const string ApplicationFileName = "DjVuFolio.exe";

    public static IReadOnlyList<string> DjVuExtensions { get; } = new[] { ".djvu", ".djv" };

    public static IReadOnlyList<string> CreateSourceExtensions { get; } = new[] {
        ".tif", ".tiff", ".png", ".jpg", ".jpeg", ".bmp", ".webp", ".gif", ".pdf",
    };

    /// <summary>
    /// Gets or sets the path to the executable that handles shell commands.
    /// May point to the dotnet host when <see cref="AssemblyPath"/> is set.
    /// </summary>
    public string ExecutablePath { get; init; } = "";

    /// <summary>
    /// Gets or sets the assembly path when <see cref="ExecutablePath"/> is the dotnet host.
    /// </summary>
    public string? AssemblyPath { get; init; }

    /// <summary>
    /// Gets or sets the application display name.
    /// </summary>
    public string ApplicationName { get; init; } = "SARAFF DjVu Folio";

    /// <summary>
    /// Gets or sets the application identifier used for RegisteredApplications.
    /// </summary>
    public string ApplicationId { get; init; } = DefaultApplicationId;

    /// <summary>
    /// Gets or sets the ProgID for DjVu documents.
    /// </summary>
    public string ProgId { get; init; } = DefaultProgId;

    /// <summary>
    /// Gets or sets the optional icon file path (used by Linux desktop entries).
    /// </summary>
    public string? IconPath { get; init; }

    /// <summary>
    /// Gets or sets the two-letter UI language used for shell labels.
    /// Null uses the current UI culture.
    /// </summary>
    public string? Language { get; init; }

    /// <summary>
    /// Gets a value indicating whether the configured host is the dotnet executable.
    /// </summary>
    public bool IsDotNetHost {
        get {
            if (string.IsNullOrWhiteSpace(this.ExecutablePath)) {
                return false;
            }
            string name = GetPortableFileName(this.ExecutablePath);
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                name = name.Substring(0, name.Length - 4);
            }
            return string.Equals(name, "dotnet", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(this.AssemblyPath);
        }
    }

    private static string GetPortableFileName(string path) {
        int separator = path.LastIndexOfAny(new[] { '/', '\\' });
        return separator >= 0 && separator + 1 < path.Length
            ? path.Substring(separator + 1)
            : path;
    }

    /// <summary>
    /// Gets the quoted command prefix that starts the GUI application.
    /// </summary>
    public string CommandPrefix {
        get {
            if (string.IsNullOrWhiteSpace(this.ExecutablePath)) {
                return "";
            }
            string prefix = QuoteArgument(this.ExecutablePath);
            if (this.IsDotNetHost) {
                prefix += " " + QuoteArgument(this.AssemblyPath!);
            }
            return prefix;
        }
    }

    /// <summary>
    /// Builds a shell command line from the application prefix and raw arguments.
    /// </summary>
    public string BuildCommand(string arguments) {
        string prefix = this.CommandPrefix;
        return string.IsNullOrEmpty(arguments) ? prefix : prefix + " " + arguments;
    }

    /// <summary>
    /// Returns true when Russian labels should be generated.
    /// </summary>
    public bool IsRussianCulture() {
        string? language = this.Language;
        if (string.IsNullOrWhiteSpace(language)) {
            language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
        }
        return string.Equals(language, "ru", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Creates options that point to the currently running application.
    /// </summary>
    public static ShellIntegrationOptions CreateForCurrentProcess(
        string? iconPath = null,
        string? language = null) {

        string? processPath = Environment.ProcessPath;
        string? assemblyPath = Assembly.GetEntryAssembly()?.Location;
        if (!string.IsNullOrWhiteSpace(processPath)
            && string.Equals(
                Path.GetFileNameWithoutExtension(processPath),
                "dotnet",
                StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(assemblyPath)
            && File.Exists(assemblyPath)) {
            return new ShellIntegrationOptions {
                ExecutablePath = processPath!,
                AssemblyPath = assemblyPath,
                IconPath = iconPath,
                Language = language,
            };
        }
        if (!string.IsNullOrWhiteSpace(processPath)) {
            return new ShellIntegrationOptions {
                ExecutablePath = processPath!,
                IconPath = iconPath,
                Language = language,
            };
        }
        if (!string.IsNullOrWhiteSpace(assemblyPath)) {
            return new ShellIntegrationOptions {
                ExecutablePath = assemblyPath!,
                IconPath = iconPath,
                Language = language,
            };
        }
        return new ShellIntegrationOptions { IconPath = iconPath, Language = language };
    }

    /// <summary>
    /// Quotes a single shell argument.
    /// </summary>
    public static string QuoteArgument(string value) {
        return "\"" + value.Replace("\"", "\\\"") + "\"";
    }
}
