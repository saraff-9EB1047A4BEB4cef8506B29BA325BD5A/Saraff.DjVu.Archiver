using System;
using System.Collections.Generic;
using System.Linq;

namespace Saraff.DjVu.Archiver.Compression;

/// <summary>
/// Describes a named compression preset.
/// </summary>
public sealed record CompressionProfile(
    string Name,
    string DisplayName,
    string Description,
    bool Lossless,
    int Quality,
    int LossLevel,
    bool Clean,
    int PaletteColors);

/// <summary>
/// Provides the built-in compression profiles.
/// </summary>
public static class CompressionProfiles {

    /// <summary>
    /// Gets all built-in profiles.
    /// </summary>
    public static IReadOnlyList<CompressionProfile> All { get; } = new[] {
        new CompressionProfile(
            "auto",
            "Авто",
            "Битональные страницы кодируются JB2, цветные и полутоновые — IW44.",
            true,
            75,
            0,
            false,
            8),
        new CompressionProfile(
            "scan-lossless",
            "Скан, lossless",
            "Битональные сканы без потерь.",
            true,
            75,
            0,
            false,
            8),
        new CompressionProfile(
            "scan-compact",
            "Скан, компактный",
            "Битональные сканы с удалением мелких компонентов.",
            false,
            75,
            100,
            true,
            8),
        new CompressionProfile(
            "photo-high",
            "Фото, высокое",
            "Цветные документы и фотографии, высокое качество.",
            false,
            90,
            0,
            false,
            8),
        new CompressionProfile(
            "photo-balanced",
            "Фото, баланс",
            "Обычные цветные документы.",
            false,
            75,
            0,
            false,
            8),
        new CompressionProfile(
            "photo-small",
            "Фото, малый",
            "Черновики и веб-публикация.",
            false,
            50,
            0,
            false,
            8),
        new CompressionProfile(
            "palette",
            "Графика/палитра",
            "Малоцветные схемы, карты и графика.",
            false,
            75,
            0,
            false,
            8),
    };

    /// <summary>
    /// Gets a profile by name.
    /// </summary>
    public static CompressionProfile Get(string name) {
        if (name == null) {
            throw new ArgumentNullException(nameof(name));
        }
        CompressionProfile? profile = All.FirstOrDefault(
            item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        return profile ?? throw new ArgumentException($"Unknown compression profile '{name}'.", nameof(name));
    }
}
