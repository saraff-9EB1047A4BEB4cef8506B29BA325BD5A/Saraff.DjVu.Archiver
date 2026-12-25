using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Saraff.DjVu.Archiver.VirtualFileSystem;

namespace Saraff.DjVu.Archiver.Cli;

internal sealed partial class CliApplication {

    private int MountCommand(string[] args) {
        if (args.Length == 0) {
            PrintMountUsage();
            return 2;
        }
        ParsedArguments parsed = ParsedArguments.Parse(args);
        if (parsed.Has("--detach")) {
            Console.Error.WriteLine("Фоновый режим --detach пока не поддерживается; используйте foreground-режим или GUI.");
            return 2;
        }
        if (parsed.Positionals.Count == 0 || parsed.Positionals.Count > 2) {
            PrintMountUsage();
            return 2;
        }
        string archivePath = parsed.Positionals[0];
        string? mountPoint = null;
        if (parsed.Has("--mountpoint")) {
            mountPoint = parsed.GetValue("--mountpoint");
            if (string.IsNullOrWhiteSpace(mountPoint)) {
                throw new ArgumentException("Укажите значение --mountpoint: --mountpoint <X:|dir>.");
            }
        }
        if (parsed.Positionals.Count == 2) {
            if (mountPoint != null) {
                throw new ArgumentException("Точка монтирования указана дважды.");
            }
            mountPoint = parsed.Positionals[1];
        }

        bool writableFlag = parsed.Has("--writable");
        bool readOnlyFlag = parsed.Has("--readonly");
        if (writableFlag && readOnlyFlag) {
            throw new ArgumentException("Параметры --writable и --readonly взаимоисключающие.");
        }
        bool writable = writableFlag;
        bool allowDelete = parsed.Has("--allow-delete");
        MountConflictPolicy conflictPolicy = MountConflictPolicy.Error;
        if (parsed.Has("--conflict")) {
            conflictPolicy = ParseConflictPolicy(parsed.GetValue("--conflict"));
        }
        MountView view = parsed.Has("--view")
            ? ParseMountView(parsed.GetValue("--view"))
            : (writable ? MountView.Original : MountView.DjVu);
        MountImageFormat? format = null;
        if (parsed.Has("--format")) {
            format = ParseMountFormat(parsed.GetValue("--format"));
        }
        int? dpi = null;
        if (parsed.Has("--dpi")) {
            string? dpiText = parsed.GetValue("--dpi");
            if (!int.TryParse(dpiText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsedDpi)
                || parsedDpi < 25
                || parsedDpi > 6000) {
                throw new ArgumentException("Некорректное значение --dpi: " + dpiText + ". Допустимо 25..6000.");
            }
            dpi = parsedDpi;
        }
        if (view == MountView.Rendered && format == null) {
            throw new ArgumentException("Для view rendered укажите --format png|jpeg|tiff|bmp|webp.");
        }
        if (view != MountView.Rendered && format != null) {
            throw new ArgumentException("--format используется только с view rendered.");
        }
        if ((view is MountView.Original or MountView.Rendered) && dpi == null) {
            throw new ArgumentException("Для view original/rendered укажите --dpi N.");
        }
        long cacheLimit = 1024L * 1024L * 1024L;
        if (parsed.Has("--cache-limit")) {
            cacheLimit = ParseByteSize(parsed.GetValue("--cache-limit"));
        }
        string? cacheDirectory = parsed.GetValue("--cache");
        if (parsed.Has("--cache") && string.IsNullOrWhiteSpace(cacheDirectory)) {
            throw new ArgumentException("Укажите значение --cache: --cache <dir>.");
        }

        var options = new MountOptions {
            ArchivePath = archivePath,
            MountPoint = string.IsNullOrWhiteSpace(mountPoint) ? null : mountPoint,
            View = view,
            Format = format,
            Dpi = dpi,
            Label = parsed.GetValue("--label") ?? MountOptions.DefaultLabel,
            CacheDirectory = cacheDirectory,
            CacheLimitBytes = cacheLimit,
            Writable = writable,
            AllowDelete = allowDelete,
            ConflictPolicy = conflictPolicy,
        };
        options.Validate();

        bool json = parsed.Has("--json");
        MountLease lease = this._services.MountService.Mount(options);
        using (lease) {
            MountStatus status = lease.Status;
            if (json) {
                Console.Out.WriteLine(JsonSerializer.Serialize(new {
                    product = ProductName,
                    mounted = true,
                    archive = status.ArchivePath,
                    mountPoint = status.MountPoint,
                    view = status.View,
                    format = status.Format,
                    dpi = status.Dpi,
                    label = status.Label,
                    readOnly = status.IsReadOnly,
                    processId = status.ProcessId,
                }, JsonOptions));
            } else if (!Quiet) {
                Console.Out.WriteLine(
                    "Смонтировано: " + status.ArchivePath + " -> " + status.MountPoint
                    + " (view=" + status.View + ", " + (status.IsReadOnly ? "read-only" : "read-write") + ").");
                if (!status.IsReadOnly) {
                    Console.Out.WriteLine(
                        "Запись включена: изменения сохраняются пакетно; для удаления используйте --allow-delete.");
                }
                Console.Out.WriteLine("Для отмонтирования: dvfolio unmount \"" + status.MountPoint + "\"");
            }
            using var cancellation = new ConsoleCancellation();
            using var registration = cancellation.Token.Register(
                () => _ = lease.UnmountAsync(CancellationToken.None));
            try {
                lease.WaitForTerminationAsync(CancellationToken.None).GetAwaiter().GetResult();
            } catch (MountStaleException exception) {
                Console.Error.WriteLine(exception.Message);
                return 5;
            } catch (MountException exception) {
                Console.Error.WriteLine(exception.Message);
                return 1;
            }
            if (!json && !Quiet) {
                Console.Out.WriteLine("Монтирование завершено: " + status.MountPoint);
            }
        }
        return 0;
    }

