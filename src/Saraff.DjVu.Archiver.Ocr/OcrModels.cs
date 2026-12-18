using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Saraff.DjVu;
using Saraff.DjVu.Archiver.Archives;

namespace Saraff.DjVu.Archiver.Ocr;

/// <summary>
/// Describes a recognized word with a top-left pixel box.
/// </summary>
public sealed record OcrWord(
    string Text,
    int X,
    int Y,
    int Width,
    int Height,
    float Confidence);

/// <summary>
/// Describes a recognized text line.
/// </summary>
public sealed record OcrLine(IReadOnlyList<OcrWord> Words);

/// <summary>
/// Describes recognized page content.
/// </summary>
public sealed record OcrPage(IReadOnlyList<OcrLine> Lines);

/// <summary>
/// Describes an installed Tesseract language model.
/// </summary>
public sealed record OcrLanguageInfo(
    string Code,
    string Name,
    string FilePath,
    long SizeBytes) {

    /// <summary>
    /// Gets a human-readable label for the language.
    /// </summary>
    public string DisplayName => string.IsNullOrEmpty(this.Name)
        ? this.Code
        : this.Name + " (" + this.Code + ")";
}

/// <summary>
/// Describes an archive page with recognized text.
/// </summary>
public sealed record ArchivePageText(
    int PageIndex,
    string PagePath,
    string PageName,
    string Text,
    bool HasTextLayer);

/// <summary>
/// Describes a text search match inside an archive page.
/// </summary>
public sealed record TextSearchMatch(
    int PageIndex,
    string PagePath,
    string PageName,
    int LineIndex,
    string Snippet,
    int MatchIndex,
    int MatchLength,
    int X,
    int Y,
    int Width,
    int Height);

/// <summary>
/// Options for searching text layers in an archive.
/// </summary>
public sealed class TextSearchOptions {

    public string? NodePath { get; set; }

    public IReadOnlyList<int>? PageIndices { get; set; }

    public bool CaseSensitive { get; set; }

    public bool WholeWord { get; set; }

    public int MaxResults { get; set; }
}

/// <summary>
/// Options for exporting text layers from an archive.
/// </summary>
public sealed class TextExportOptions {

    public string? NodePath { get; set; }

    public IReadOnlyList<string>? NodePaths { get; set; }

    public IReadOnlyList<int>? PageIndices { get; set; }

    public bool IncludePageHeaders { get; set; }

    public string HeaderFormat { get; set; } = "=== Страница {0}: {1} ===";

    public bool IncludeEmptyPages { get; set; } = true;
}

/// <summary>
/// Describes the result of exporting text layers.
/// </summary>
public sealed record TextExportResult(
    int PageCount,
    int ExportedPageCount,
    long CharacterCount);

/// <summary>
/// Manages Tesseract language model files in a tessdata directory.
/// </summary>
public static class OcrLanguageManager {

    private const string Extension = ".traineddata";

