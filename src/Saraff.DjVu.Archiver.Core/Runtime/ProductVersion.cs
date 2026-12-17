using System;
using System.Reflection;

namespace Saraff.DjVu.Archiver.Runtime;

/// <summary>
/// Provides the product version embedded into the build.
/// </summary>
public static class ProductVersion {

    /// <summary>
    /// Gets the informational version reported by the built assembly.
    /// </summary>
    public static string Current { get; } = Resolve();

    private static string Resolve() {
        Assembly assembly = typeof(ProductVersion).Assembly;
        string? informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational)) {
            return informational;
        }
        Version? version = assembly.GetName().Version;
        return version != null
            ? version.ToString(3)
            : "неизвестна";
    }
}
