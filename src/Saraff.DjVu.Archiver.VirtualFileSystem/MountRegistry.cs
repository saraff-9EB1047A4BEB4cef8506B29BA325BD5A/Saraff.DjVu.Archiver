using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace Saraff.DjVu.Archiver.VirtualFileSystem;

internal sealed class MountRegistry {

    private static readonly JsonSerializerOptions JsonOptions = new() {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private readonly string filePath;
    private readonly string lockPath;
    private readonly object syncRoot = new();

    public MountRegistry(string stateDirectory) {
        string directory = Path.GetFullPath(stateDirectory);
        Directory.CreateDirectory(directory);
        this.filePath = Path.Combine(directory, "mounts.json");
        this.lockPath = Path.Combine(directory, "mounts.lock");
    }

    public string FilePath => this.filePath;

    public IReadOnlyList<MountStatus> Load() {
        lock (this.syncRoot) {
            return this.LoadCore();
        }
    }

    public void Add(MountStatus status) {
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            var items = this.LoadCore().Where(
                item => !PathComparer.Equals(item.MountPoint, status.MountPoint)).ToList();
            items.Add(status);
            this.SaveCore(items);
        }
    }

    public void Update(string mountPoint, Func<MountStatus, MountStatus> update) {
        if (update == null) {
            throw new ArgumentNullException(nameof(update));
        }
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            List<MountStatus> items = this.LoadCore();
            bool changed = false;
            for (int index = 0; index < items.Count; index++) {
                if (!PathComparer.Equals(items[index].MountPoint, mountPoint)) {
                    continue;
                }
                MountStatus updated = update(items[index]);
                if (!ReferenceEquals(updated, items[index])) {
                    items[index] = updated;
                    changed = true;
                }
            }
            if (changed) {
                this.SaveCore(items);
            }
        }
    }

    public void Remove(string mountPoint) {
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            var items = this.LoadCore().Where(
                item => !PathComparer.Equals(item.MountPoint, mountPoint)).ToList();
            this.SaveCore(items);
        }
    }

    public void RemoveByProcess(int processId, long processStartUtcTicks) {
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            var items = this.LoadCore().Where(
                item => item.ProcessId != processId || item.ProcessStartUtcTicks != processStartUtcTicks).ToList();
            this.SaveCore(items);
        }
    }

    public void RemoveWhere(Func<MountStatus, bool> predicate) {
        if (predicate == null) {
            throw new ArgumentNullException(nameof(predicate));
        }
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            List<MountStatus> items = this.LoadCore();
            int removed = items.RemoveAll(item => predicate(item));
            if (removed > 0) {
                this.SaveCore(items);
            }
        }
    }

    public void Save(IReadOnlyList<MountStatus> items) {
        lock (this.syncRoot) {
            using FileStream? fileLock = this.TryAcquireFileLock();
            if (fileLock == null) {
                return;
            }
            this.SaveCore(items);
        }
    }

    private FileStream? TryAcquireFileLock() {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (true) {
            try {
                return new FileStream(
                    this.lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.None);
            } catch (IOException) when (stopwatch.Elapsed < TimeSpan.FromSeconds(5)) {
                Thread.Sleep(25);
            } catch (IOException) {
                return null;
            } catch (UnauthorizedAccessException) {
                return null;
            }
        }
    }

    private List<MountStatus> LoadCore() {
        try {
            if (!File.Exists(this.filePath)) {
                return new List<MountStatus>();
            }
            string json = File.ReadAllText(this.filePath);
            if (string.IsNullOrWhiteSpace(json)) {
                return new List<MountStatus>();
            }
            return JsonSerializer.Deserialize<List<MountStatus>>(json, JsonOptions)
                ?? new List<MountStatus>();
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException
            || exception is JsonException) {
            return new List<MountStatus>();
        }
    }

    private void SaveCore(IReadOnlyList<MountStatus> items) {
        try {
            string temporary = this.filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string json = JsonSerializer.Serialize(items, JsonOptions);
            File.WriteAllText(temporary, json);
            if (!OperatingSystem.IsWindows()) {
                try {
                    File.SetUnixFileMode(
                        temporary,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite);
                } catch (Exception exception) when (
                    exception is IOException
                    || exception is UnauthorizedAccessException
                    || exception is PlatformNotSupportedException) {
                }
            }
            File.Move(temporary, this.filePath, overwrite: true);
        } catch (Exception exception) when (
            exception is IOException
            || exception is UnauthorizedAccessException) {
        }
    }
}
