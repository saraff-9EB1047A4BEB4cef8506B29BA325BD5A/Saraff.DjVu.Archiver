using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Saraff.DjVu.Archiver.Paths;

namespace Saraff.DjVu.Archiver.Extraction;

/// <summary>
/// Resolves output-file conflicts during extraction.
/// </summary>
public static class ExtractionConflictResolver {

    /// <summary>
    /// Resolves conflicts with files that already exist in the destination.
    /// </summary>
    public static ExtractionPlan ResolveExistingFiles(
        ExtractionPlan plan,
        bool overwrite,
        Func<ExtractionConflict, ExtractionConflictResolution>? resolveConflict,
        CancellationToken cancellationToken = default) {

        if (plan == null) {
            throw new ArgumentNullException(nameof(plan));
        }
        if (overwrite) {
            return plan;
        }

        var used = new HashSet<string>(
            plan.Items.Select(item => item.RelativeOutputPath),
            ArchivePathSanitizer.OutputPathComparer);
        var items = new List<ExtractionItem>(plan.Items.Count);
        var warnings = new List<string>(plan.Warnings);
        bool changed = false;
        bool skipAll = false;
        bool overwriteAll = false;

        foreach (ExtractionItem item in plan.Items) {
            cancellationToken.ThrowIfCancellationRequested();
            string relative = item.RelativeOutputPath;
            string fullPath = item.FullOutputPath;
            bool skip = false;
            while (File.Exists(fullPath)) {
                cancellationToken.ThrowIfCancellationRequested();
                if (overwriteAll) {
                    break;
                }
                if (skipAll) {
                    used.Remove(relative);
                    warnings.Add(
                        $"The output file '{fullPath}' was skipped because it already exists.");
                    skip = true;
                    changed = true;
                    break;
                }
                if (resolveConflict == null) {
                    throw new IOException("Файл уже существует: " + fullPath);
                }
                ExtractionConflictResolution resolution = resolveConflict(
                    new ExtractionConflict(relative, fullPath, IsSourceArchive: false));
                cancellationToken.ThrowIfCancellationRequested();
                switch (resolution.Action) {
                    case ExtractionConflictAction.Cancel:
                        throw new OperationCanceledException(cancellationToken);
                    case ExtractionConflictAction.Skip:
                    case ExtractionConflictAction.SkipAll:
                        if (resolution.Action == ExtractionConflictAction.SkipAll) {
                            skipAll = true;
                        }
                        used.Remove(relative);
                        warnings.Add(
                            $"The output file '{fullPath}' was skipped because it already exists.");
                        skip = true;
                        changed = true;
                        break;
                    case ExtractionConflictAction.Overwrite:
                    case ExtractionConflictAction.OverwriteAll:
                        if (resolution.Action == ExtractionConflictAction.OverwriteAll) {
                            overwriteAll = true;
                        }
                        break;
                    case ExtractionConflictAction.Rename:
                        if (string.IsNullOrWhiteSpace(resolution.RelativeOutputPath)) {
                            throw new InvalidOperationException(
                                "A new output name is required to resolve the conflict.");
                        }
                        used.Remove(relative);
                        string sanitized = ArchivePathSanitizer.SanitizeRelativePath(
                            resolution.RelativeOutputPath!.Replace('\\', '/'));
                        relative = ArchivePathSanitizer.MakeUniqueRelativePath(sanitized, used);
                        fullPath = ArchivePathSanitizer.ResolveUnderRoot(plan.DestinationRoot, relative);
                        changed = true;
                        break;
                    default:
                        throw new ArgumentOutOfRangeException(nameof(resolution));
                }
                if (skip || resolution.Action is ExtractionConflictAction.Overwrite
                    or ExtractionConflictAction.OverwriteAll) {
                    break;
                }
            }
            if (skip) {
                continue;
            }
            if (string.Equals(relative, item.RelativeOutputPath, StringComparison.Ordinal)) {
                items.Add(item);
            } else {
                warnings.Add(
                    $"The output path '{item.RelativeOutputPath}' was renamed to '{relative}' to avoid a collision.");
                items.Add(new ExtractionItem(item.Page, relative, fullPath, item.WasSanitized));
            }
        }

        return changed
            ? new ExtractionPlan(plan.DestinationRoot, items, warnings, plan.Directories)
            : plan;
    }
}
