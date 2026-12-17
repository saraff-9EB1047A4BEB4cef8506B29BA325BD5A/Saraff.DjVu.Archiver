using System;
using System.IO;

namespace Saraff.DjVu.Archiver.App.Services;

public static class ArchivePathSuggestions {

    public static string Suggest(string source) {
        string fullPath = Path.GetFullPath(source);
        if (Directory.Exists(fullPath)) {
            string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(name)) {
                name = "archive";
            }
            string parent = Path.GetDirectoryName(trimmed) ?? trimmed;
            return Path.Combine(parent, name + ".djvu");
        }
        string directory = Path.GetDirectoryName(fullPath) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(baseName)) {
            baseName = "archive";
        }
        return Path.Combine(directory, baseName + ".djvu");
    }

    public static string SuggestDirectory(string source) {
        string fullPath = Path.GetFullPath(source);
        if (Directory.Exists(fullPath)) {
            string trimmed = Path.TrimEndingDirectorySeparator(fullPath);
            string name = Path.GetFileName(trimmed);
            if (string.IsNullOrWhiteSpace(name)) {
                name = "archive";
            }
            string parent = Path.GetDirectoryName(trimmed) ?? trimmed;
            return Path.Combine(parent, name + "-djvu");
        }
        string directory = Path.GetDirectoryName(fullPath) ?? "";
        string baseName = Path.GetFileNameWithoutExtension(fullPath);
        if (string.IsNullOrWhiteSpace(baseName)) {
            baseName = "archive";
        }
        return Path.Combine(directory, baseName + "-djvu");
    }
}
