using System;
using System.Collections.Generic;
using System.Text;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

internal static class VfsNameSanitizer {

    private const int MaxUtf16Length = 255;
    private const int MaxUtf8Bytes = 255;

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase) {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Sanitize(string name) {
        if (name == null) {
            throw new ArgumentNullException(nameof(name));
        }
        string normalized = name.Normalize(NormalizationForm.FormC);
        var builder = new StringBuilder(normalized.Length);
        foreach (char value in normalized) {
            bool invalid = value < 0x20
                || value is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*';
            builder.Append(invalid ? '_' : value);
        }
        string result = builder.ToString().TrimEnd(' ', '.');
        if (result.Length == 0) {
            result = "_";
        }
        int dot = result.IndexOf('.');
        string baseName = dot >= 0 ? result.Substring(0, dot) : result;
        if (ReservedNames.Contains(baseName)) {
            result = "_" + result;
        }
        return Truncate(result);
    }

    public static string MakeUnique(string candidate, HashSet<string> used) {
        if (used.Add(candidate)) {
            return candidate;
        }
        SplitExtension(candidate, out string stem, out string extension);
        for (int suffix = 2; suffix < 1000000; suffix++) {
            string next = AppendSuffix(stem, " (" + suffix.ToString() + ")", extension);
            if (used.Add(next)) {
                return next;
            }
        }
        throw new InvalidOperationException("Unable to allocate a unique virtual file name.");
    }

    private static string AppendSuffix(string stem, string suffix, string extension) {
        if (extension.Length > 30) {
            stem += extension;
            extension = "";
        }
        string tail = suffix + extension;
        if (tail.Length <= MaxUtf16Length && Encoding.UTF8.GetByteCount(tail) <= MaxUtf8Bytes) {
            string result = stem;
            while (result.Length > 0
                && (result.Length + tail.Length > MaxUtf16Length
                    || Encoding.UTF8.GetByteCount(result + tail) > MaxUtf8Bytes)) {
                int length = result.Length - 1;
                if (length > 0 && char.IsHighSurrogate(result[length - 1])) {
                    length--;
                }
                result = result.Substring(0, length);
            }
            if (result.Length == 0) {
                result = "_";
            }
            string combined = result + tail;
            if (combined.Length <= MaxUtf16Length
                && Encoding.UTF8.GetByteCount(combined) <= MaxUtf8Bytes) {
                return combined;
            }
        }
        return Truncate(stem + tail);
    }

    private static void SplitExtension(string name, out string stem, out string extension) {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1) {
            stem = name;
            extension = "";
            return;
        }
        stem = name.Substring(0, dot);
        extension = name.Substring(dot);
    }

    private static string Truncate(string name) {
        if (name.Length <= MaxUtf16Length && Encoding.UTF8.GetByteCount(name) <= MaxUtf8Bytes) {
            return name;
        }
        SplitExtension(name, out string stem, out string extension);
        if (extension.Length > 30) {
            stem = name;
            extension = "";
        }
        string result = stem;
        while (result.Length > 0
            && (result.Length + extension.Length > MaxUtf16Length
                || Encoding.UTF8.GetByteCount(result + extension) > MaxUtf8Bytes)) {
            int length = result.Length - 1;
            if (length > 0 && char.IsHighSurrogate(result[length - 1])) {
                length--;
            }
            result = result.Substring(0, length);
        }
        if (result.Length == 0) {
            result = "_";
        }
        string combined = result + extension;
        while (combined.Length > MaxUtf16Length || Encoding.UTF8.GetByteCount(combined) > MaxUtf8Bytes) {
            combined = combined.Substring(0, Math.Max(1, combined.Length - 1));
        }
        return combined;
    }
}
