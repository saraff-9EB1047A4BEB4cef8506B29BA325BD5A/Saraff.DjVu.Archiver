using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;

namespace Saraff.DjVu.Archiver.App.Services;

public static class LocalizationManager {

    private static string currentLanguage = "ru";
    private static IReadOnlyDictionary<string, string> current = LocalizationStrings.Russian;

    public static string CurrentLanguage => currentLanguage;

    public static bool IsEnglish => string.Equals(currentLanguage, "en", StringComparison.OrdinalIgnoreCase);

    public static event Action? LanguageChanged;

    public static void Initialize(string? language) {
        SetLanguage(language, notify: false);
    }

    public static void SetLanguage(string? language, bool notify = true) {
        string normalized = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ru";
        currentLanguage = normalized;
        current = normalized == "en" ? LocalizationStrings.English : LocalizationStrings.Russian;
        ApplyResources();
        if (notify) {
            LanguageChanged?.Invoke();
        }
    }

    public static string Get(string key) {
        if (current.TryGetValue(key, out string? value)) {
            return value;
        }
        IReadOnlyDictionary<string, string> fallback = currentLanguage == "en"
            ? LocalizationStrings.Russian
            : LocalizationStrings.English;
        return fallback.TryGetValue(key, out value) ? value : key;
    }

    public static string Format(string key, params object?[] args) {
        return string.Format(CultureInfo.CurrentCulture, Get(key), args);
    }

    public static IReadOnlyCollection<string> GetKeys(string language) {
        IReadOnlyDictionary<string, string> source = string.Equals(language, "en", StringComparison.OrdinalIgnoreCase)
            ? LocalizationStrings.English
            : LocalizationStrings.Russian;
        return source.Keys.ToArray();
    }

    public static void ApplyResources() {
        if (Application.Current?.Resources is not { } resources) {
            return;
        }
        foreach (KeyValuePair<string, string> item in current) {
            resources["Loc_" + item.Key.Replace('.', '_')] = item.Value;
        }
    }
}

public static class Loc {

    public static string T(string key) => LocalizationManager.Get(key);

    public static string F(string key, params object?[] args) => LocalizationManager.Format(key, args);
}
