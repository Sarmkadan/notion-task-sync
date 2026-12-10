#nullable enable
// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

namespace NotionTaskSync.Services;

using NotionTaskSync.Domain.Models;
using NotionTaskSync.Domain.Exceptions;
using System;
using System.IO;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

/// <summary>
/// Handles reading and writing task files from the local file system.
/// Supports Markdown format for task storage with metadata headers.
/// </summary>
public class LocalFileService
{
    private readonly string _basePath;
    private const string FileExtension = ".md";

    public LocalFileService(string basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath))
            throw new ArgumentNullException(nameof(basePath));

        _basePath = basePath;
    }

    /// <summary>
    /// Saves a task to a local Markdown file.
    /// Rewrites the file already linked through <see cref="Task.LocalFilePath"/> when it lies inside the base directory.
    /// Otherwise the file is named after the sanitized title; if that file belongs to a different task
    /// (or its ID cannot be read), a suffix of the first 8 hex digits of <see cref="Task.Id"/> is appended instead of overwriting it.
    /// </summary>
    /// <param name="task">The task to save.</param>
    /// <returns>A task representing the asynchronous save operation.</returns>
    /// <exception cref="LocalFileException">Thrown when the target path would resolve outside the base directory or the write fails.</exception>
    public async global::System.Threading.Tasks.Task SaveTaskAsync(Task task)
    {
        if (!task.Validate())
            throw new ValidationException("Invalid task cannot be saved");

        try
        {
            EnsureDirectoryExists();

            var filePath = ResolveTaskFilePath(task);

            var content = FormatTaskAsMarkdown(task);

            await File.WriteAllTextAsync(filePath, content, Encoding.UTF8);
            task.LocalFilePath = filePath;
        }
        catch (Exception ex)
        {
            throw new LocalFileException($"Failed to save task '{task.Title}': {ex.Message}", ex)
            {
                FilePath = task.LocalFilePath
            };
        }
    }

    /// <summary>
    /// Loads a task from a local file by its path.
    /// </summary>
    /// <param name="filePath">The path to the local Markdown file.</param>
    /// <returns>The loaded <see cref="Task"/>, or null if the file does not exist.</returns>
    public async Task<Task?> LoadTaskAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        try
        {
            if (!File.Exists(filePath))
                return null;

            var content = await File.ReadAllTextAsync(filePath, Encoding.UTF8);
            return ParseTaskFromMarkdown(content, filePath);
        }
        catch (Exception ex)
        {
            throw new LocalFileException($"Failed to load task from '{filePath}': {ex.Message}", ex)
            {
                FilePath = filePath
            };
        }
    }

    /// <summary>
    /// Loads all tasks from files in the base directory.
    /// </summary>
    public async Task<List<Task>> LoadAllTasksAsync()
    {
        var tasks = new List<Task>();

        try
        {
            if (!Directory.Exists(_basePath))
                return tasks;

            var files = Directory.GetFiles(_basePath, $"*{FileExtension}");

            foreach (var file in files)
            {
                try
                {
                    var task = await LoadTaskAsync(file);

                    if (task is not null)
                        tasks.Add(task);
                }
                catch
                {
                    // Skip files that fail to load
                    continue;
                }
            }
        }
        catch (Exception ex)
        {
            throw new LocalFileException($"Failed to load tasks from '{_basePath}': {ex.Message}", ex);
        }

        return tasks;
    }

    /// <summary>
    /// Deletes a task file from the local file system.
    /// </summary>
    public async global::System.Threading.Tasks.Task DeleteTaskAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }

            await global::System.Threading.Tasks.Task.CompletedTask;
        }
        catch (Exception ex)
        {
            throw new LocalFileException($"Failed to delete task file: {ex.Message}", ex)
            {
                FilePath = filePath
            };
        }
    }

    /// <summary>
    /// Backs up all task files to a backup directory.
    /// </summary>
    public virtual async Task<string> BackupTasksAsync(string backupDir)
    {
        try
        {
            if (!Directory.Exists(_basePath))
                return string.Empty;

            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            var backupPath = Path.Combine(backupDir, $"tasks_backup_{timestamp}");

            Directory.CreateDirectory(backupPath);

            var files = Directory.GetFiles(_basePath, $"*{FileExtension}");

            foreach (var file in files)
            {
                var fileName = Path.GetFileName(file);
                var backupFilePath = Path.Combine(backupPath, fileName);
                File.Copy(file, backupFilePath, overwrite: true);
            }

            await global::System.Threading.Tasks.Task.CompletedTask;
            return backupPath;
        }
        catch (Exception ex)
        {
            throw new LocalFileException($"Failed to backup tasks: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Gets the last modified time of any task file.
    /// </summary>
    public DateTime GetLastModifiedTime()
    {
        try
        {
            if (!Directory.Exists(_basePath))
                return DateTime.MinValue;

            var files = Directory.GetFiles(_basePath, $"*{FileExtension}");

            if (files.Length == 0)
                return DateTime.MinValue;

            return files
                .Select(f => File.GetLastWriteTimeUtc(f))
                .OrderByDescending(t => t)
                .First();
        }
        catch
        {
            return DateTime.MinValue;
        }
    }

    /// <summary>
    /// Counts the number of task files in the directory.
    /// </summary>
    public int CountTaskFiles()
    {
        try
        {
            if (!Directory.Exists(_basePath))
                return 0;

            return Directory.GetFiles(_basePath, $"*{FileExtension}").Length;
        }
        catch
        {
            return 0;
        }
    }

    /// <summary>
    /// Formats a task as Markdown with metadata headers.
    /// </summary>
    private string FormatTaskAsMarkdown(Task task)
    {
        var sb = new StringBuilder();

        sb.AppendLine($"# {task.Title}");
        sb.AppendLine();
        sb.AppendLine("## Metadata");
        sb.AppendLine($"- **ID**: {task.Id}");
        sb.AppendLine($"- **Status**: {task.Status}");
        sb.AppendLine($"- **Priority**: {task.Priority}");

        if (task.DueDate.HasValue)
        {
            // Date-only values keep the short form; a time component is written in round-trip form.
            var dueDate = task.DueDate.Value;
            var formattedDueDate = dueDate.TimeOfDay == TimeSpan.Zero
                ? dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                : dueDate.ToString("O", CultureInfo.InvariantCulture);

            sb.AppendLine($"- **Due Date**: {formattedDueDate}");
        }

        if (!string.IsNullOrEmpty(task.AssignedTo))
            sb.AppendLine($"- **Assigned To**: {task.AssignedTo}");

        if (!string.IsNullOrEmpty(task.NotionPageId))
            sb.AppendLine($"- **Notion Page**: {task.NotionPageId}");

        sb.AppendLine($"- **Created**: {task.CreatedAt:O}");
        sb.AppendLine($"- **Updated**: {task.UpdatedAt:O}");

        if (!string.IsNullOrEmpty(task.Tags))
            sb.AppendLine($"- **Tags**: {task.Tags}");

        sb.AppendLine();
        sb.AppendLine("## Description");
        sb.AppendLine(task.Description ?? "(No description)");

        return sb.ToString();
    }

    /// <summary>
    /// Parses a task from Markdown content.
    /// </summary>
    private Task ParseTaskFromMarkdown(string content, string filePath)
    {
        var lines = content.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);

        if (lines.Length == 0 || !lines[0].TrimStart().StartsWith("#"))
            throw new LocalFileException($"Malformed task markdown in '{filePath}': missing title heading")
            {
                FilePath = filePath
            };

        var task = new Task
        {
            Title = string.Empty,
            LocalFilePath = filePath,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // Extract title from first line
        task.Title = lines[0].TrimStart('#').Trim();

        // Parse metadata
        var inMetadata = false;
        var inDescription = false;
        var descriptionLines = new List<string>();

        foreach (var line in lines)
        {
            if (line.Contains("## Metadata"))
            {
                inMetadata = true;
                inDescription = false;
                continue;
            }

            if (line.Contains("## Description"))
            {
                inMetadata = false;
                inDescription = true;
                continue;
            }

            if (line.StartsWith("##"))
            {
                inMetadata = false;
                inDescription = false;
            }

            if (inMetadata && line.StartsWith("- **"))
            {
                ParseMetadataLine(task, line);
            }
            else if (inDescription)
            {
                descriptionLines.Add(line);
            }
        }

        var description = string.Join("\n", descriptionLines).Trim();
        task.Description = description == "(No description)" ? null : description;

        return task;
    }

    /// <summary>
    /// Parses a single metadata line from Markdown.
    /// </summary>
    private void ParseMetadataLine(Task task, string line)
    {
        if (line.Contains("**Status**:"))
        {
            var status = GetMetadataValue(line, "Status");

            if (Enum.TryParse<TaskStatus>(status, out var parsedStatus))
                task.Status = parsedStatus;
        }
        else if (line.Contains("**Priority**:"))
        {
            var priority = GetMetadataValue(line, "Priority");

            if (int.TryParse(priority, out var parsedPriority))
                task.Priority = parsedPriority;
        }
        else if (line.Contains("**Due Date**:"))
        {
            var dueDate = GetMetadataValue(line, "Due Date");

            if (DateTime.TryParse(dueDate, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
                task.DueDate = parsedDate;
        }
        else if (line.Contains("**Assigned To**:"))
        {
            task.AssignedTo = GetMetadataValue(line, "Assigned To");
        }
        else if (line.Contains("**Notion Page**:"))
        {
            task.NotionPageId = GetMetadataValue(line, "Notion Page");
        }
        else if (line.Contains("**Tags**:"))
        {
            task.Tags = GetMetadataValue(line, "Tags");
        }
    }

    /// <summary>
    /// Returns the trimmed value that follows the first colon after the <c>**label**</c> marker.
    /// Colons inside the value (e.g. times or URLs) are preserved.
    /// </summary>
    /// <param name="line">A metadata line in the form <c>- **Label**: value</c>.</param>
    /// <param name="label">The label text between the bold markers.</param>
    /// <returns>The trimmed value, or an empty string when the marker or its colon is missing.</returns>
    private static string GetMetadataValue(string line, string label)
    {
        var marker = $"**{label}**";
        var markerIndex = line.IndexOf(marker, StringComparison.Ordinal);

        if (markerIndex < 0)
            return string.Empty;

        var colonIndex = line.IndexOf(':', markerIndex + marker.Length);

        return colonIndex < 0 ? string.Empty : line.Substring(colonIndex + 1).Trim();
    }

    /// <summary>
    /// Chooses the file a task is written to. Reuses <see cref="Task.LocalFilePath"/> when it is inside the base
    /// directory, otherwise derives a name from the title and disambiguates it with the task ID when another task owns the file.
    /// </summary>
    /// <param name="task">The task being saved.</param>
    /// <returns>The full or base-relative path to write to.</returns>
    private string ResolveTaskFilePath(Task task)
    {
        if (!string.IsNullOrWhiteSpace(task.LocalFilePath) && IsInsideBasePath(task.LocalFilePath))
            return task.LocalFilePath;

        var baseName = SanitizeFileName(task.Title);
        var filePath = Path.Combine(_basePath, $"{baseName}{FileExtension}");

        if (File.Exists(filePath) && !IsOwnedBy(filePath, task.Id))
        {
            var shortId = task.Id.ToString("N")[..8];
            filePath = Path.Combine(_basePath, $"{baseName}-{shortId}{FileExtension}");
        }

        if (!IsInsideBasePath(filePath))
            throw new LocalFileException($"Resolved task path '{filePath}' is outside the base directory")
            {
                FilePath = filePath
            };

        return filePath;
    }

    /// <summary>
    /// Returns true when the <c>ID</c> metadata line of an existing task file equals the given task ID.
    /// Files without a readable ID are treated as not owned, so they are never overwritten.
    /// </summary>
    private static bool IsOwnedBy(string filePath, Guid taskId)
    {
        foreach (var line in File.ReadLines(filePath))
        {
            if (line.StartsWith("## Description", StringComparison.Ordinal))
                break;

            if (line.StartsWith("- **ID**:", StringComparison.Ordinal))
                return Guid.TryParse(GetMetadataValue(line, "ID"), out var ownerId) && ownerId == taskId;
        }

        return false;
    }

    /// <summary>
    /// Checks that a path resolves to a location inside the base directory.
    /// </summary>
    /// <param name="path">The path to check.</param>
    /// <returns>True when the full path is under the full base path; false if either path cannot be resolved.</returns>
    private bool IsInsideBasePath(string path)
    {
        try
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var baseFullPath = Path.GetFullPath(_basePath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;

            return Path.GetFullPath(path).StartsWith(baseFullPath, comparison);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Sanitizes a string to be used as a file name.
    /// </summary>
    private string SanitizeFileName(string name)
    {
        // Combine the platform's invalid filename characters with a fixed set of
        // characters that are unsafe across filesystems (e.g. Windows-reserved
        // characters that Linux's GetInvalidFileNameChars() does not flag).
        var invalidChars = new HashSet<char>(Path.GetInvalidFileNameChars())
        {
            '\\', '/', ':', '*', '?', '"', '<', '>', '|'
        };

        var sanitized = new string(name
            .Where(c => !invalidChars.Contains(c))
            .ToArray());

        return string.IsNullOrWhiteSpace(sanitized) ? "task" : sanitized;
    }

    /// <summary>
    /// Ensures the base directory exists, creating it if necessary.
    /// </summary>
    private void EnsureDirectoryExists()
    {
        if (!Directory.Exists(_basePath))
        {
            Directory.CreateDirectory(_basePath);
        }
    }

    /// <summary>
    /// Gets the base directory path.
    /// </summary>
    public string GetBasePath() => _basePath;
}