    private int UnmountCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        string? target = parsed.GetValue("--mountpoint");
        if (string.IsNullOrWhiteSpace(target) && parsed.Positionals.Count > 0) {
            target = parsed.Positionals[0];
        }
        if (string.IsNullOrWhiteSpace(target)) {
            Console.Error.WriteLine("Использование: dvfolio unmount <X:|dir|archive.djvu> [--force] [--json]");
            return 2;
        }
        bool json = parsed.Has("--json");
        bool force = parsed.Has("--force");
        bool unmounted = this._services.MountService
            .UnmountAsync(target!, CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        if (!unmounted && force) {
            unmounted = this._services.MountService.ForceUnmount(target!);
        }
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                unmounted,
                target,
            }, JsonOptions));
            return unmounted ? 0 : 1;
        }
        if (unmounted) {
            Console.Out.WriteLine("Отмонтировано: " + target);
            return 0;
        }
        Console.Error.WriteLine("Монтирование не найдено или не удалось отмонтировать: " + target);
        return 1;
    }

    private int MountsCommand(string[] args) {
        ParsedArguments parsed = ParsedArguments.Parse(args);
        bool json = parsed.Has("--json");
        IReadOnlyList<MountStatus> mounts = this._services.MountService.List();
        if (json) {
            Console.Out.WriteLine(JsonSerializer.Serialize(new {
                product = ProductName,
                mounts = mounts.Select(item => new {
                    archive = item.ArchivePath,
                    mountPoint = item.MountPoint,
                    view = item.View,
                    format = item.Format,
                    dpi = item.Dpi,
                    label = item.Label,
                    processId = item.ProcessId,
                    started = item.StartedUtc,
                    readOnly = item.IsReadOnly,
                    stale = item.IsStale,
                }),
            }, JsonOptions));
            return 0;
        }
        if (mounts.Count == 0) {
            Console.Out.WriteLine("Активных монтирований нет.");
            return 0;
        }
        foreach (MountStatus status in mounts) {
            Console.Out.WriteLine(
                status.MountPoint
                + " <- " + status.ArchivePath
                + " [view=" + status.View
                + (status.Dpi.HasValue ? ", dpi=" + status.Dpi.Value.ToString(CultureInfo.InvariantCulture) : "")
                + (status.Format != null ? ", format=" + status.Format : "")
                + ", " + (status.IsReadOnly ? "read-only" : "read-write")
                + ", pid=" + status.ProcessId.ToString(CultureInfo.InvariantCulture)
                + (status.IsStale ? ", STALE: требуется перемонтирование" : "")
                + (string.IsNullOrWhiteSpace(status.WriteError) ? "" : ", write-error: " + status.WriteError)
                + "]");
        }
        return 0;
    }

    private static void PrintMountUsage() {
        Console.Error.WriteLine(
            "Использование: dvfolio mount <archive.djvu> [X: | <dir>] "
            + "[--view djvu|original|rendered] [--format png|jpeg|tiff|bmp|webp] [--dpi N] "
            + "[--mountpoint <X:|dir>] [--label <text>] [--cache <dir>] [--cache-limit <bytes>] "
            + "[--writable --conflict error|replace --allow-delete] [--readonly] [--json]");
    }

    private static MountConflictPolicy ParseConflictPolicy(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --conflict: error или replace.");
        }
        return value!.Trim().ToLowerInvariant() switch {
            "error" => MountConflictPolicy.Error,
            "replace" => MountConflictPolicy.Replace,
            _ => throw new ArgumentException("Некорректное значение --conflict: " + value + ". Допустимо: error, replace."),
        };
    }

    private static MountView ParseMountView(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            return MountView.DjVu;
        }
        return value!.Trim().ToLowerInvariant() switch {
            "djvu" or "djv" => MountView.DjVu,
            "original" => MountView.Original,
            "rendered" or "render" => MountView.Rendered,
            _ => throw new ArgumentException("Некорректное значение --view: " + value + ". Допустимо: djvu, original, rendered."),
        };
    }

    private static MountImageFormat ParseMountFormat(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --format: png, jpeg, tiff, bmp или webp.");
        }
        return value!.Trim().ToLowerInvariant() switch {
            "png" => MountImageFormat.Png,
            "jpg" or "jpeg" => MountImageFormat.Jpeg,
            "tif" or "tiff" => MountImageFormat.Tiff,
            "bmp" => MountImageFormat.Bmp,
            "webp" => MountImageFormat.WebP,
            _ => throw new ArgumentException("Некорректное значение --format: " + value + ". Допустимо: png, jpeg, tiff, bmp, webp."),
        };
    }

    private static long ParseByteSize(string? value) {
        if (string.IsNullOrWhiteSpace(value)) {
            throw new ArgumentException("Укажите значение --cache-limit, например 1G.");
        }
        string text = value!.Trim();
        long multiplier = 1;
        char suffix = char.ToUpperInvariant(text[^1]);
        if (suffix is 'K' or 'M' or 'G' or 'T') {
            text = text.Substring(0, text.Length - 1).Trim();
            multiplier = suffix switch {
                'K' => 1024L,
                'M' => 1024L * 1024L,
                'G' => 1024L * 1024L * 1024L,
                'T' => 1024L * 1024L * 1024L * 1024L,
                _ => 1L,
            };
        }
        if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long size) || size < 0) {
            throw new ArgumentException("Некорректное значение --cache-limit: " + value);
        }
        return checked(size * multiplier);
    }
}
