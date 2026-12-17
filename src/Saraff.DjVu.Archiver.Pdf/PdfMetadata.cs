using System;
using System.Collections.Generic;
using System.Globalization;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Pdf;

/// <summary>
/// Standard PDF document information dictionary fields.
/// </summary>
public sealed class PdfMetadata {

    public string? Title { get; set; }

    public string? Author { get; set; }

    public string? Subject { get; set; }

    public string? Keywords { get; set; }

    public string? Creator { get; set; }

    public string? Producer { get; set; }

    public string? CreationDate { get; set; }

    public string? ModDate { get; set; }

    /// <summary>
    /// Gets whether all metadata fields are empty.
    /// </summary>
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(this.Title)
        && string.IsNullOrWhiteSpace(this.Author)
        && string.IsNullOrWhiteSpace(this.Subject)
        && string.IsNullOrWhiteSpace(this.Keywords)
        && string.IsNullOrWhiteSpace(this.Creator)
        && string.IsNullOrWhiteSpace(this.Producer)
        && string.IsNullOrWhiteSpace(this.CreationDate)
        && string.IsNullOrWhiteSpace(this.ModDate);

    /// <summary>
    /// Converts the metadata to archive document metadata entries.
    /// </summary>
    public IReadOnlyDictionary<string, string> ToArchiveMetadata() {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(result, ArchiveMetadataKeys.Title, this.Title);
        Add(result, ArchiveMetadataKeys.Author, this.Author);
        Add(result, ArchiveMetadataKeys.Subject, this.Subject);
        Add(result, ArchiveMetadataKeys.Keywords, this.Keywords);
        Add(result, ArchiveMetadataKeys.Creator, this.Creator);
        Add(result, ArchiveMetadataKeys.Producer, this.Producer);
        Add(result, ArchiveMetadataKeys.CreationDate, this.CreationDate);
        Add(result, ArchiveMetadataKeys.ModDate, this.ModDate);
        return result;
    }

    /// <summary>
    /// Reads standard metadata fields from archive document metadata.
    /// </summary>
    public static PdfMetadata FromArchiveMetadata(IReadOnlyDictionary<string, string> metadata) {
        if (metadata == null) {
            throw new ArgumentNullException(nameof(metadata));
        }
        return new PdfMetadata {
            Title = Find(metadata, ArchiveMetadataKeys.Title, "title"),
            Author = Find(metadata, ArchiveMetadataKeys.Author, "author"),
            Subject = Find(metadata, ArchiveMetadataKeys.Subject, "subject"),
            Keywords = Find(metadata, ArchiveMetadataKeys.Keywords, "keywords"),
            Creator = Find(metadata, ArchiveMetadataKeys.Creator, "creator"),
            Producer = Find(metadata, ArchiveMetadataKeys.Producer, "producer"),
            CreationDate = Find(
                metadata,
                ArchiveMetadataKeys.CreationDate,
                "CreationDate",
                "creationDate",
                "CreateDate"),
            ModDate = Find(
                metadata,
                ArchiveMetadataKeys.ModDate,
                "ModDate",
                "modDate",
                "ModifiedDate",
                "ModificationDate"),
        };
    }

    /// <summary>
    /// Parses a PDF date string or an ISO date into a local date value for export.
    /// </summary>
    internal static DateTime? TryParseDate(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            return null;
        }
        string text = value!.Trim();
        if (text.StartsWith("D:", StringComparison.OrdinalIgnoreCase)) {
            text = text.Substring(2);
            int timezoneIndex = text.IndexOfAny(new[] { '+', '-', 'Z', 'z' });
            string zone = "";
            if (timezoneIndex >= 0) {
                zone = text.Substring(timezoneIndex);
                text = text.Substring(0, timezoneIndex);
            }
            string[] formats = {
                "yyyyMMddHHmmss",
                "yyyyMMddHHmm",
                "yyyyMMddHH",
                "yyyyMMdd",
                "yyyyMM",
                "yyyy",
            };
            if (DateTime.TryParseExact(
                text,
                formats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces,
                out DateTime parsedDate)) {
                return ApplyPdfTimeZone(parsedDate, zone);
            }
        }
        if (DateTime.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
            out DateTime parsed)) {
            return parsed;
        }
        return null;
    }

    private static DateTime ApplyPdfTimeZone(DateTime value, string zone) {
        if (string.IsNullOrEmpty(zone)) {
            return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
        }
        if (zone is "Z" or "z") {
            return DateTime.SpecifyKind(value, DateTimeKind.Utc).ToLocalTime();
        }
        int sign = zone[0] == '-' ? -1 : 1;
        string digits = zone.Substring(1).Replace("'", "");
        if (digits.Length >= 2
            && int.TryParse(digits.Substring(0, 2), NumberStyles.None, CultureInfo.InvariantCulture, out int hours)) {
            int minutes = 0;
            if (digits.Length >= 4
                && !int.TryParse(digits.Substring(2, 2), NumberStyles.None, CultureInfo.InvariantCulture, out minutes)) {
                return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            }
            if (minutes < 0 || minutes > 59) {
                return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            }
            try {
                var offset = new TimeSpan(hours, minutes, 0);
                return new DateTimeOffset(value, sign > 0 ? offset : -offset).LocalDateTime;
            } catch (ArgumentOutOfRangeException) {
                return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
            }
        }
        return DateTime.SpecifyKind(value, DateTimeKind.Unspecified);
    }

    private static void Add(Dictionary<string, string> target, string key, string? value) {
        if (!string.IsNullOrWhiteSpace(value)) {
            target[key] = value!.Trim();
        }
    }

    private static string? Find(
        IReadOnlyDictionary<string, string> metadata,
        params string[] keys) {

        foreach (string key in keys) {
            if (metadata.TryGetValue(key, out string? value)) {
                return value;
            }
        }
        foreach (KeyValuePair<string, string> item in metadata) {
            foreach (string key in keys) {
                if (string.Equals(item.Key, key, StringComparison.OrdinalIgnoreCase)) {
                    return item.Value;
                }
            }
        }
        return null;
    }
}