    private static readonly IReadOnlyDictionary<string, string> KnownNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) {
            ["ara"] = "Arabic",
            ["ces"] = "Czech",
            ["chi_sim"] = "Chinese (Simplified)",
            ["chi_tra"] = "Chinese (Traditional)",
            ["deu"] = "German",
            ["eng"] = "English",
            ["fra"] = "French",
            ["heb"] = "Hebrew",
            ["ita"] = "Italian",
            ["jpn"] = "Japanese",
            ["kor"] = "Korean",
            ["nld"] = "Dutch",
            ["pol"] = "Polish",
            ["por"] = "Portuguese",
            ["rus"] = "Russian",
            ["spa"] = "Spanish",
            ["swe"] = "Swedish",
            ["tur"] = "Turkish",
            ["ukr"] = "Ukrainian",
        };

    /// <summary>
    /// Lists installed language models in the specified tessdata directory.
    /// </summary>
    public static IReadOnlyList<OcrLanguageInfo> ListLanguages(string? tessdataPath = null) {
        string directory = TesseractOcrEngine.ResolveTessdata(tessdataPath);
        return ListLanguagesFromDirectory(directory);
    }

    /// <summary>
    /// Lists installed language models directly from a tessdata directory.
    /// </summary>
    public static IReadOnlyList<OcrLanguageInfo> ListLanguagesFromDirectory(string tessdataPath) {
        if (string.IsNullOrWhiteSpace(tessdataPath)) {
            throw new ArgumentException("Каталог tessdata не указан.", nameof(tessdataPath));
        }
        if (!Directory.Exists(tessdataPath)) {
            throw new DirectoryNotFoundException("Каталог tessdata не найден: " + tessdataPath);
        }
        var languages = new List<OcrLanguageInfo>();
        foreach (string file in Directory.EnumerateFiles(tessdataPath, "*" + Extension, SearchOption.TopDirectoryOnly)) {
            string code = Path.GetFileNameWithoutExtension(file);
            if (string.IsNullOrWhiteSpace(code)) {
                continue;
            }
            var info = new FileInfo(file);
            languages.Add(new OcrLanguageInfo(
                code,
                ResolveDisplayName(code),
                file,
                info.Exists ? info.Length : 0));
        }
        return languages
            .OrderBy(item => item.Code, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>
    /// Gets the display name for a language code.
    /// </summary>
    public static string ResolveDisplayName(string code) {
        return !string.IsNullOrWhiteSpace(code) && KnownNames.TryGetValue(code, out string? name)
            ? name
            : code;
    }

    /// <summary>
    /// Determines whether a language model is installed.
    /// </summary>
    public static bool IsInstalled(string code, string? tessdataPath = null) {
        string normalized = NormalizeCode(code);
        string directory = TesseractOcrEngine.ResolveTessdata(tessdataPath);
        return File.Exists(Path.Combine(directory, normalized + Extension));
    }

    /// <summary>
    /// Copies a downloaded or supplied traineddata file into tessdata.
    /// </summary>
    public static OcrLanguageInfo AddLanguage(
        string trainedDataFile,
        string? tessdataPath = null,
        bool overwrite = false) {

        if (string.IsNullOrWhiteSpace(trainedDataFile)) {
            throw new ArgumentException("Файл языковой модели не указан.", nameof(trainedDataFile));
        }
        string source = Path.GetFullPath(trainedDataFile);
        if (!File.Exists(source)) {
            throw new FileNotFoundException("Файл языковой модели не найден: " + trainedDataFile, source);
        }
        if (!source.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) {
            throw new ArgumentException(
                "Файл языковой модели должен иметь расширение " + Extension + ": " + Path.GetFileName(source),
                nameof(trainedDataFile));
        }
        string code = NormalizeCode(Path.GetFileNameWithoutExtension(source));
        string directory = string.IsNullOrWhiteSpace(tessdataPath)
            ? ResolveWritableTessdata(null)
            : Path.GetFullPath(tessdataPath!);
        Directory.CreateDirectory(directory);
        string destination = Path.Combine(directory, code + Extension);
        if (!string.Equals(source, destination, StringComparison.OrdinalIgnoreCase)) {
            File.Copy(source, destination, overwrite);
        }
        var info = new FileInfo(destination);
        return new OcrLanguageInfo(
            code,
            ResolveDisplayName(code),
            destination,
            info.Exists ? info.Length : 0);
    }

    /// <summary>
    /// Removes an installed language model.
    /// </summary>
    public static bool RemoveLanguage(string code, string? tessdataPath = null) {
        string normalized = NormalizeCode(code);
        string directory = TesseractOcrEngine.ResolveTessdata(tessdataPath);
        string path = Path.Combine(directory, normalized + Extension);
        if (!File.Exists(path)) {
            return false;
        }
        File.Delete(path);
        return true;
    }

    /// <summary>
    /// Resolves the tessdata directory that can be written to.
    /// </summary>
    public static string ResolveWritableTessdata(string? configuredPath) {
        if (!string.IsNullOrWhiteSpace(configuredPath)) {
            return Path.GetFullPath(configuredPath!);
        }
        try {
            return TesseractOcrEngine.ResolveTessdata();
        } catch (DirectoryNotFoundException) {
            string fallback = Path.Combine(AppContext.BaseDirectory, "tessdata");
            return fallback;
        }
    }

    private static string NormalizeCode(string code) {
        if (string.IsNullOrWhiteSpace(code)) {
            throw new ArgumentException("Код языка OCR не указан.", nameof(code));
        }
        string normalized = code.Trim();
        if (normalized.EndsWith(Extension, StringComparison.OrdinalIgnoreCase)) {
            normalized = normalized.Substring(0, normalized.Length - Extension.Length);
        }
        if (normalized.Length == 0
            || normalized.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0
            || normalized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) {
            throw new ArgumentException("Некорректный код языка OCR: " + code, nameof(code));
        }
        return normalized;
    }
}

/// <summary>
/// Searches and exports recognized text layers of an archive.
/// </summary>
public static class ArchiveTextService {

    /// <summary>
    /// Reads text layers of the selected archive pages.
    /// </summary>
    public static IReadOnlyList<ArchivePageText> ReadPages(
        string archivePath,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        options ??= new TextSearchOptions();
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(info.Tree, options.NodePath, options.PageIndices);
        var pageMap = info.Tree.EnumeratePages().ToDictionary(page => page.PageIndex);
        var result = new List<ArchivePageText>(pageIndexes.Count);
        using (DjVuDocument document = DocumentAccess.Open(archivePath)) {
            int processed = 0;
            foreach (int pageIndex in pageIndexes) {
                cancellationToken.ThrowIfCancellationRequested();
                string? text = document.GetPagePlainText(pageIndex);
                bool hasText = !string.IsNullOrWhiteSpace(text);
                pageMap.TryGetValue(pageIndex, out ArchivePage? page);
                result.Add(new ArchivePageText(
                    pageIndex,
                    page?.Path ?? "",
                    page?.Name ?? ("page-" + (pageIndex + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture)),
                    hasText ? text! : "",
                    hasText));
                processed++;
                progress?.Report(new ArchiveProgress(
                    "text",
                    processed,
                    pageIndexes.Count,
                    "Страница " + (pageIndex + 1)));
            }
        }
        return result;
    }

    /// <summary>
    /// Searches recognized text layers for the specified query.
    /// </summary>
    public static IReadOnlyList<TextSearchMatch> Search(
        string archivePath,
        string query,
        TextSearchOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (string.IsNullOrWhiteSpace(query)) {
            throw new ArgumentException("Поисковый запрос не указан.", nameof(query));
        }
        options ??= new TextSearchOptions();
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(info.Tree, options.NodePath, options.PageIndices);
        var pageMap = info.Tree.EnumeratePages().ToDictionary(page => page.PageIndex);
        var matches = new List<TextSearchMatch>();
        using (DjVuDocument document = DocumentAccess.Open(archivePath)) {
            int processed = 0;
            foreach (int pageIndex in pageIndexes) {
                cancellationToken.ThrowIfCancellationRequested();
                pageMap.TryGetValue(pageIndex, out ArchivePage? page);
                string path = page?.Path ?? "";
                string name = page?.Name
                    ?? ("page-" + (pageIndex + 1).ToString("D4", System.Globalization.CultureInfo.InvariantCulture));
                DjVuPageText? pageText = document.GetPageTextInfo(pageIndex);
                if (pageText != null) {
                    SearchPage(pageText, pageIndex, path, name, query, options, matches);
                }
                processed++;
                progress?.Report(new ArchiveProgress(
                    "search",
                    processed,
                    pageIndexes.Count,
                    "Страница " + (pageIndex + 1)));
                if (options.MaxResults > 0 && matches.Count >= options.MaxResults) {
                    break;
                }
            }
        }
        return matches;
    }

    /// <summary>
    /// Writes the plain text of selected archive pages to a writer.
    /// </summary>
    public static TextExportResult Export(
        string archivePath,
        TextWriter writer,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (writer == null) {
            throw new ArgumentNullException(nameof(writer));
        }
        options ??= new TextExportOptions();
        ArchiveInfo info = ArchiveInspector.Read(archivePath);
        IReadOnlyList<int> pageIndexes = ResolvePages(
            info.Tree,
            options.NodePath,
            options.PageIndices,
            options.NodePaths);
        var pageMap = info.Tree.EnumeratePages().ToDictionary(page => page.PageIndex);
        int exported = 0;
        long characters = 0;
        bool wroteAnything = false;
        using (DjVuDocument document = DocumentAccess.Open(archivePath)) {
            int processed = 0;
            foreach (int pageIndex in pageIndexes) {
                cancellationToken.ThrowIfCancellationRequested();
                string? text = document.GetPagePlainText(pageIndex);
                bool hasText = !string.IsNullOrWhiteSpace(text);
                pageMap.TryGetValue(pageIndex, out ArchivePage? page);
                string path = page?.Path ?? "";
                if (hasText || options.IncludeEmptyPages) {
                    if (wroteAnything) {
                        writer.WriteLine();
                        writer.WriteLine();
                    }
                    if (options.IncludePageHeaders) {
                        string header = string.Format(
                            System.Globalization.CultureInfo.InvariantCulture,
                            options.HeaderFormat,
                            pageIndex + 1,
                            path);
                        writer.WriteLine(header);
                        writer.WriteLine();
                        characters += header.Length;
                    }
                    if (hasText) {
                        string content = text!.TrimEnd();
                        writer.Write(content);
                        characters += content.Length;
                        writer.WriteLine();
                        wroteAnything = true;
                        exported++;
                    } else if (options.IncludeEmptyPages) {
                        wroteAnything = true;
                        exported++;
                    }
                }
                processed++;
                progress?.Report(new ArchiveProgress(
                    "text",
                    processed,
                    pageIndexes.Count,
                    "Страница " + (pageIndex + 1)));
            }
        }
        return new TextExportResult(pageIndexes.Count, exported, characters);
    }

    /// <summary>
    /// Exports text layers to a UTF-8 text file.
    /// </summary>
    public static TextExportResult ExportToFile(
        string archivePath,
        string outputPath,
        TextExportOptions? options = null,
        CancellationToken cancellationToken = default,
        IProgress<ArchiveProgress>? progress = null) {

        if (archivePath == null) {
            throw new ArgumentNullException(nameof(archivePath));
        }
        if (string.IsNullOrWhiteSpace(outputPath)) {
            throw new ArgumentException("Файл экспорта не указан.", nameof(outputPath));
        }
        string fullOutput = Path.GetFullPath(outputPath);
        string? directory = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(directory)) {
            Directory.CreateDirectory(directory);
        }
        string temporary = fullOutput + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            TextExportResult result;
            using (var writer = new StreamWriter(
                temporary,
                append: false,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))) {
                result = Export(archivePath, writer, options, cancellationToken, progress);
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(fullOutput)) {
                File.Replace(temporary, fullOutput, null);
            } else {
                File.Move(temporary, fullOutput);
            }
            return result;
        } catch {
            try {
                File.Delete(temporary);
            } catch (IOException) {
            } catch (UnauthorizedAccessException) {
            }
            throw;
        }
    }

    private static void SearchPage(
        DjVuPageText pageText,
        int pageIndex,
        string pagePath,
        string pageName,
        string query,
        TextSearchOptions options,
        List<TextSearchMatch> matches) {

        StringComparison comparison = options.CaseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;
        int lineIndex = 0;
        foreach (DjVuTextLine line in pageText.Lines) {
            var words = line.Words;
            if (words.Count == 0) {
                lineIndex++;
                continue;
            }
            var builder = new StringBuilder();
            var wordStarts = new List<(int Start, int Length, DjVuTextWord Word)>(words.Count);
            foreach (DjVuTextWord word in words) {
                if (string.IsNullOrEmpty(word.Text)) {
                    continue;
                }
                if (builder.Length != 0) {
                    builder.Append(' ');
                }
                int start = builder.Length;
                builder.Append(word.Text);
                wordStarts.Add((start, word.Text.Length, word));
            }
            string lineText = builder.ToString();
            int searchFrom = 0;
            while (searchFrom <= lineText.Length - query.Length) {
                int matchIndex = lineText.IndexOf(query, searchFrom, comparison);
                if (matchIndex < 0) {
                    break;
                }
                int matchEnd = matchIndex + query.Length;
                if (options.WholeWord && !IsWholeWord(lineText, matchIndex, matchEnd)) {
                    searchFrom = matchIndex + 1;
                    continue;
                }
                int minX = int.MaxValue;
                int minY = int.MaxValue;
                int maxX = 0;
                int maxY = 0;
                foreach ((int start, int length, DjVuTextWord word) in wordStarts) {
                    if (start + length <= matchIndex || start >= matchEnd) {
                        continue;
                    }
                    minX = Math.Min(minX, word.X);
                    minY = Math.Min(minY, word.Y);
                    maxX = Math.Max(maxX, word.X + word.Width);
                    maxY = Math.Max(maxY, word.Y + word.Height);
                }
                if (minX == int.MaxValue) {
                    minX = 0;
                    minY = 0;
                    maxX = 1;
                    maxY = 1;
                }
                matches.Add(new TextSearchMatch(
                    pageIndex,
                    pagePath,
                    pageName,
                    lineIndex,
                    BuildSnippet(lineText, matchIndex, query.Length),
                    matchIndex,
                    query.Length,
                    minX,
                    minY,
                    Math.Max(1, maxX - minX),
                    Math.Max(1, maxY - minY)));
                if (options.MaxResults > 0 && matches.Count >= options.MaxResults) {
                    return;
                }
                searchFrom = matchIndex + Math.Max(1, query.Length);
            }
            lineIndex++;
        }
    }

    private static bool IsWholeWord(string text, int start, int end) {
        if (start > 0 && char.IsLetterOrDigit(text[start - 1])) {
            return false;
        }
        if (end < text.Length && char.IsLetterOrDigit(text[end])) {
            return false;
        }
        return true;
    }

    private static string BuildSnippet(string lineText, int matchIndex, int matchLength) {
        const int context = 40;
        int start = Math.Max(0, matchIndex - context);
        int end = Math.Min(lineText.Length, matchIndex + matchLength + context);
        string snippet = lineText.Substring(start, end - start);
        if (start > 0) {
            snippet = "…" + snippet;
        }
        if (end < lineText.Length) {
            snippet += "…";
        }
        return snippet;
    }

    internal static IReadOnlyList<int> ResolvePages(
        ArchiveTree tree,
        string? nodePath,
        IReadOnlyList<int>? pageIndices,
        IReadOnlyList<string>? nodePaths = null) {

        tree.RefreshPageIndices();
        if (pageIndices != null) {
            var pages = tree.EnumeratePages().ToDictionary(page => page.PageIndex);
            foreach (int index in pageIndices) {
                if (!pages.ContainsKey(index)) {
                    throw new ArgumentOutOfRangeException(nameof(pageIndices));
                }
            }
            return pageIndices.Distinct().OrderBy(index => index).ToArray();
        }
        if (nodePaths is { Count: > 0 }) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    nodePaths,
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        if (!string.IsNullOrWhiteSpace(nodePath)) {
            return ArchivePageResolver.ResolvePages(
                    tree,
                    new[] { nodePath! },
                    path => new InvalidOperationException("Узел архива не найден: " + path))
                .Select(page => page.PageIndex)
                .ToArray();
        }
        return tree.EnumeratePages().Select(page => page.PageIndex).ToArray();
    }
}
