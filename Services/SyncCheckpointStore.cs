#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Services;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

/// <summary>
/// Point-in-time snapshot of sync progress for a single configuration, combining the
/// timestamp of the last fully-completed cycle with the set of items already applied
/// during a cycle that may not have finished (e.g. because the process crashed).
/// </summary>
public sealed class SyncCheckpoint
{
    /// <summary>
    /// Gets the timestamp of the last sync cycle that completed successfully end-to-end,
    /// or <see langword="null"/> if no cycle has ever completed for this configuration.
    /// </summary>
    public DateTime? LastSuccessfulSyncAt { get; init; }

    /// <summary>
    /// Gets the set of item keys that have already been applied, possibly during a cycle
    /// that crashed before reaching <see cref="LastSuccessfulSyncAt"/>. Consulted so a
    /// re-run does not double-apply them.
    /// </summary>
    public HashSet<string> AppliedItemKeys { get; init; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Persists sync progress so a crashed cycle can be resumed without re-applying items
/// that were already pushed or pulled.
/// </summary>
public interface ISyncCheckpointStore
{
    /// <summary>
    /// Loads the current checkpoint for a sync configuration.
    /// </summary>
    /// <param name="configId">Identifier of the sync configuration.</param>
    /// <returns>The persisted checkpoint, or an empty checkpoint if none exists yet.</returns>
    SyncCheckpoint LoadCheckpoint(Guid configId);

    /// <summary>
    /// Records that a single item has been applied, flushing to durable storage immediately
    /// so the marker survives a crash that occurs before the cycle finishes.
    /// </summary>
    /// <param name="configId">Identifier of the sync configuration.</param>
    /// <param name="itemKey">Stable key identifying the applied item.</param>
    void MarkItemApplied(Guid configId, string itemKey);

    /// <summary>
    /// Records that a sync cycle finished successfully end-to-end, advancing
    /// <see cref="SyncCheckpoint.LastSuccessfulSyncAt"/> and clearing the per-item markers
    /// accumulated during the cycle, since they are now subsumed by the new timestamp.
    /// </summary>
    /// <param name="configId">Identifier of the sync configuration.</param>
    /// <param name="completedAt">Timestamp the cycle completed at.</param>
    void CompleteCycle(Guid configId, DateTime completedAt);
}

/// <summary>
/// File-backed implementation of <see cref="ISyncCheckpointStore"/>. Per-item markers are
/// appended to a plain-text file, one key per line, with the file flushed and closed on
/// every call so a process crash mid-cycle only ever loses the marker currently being
/// written, never markers already recorded. A torn final line left by such a crash is
/// ignored on load and discarded before the next append. The last-successful-cycle timestamp
/// is stored separately, replaced atomically, and only updated once the whole cycle has finished.
/// Operations for the same configuration are serialized within this process.
/// </summary>
public sealed class SyncCheckpointStore : ISyncCheckpointStore
{
    private readonly string _directory;
    private readonly ConcurrentDictionary<Guid, object> _locks = new();

    /// <summary>
    /// Initializes a new instance of <see cref="SyncCheckpointStore"/>.
    /// </summary>
    /// <param name="directoryPath">
    /// Directory where checkpoint files are stored. Created if it does not exist.
    /// Defaults to a ".sync-checkpoints" folder under the application base directory.
    /// </param>
    public SyncCheckpointStore(string? directoryPath = null)
    {
        _directory = string.IsNullOrWhiteSpace(directoryPath)
            ? Path.Combine(AppContext.BaseDirectory, ".sync-checkpoints")
            : directoryPath;

        Directory.CreateDirectory(_directory);
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException"><paramref name="configId"/> is <see cref="Guid.Empty"/>.</exception>
    public SyncCheckpoint LoadCheckpoint(Guid configId)
    {
        if (configId == Guid.Empty)
            throw new ArgumentException("Configuration id must not be empty.", nameof(configId));

        lock (GetLock(configId))
        {
            DateTime? lastSuccessfulSyncAt = null;
            var statePath = GetStateFilePath(configId);
            if (File.Exists(statePath))
            {
                try
                {
                    var state = JsonSerializer.Deserialize<CheckpointState>(File.ReadAllText(statePath));
                    lastSuccessfulSyncAt = state?.LastSuccessfulSyncAt;
                }
                catch (JsonException)
                {
                    // Unreadable state file: treat as "no cycle completed". The next
                    // CompleteCycle overwrites it, and the worst case is a full re-sync.
                }
            }

            var appliedItemKeys = new HashSet<string>(StringComparer.Ordinal);
            var appliedPath = GetAppliedItemsFilePath(configId);
            if (File.Exists(appliedPath))
            {
                var text = Encoding.UTF8.GetString(ReadCompleteRecords(appliedPath));
                foreach (var line in text.Split('\n'))
                {
                    var key = line.TrimEnd('\r');
                    if (!string.IsNullOrWhiteSpace(key))
                        appliedItemKeys.Add(key);
                }
            }

            return new SyncCheckpoint
            {
                LastSuccessfulSyncAt = lastSuccessfulSyncAt,
                AppliedItemKeys = appliedItemKeys
            };
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException"><paramref name="configId"/> is <see cref="Guid.Empty"/>, or <paramref name="itemKey"/> is empty or contains a carriage return or line feed.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="itemKey"/> is null.</exception>
    public void MarkItemApplied(Guid configId, string itemKey)
    {
        if (configId == Guid.Empty)
            throw new ArgumentException("Configuration id must not be empty.", nameof(configId));
        ArgumentException.ThrowIfNullOrEmpty(itemKey);
        if (itemKey.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("Item key must not contain carriage return or line feed characters.", nameof(itemKey));

        var line = Encoding.UTF8.GetBytes(itemKey + "\n");

        lock (GetLock(configId))
        {
            // Open, append, flush and close on every call so the marker is durable the
            // instant this method returns - if the process dies on the very next line,
            // this item is still recorded as applied on the next run.
            using var stream = new FileStream(GetAppliedItemsFilePath(configId), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            DiscardTornTail(stream);
            stream.Seek(0, SeekOrigin.End);
            stream.Write(line);
            stream.Flush(flushToDisk: true);
        }
    }

    /// <inheritdoc />
    /// <exception cref="ArgumentException"><paramref name="configId"/> is <see cref="Guid.Empty"/>.</exception>
    public void CompleteCycle(Guid configId, DateTime completedAt)
    {
        if (configId == Guid.Empty)
            throw new ArgumentException("Configuration id must not be empty.", nameof(configId));

        var state = new CheckpointState { LastSuccessfulSyncAt = completedAt };
        var json = JsonSerializer.Serialize(state);

        lock (GetLock(configId))
        {
            WriteAtomically(GetStateFilePath(configId), json);

            var appliedPath = GetAppliedItemsFilePath(configId);
            if (File.Exists(appliedPath))
                File.Delete(appliedPath);
        }
    }

    private object GetLock(Guid configId) => _locks.GetOrAdd(configId, _ => new object());

    private string GetStateFilePath(Guid configId) =>
        Path.Combine(_directory, $"{configId:N}.checkpoint.json");

    private string GetAppliedItemsFilePath(Guid configId) =>
        Path.Combine(_directory, $"{configId:N}.applied.jsonl");

    /// <summary>
    /// Writes content to a temp file beside <paramref name="path"/>, flushes it to disk, and
    /// renames it over the destination, so readers see either the old or the new file, never a partial one.
    /// </summary>
    private static void WriteAtomically(string path, string content)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>
    /// Returns the bytes up to and including the last line feed. Anything after it is a
    /// record that was cut short by a crash and is therefore ignored.
    /// </summary>
    private static byte[] ReadCompleteRecords(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var length = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        return length == bytes.Length ? bytes : bytes[..length];
    }

    /// <summary>
    /// Truncates a torn final record so the next append starts on a fresh line instead of
    /// being glued onto the fragment.
    /// </summary>
    private static void DiscardTornTail(FileStream stream)
    {
        if (stream.Length == 0)
            return;

        stream.Seek(-1, SeekOrigin.End);
        if (stream.ReadByte() == '\n')
            return;

        stream.Seek(0, SeekOrigin.Begin);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        stream.SetLength(Array.LastIndexOf(bytes, (byte)'\n') + 1);
    }

    private sealed class CheckpointState
    {
        public DateTime? LastSuccessfulSyncAt { get; set; }
    }
}
