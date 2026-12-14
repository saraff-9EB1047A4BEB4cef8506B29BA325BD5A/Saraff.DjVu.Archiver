using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using Saraff.DjVu.Archiver.Storage;

namespace Saraff.DjVu.Archiver.Compression;

/// <summary>
/// Loads and saves built-in and custom compression profiles.
/// </summary>
public sealed class CompressionProfileStore {

    private const int CurrentVersion = 1;
    private static readonly Regex NamePattern = new(@"^[a-zA-Z0-9_-]+$", RegexOptions.Compiled);

    private static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly List<CompressionProfile> _custom = new();

    /// <summary>
    /// Gets the shared store using the default user profile path.
    /// </summary>
    public static CompressionProfileStore Shared { get; } = new();

    /// <summary>
    /// Initializes a store at the specified file path.
    /// </summary>
    public CompressionProfileStore(string? path = null) {
        this.FilePath = path ?? GetDefaultPath();
        this.Reload();
    }

    /// <summary>
    /// Gets the profile file path.
    /// </summary>
    public string FilePath { get; }

    /// <summary>
    /// Gets built-in and custom profiles.
    /// </summary>
    public IReadOnlyList<CompressionProfile> All {
        get {
            var result = new List<CompressionProfile>(CompressionProfiles.All);
            foreach (CompressionProfile profile in this._custom) {
                if (!CompressionProfiles.All.Any(
                    item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase))) {
                    result.Add(profile);
                }
            }
            return result;
        }
    }

    /// <summary>
    /// Gets custom profiles only.
    /// </summary>
    public IReadOnlyList<CompressionProfile> Custom => this._custom.ToArray();

    /// <summary>
    /// Reloads custom profiles from disk.
    /// </summary>
    public void Reload() {
        this._custom.Clear();
        try {
            if (!File.Exists(this.FilePath)) {
                return;
            }
            string json = File.ReadAllText(this.FilePath);
            ProfileFile? file = JsonSerializer.Deserialize<ProfileFile>(json, JsonOptions);
            if (file?.Profiles == null) {
                return;
            }
            foreach (CompressionProfile profile in file.Profiles) {
                if (TryValidate(profile, out string? error)) {
                    this._custom.RemoveAll(
                        item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
                    this._custom.Add(profile);
                }
            }
        } catch (IOException) {
        } catch (JsonException) {
        } catch (UnauthorizedAccessException) {
        }
    }

    /// <summary>
    /// Saves custom profiles to disk.
    /// </summary>
    public void Save() {
        var file = new ProfileFile {
            Version = CurrentVersion,
            Profiles = this._custom.ToList(),
        };
        string json = JsonSerializer.Serialize(file, JsonOptions);
        AtomicFile.Write(this.FilePath, stream => {
            using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(json);
        });
    }

    /// <summary>
    /// Gets a profile by name, including custom profiles.
    /// </summary>
    public CompressionProfile Get(string name) {
        CompressionProfile? profile = this.All.FirstOrDefault(
            item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        return profile ?? throw new ArgumentException($"Unknown compression profile '{name}'.", nameof(name));
    }

    /// <summary>
    /// Adds or replaces a custom profile.
    /// </summary>
    public void AddOrUpdate(CompressionProfile profile) {
        if (!TryValidate(profile, out string? error)) {
            throw new ArgumentException(error, nameof(profile));
        }
        this._custom.RemoveAll(
            item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        this._custom.Add(profile);
    }

    /// <summary>
    /// Removes a custom profile.
    /// </summary>
    public bool Remove(string name) {
        return this._custom.RemoveAll(
            item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>
    /// Exports all (or only custom) profiles to a JSON file.
    /// </summary>
    public void Export(string path, bool includeBuiltIns = true) {
        var file = new ProfileFile {
            Version = CurrentVersion,
            Profiles = (includeBuiltIns ? this.All : this.Custom).ToList(),
        };
        string json = JsonSerializer.Serialize(file, JsonOptions);
        AtomicFile.Write(path, stream => {
            using var writer = new StreamWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            writer.Write(json);
        });
    }

    /// <summary>
    /// Imports profiles from a JSON file into custom profiles.
    /// </summary>
    public int Import(string path) {
        string json = File.ReadAllText(path);
        ProfileFile? file = JsonSerializer.Deserialize<ProfileFile>(json, JsonOptions);
        if (file?.Profiles == null) {
            return 0;
        }
        int imported = 0;
        foreach (CompressionProfile profile in file.Profiles) {
            if (!TryValidate(profile, out _)) {
                continue;
            }
            this._custom.RemoveAll(
                item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
            this._custom.Add(profile);
            imported++;
        }
        return imported;
    }

    /// <summary>
    /// Validates a custom profile.
    /// </summary>
    public static bool TryValidate(CompressionProfile profile, out string? error) {
        if (profile == null) {
            error = "Profile is null.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(profile.Name) || !NamePattern.IsMatch(profile.Name)) {
            error = "Profile name may contain only letters, digits, '_' and '-'.";
            return false;
        }
        if (CompressionProfiles.All.Any(
            item => string.Equals(item.Name, profile.Name, StringComparison.OrdinalIgnoreCase))) {
            error = "A custom profile cannot override a built-in profile.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(profile.DisplayName)) {
            error = "Profile display name is required.";
            return false;
        }
        if (profile.Quality < 1 || profile.Quality > 100) {
            error = "Quality must be in range 1..100.";
            return false;
        }
        if (profile.LossLevel < 0) {
            error = "LossLevel must not be negative.";
            return false;
        }
        if (profile.PaletteColors < 2 || profile.PaletteColors > 256) {
            error = "PaletteColors must be in range 2..256.";
            return false;
        }
        error = null;
        return true;
    }

    private static string GetDefaultPath() {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrEmpty(root)) {
            root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                ".config");
        }
        return Path.Combine(root, "SARAFF", "DjVuFolio", "profiles.json");
    }

    private sealed class ProfileFile {
        public int Version { get; set; } = CurrentVersion;
        public List<CompressionProfile> Profiles { get; set; } = new();
    }
}
