using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Saraff.DjVu;

namespace Saraff.DjVu.Archiver.Archives;

/// <summary>
/// Describes the result of an archive integrity check.
/// </summary>
public sealed record ArchiveTestResult(
    string Path,
    bool IsValid,
    int PageCount,
    int CheckedPages,
    bool HasManifest,
    bool IsIndirect,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Validates that an archive can be opened and every page can be decoded.
/// </summary>
public static class ArchiveTester {

    /// <summary>
    /// Tests the archive at the specified path.
    /// </summary>
    public static ArchiveTestResult Test(
        string path,
        CancellationToken cancellationToken = default) {

        if (string.IsNullOrWhiteSpace(path)) {
            throw new ArgumentException("An archive path is required.", nameof(path));
        }
        string fullPath = Path.GetFullPath(path);
        var errors = new List<string>();
        var warnings = new List<string>();
        if (!File.Exists(fullPath)) {
            errors.Add("Файл архива не найден: " + fullPath);
            return new ArchiveTestResult(fullPath, false, 0, 0, false, false, errors, warnings);
        }

        ArchiveInfo info;
        try {
            info = ArchiveInspector.Read(fullPath);
        } catch (Exception exception) when (exception is not OutOfMemoryException && exception is not OperationCanceledException) {
            errors.Add("Не удалось открыть архив: " + exception.Message);
            return new ArchiveTestResult(fullPath, false, 0, 0, false, false, errors, warnings);
        }
        if (info.Warnings != null) {
            warnings.AddRange(info.Warnings);
        }

        int checkedPages = 0;
        try {
            using DjVuDocument document = DocumentAccess.Open(info.Path);
            if (document.PageCount != info.PageCount) {
                errors.Add(
                    "Число страниц документа не совпадает с деревом: "
                    + document.PageCount + " и " + info.PageCount + ".");
            }
            try {
                IReadOnlyDictionary<string, string> metadata = document.GetDocumentMetadata();
                if (metadata.TryGetValue(ArchiveManifestSerializer.TreeMetadataKey, out string? manifest)
                    && !string.IsNullOrWhiteSpace(manifest)) {
                    try {
                        ArchiveTree? parsed = ArchiveManifestSerializer.TryReadFromMetadata(
                            metadata,
                            document.PageCount);
                        if (parsed == null) {
                            errors.Add("Манифест дерева архива не удалось прочитать.");
                        }
                    } catch (Exception exception) when (
                        exception is ArchiveManifestException
                        || exception is ArchiveValidationException
                        || exception is ArgumentException
                        || exception is InvalidOperationException) {
                        errors.Add("Манифест дерева архива повреждён: " + exception.Message);
                    }
                }
            } catch (Exception exception) when (exception is not OutOfMemoryException) {
                errors.Add("Не удалось прочитать метаданные архива: " + exception.Message);
            }
            for (int index = 0; index < info.PageCount; index++) {
                cancellationToken.ThrowIfCancellationRequested();
                try {
                    DjVuPage page = document.OpenPage(index);
                    _ = page.Info.Dpi;
                    _ = page.Info.Width;
                    _ = page.Info.Height;
                    _ = document.RenderPage(index, new DjVuRenderOptions {
                        Dpi = 25,
                        CancellationToken = cancellationToken,
                    });
                    checkedPages++;
                } catch (Exception exception) when (
                    exception is not OutOfMemoryException
                    && exception is not OperationCanceledException) {
                    errors.Add(
                        "Страница " + (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + ": " + exception.Message);
                }
            }
        } catch (OperationCanceledException) {
            throw;
        } catch (Exception exception) when (exception is not OutOfMemoryException) {
            errors.Add("Не удалось открыть документ: " + exception.Message);
        }

        return new ArchiveTestResult(
            info.Path,
            errors.Count == 0,
            info.PageCount,
            checkedPages,
            info.HasManifest,
            info.IsIndirect,
            errors,
            warnings);
    }
}
