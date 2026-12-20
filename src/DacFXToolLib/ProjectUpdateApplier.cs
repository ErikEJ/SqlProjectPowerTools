using System.Security.Cryptography;
using System.Text.Json;
using DacFXToolLib.Common;
using Microsoft.SqlServer.Dac.Compare;

namespace DacFXToolLib;

/// <summary>
/// Applies an approved, freshly verified project update with recoverable backups.
/// </summary>
public static class ProjectUpdateApplier
{
    public static async Task<ProjectUpdateResult> ApplyAsync(
        ProjectUpdatePreview approved,
        Func<SchemaCompareEndpoint> source,
        string backupRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupRoot);
        var staged = await ProjectUpdateService.VerifyAsync(approved, source, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return ApplyVerified(approved, staged, backupRoot);
    }

    private static ProjectUpdateResult ApplyVerified(ProjectUpdatePreview approved, StagedProjectComparisonResult staged, string backupRoot)
    {
        if (staged.Files.Count == 0)
        {
            throw new InvalidOperationException("There are no project file changes to apply.");
        }

        var projectDirectory = Path.GetDirectoryName(approved.ProjectPath) ?? throw new InvalidOperationException("The project has no parent directory.");
        var backupDirectory = Path.Combine(Path.GetFullPath(backupRoot), Guid.NewGuid().ToString("N"));
        StagedProjectComparison.GetSafeRelativePath(Path.GetPathRoot(backupDirectory)!, backupDirectory);
        var backupRelativePath = Path.GetRelativePath(projectDirectory, backupDirectory);
        if (!Path.IsPathRooted(backupRelativePath)
            && !backupRelativePath.Equals("..", StringComparison.Ordinal)
            && !backupRelativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The backup directory must be outside the SQL project.");
        }

        var streams = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        var applied = new List<StagedProjectFileChange>();
        var backupCreated = false;
        try
        {
            var projectStream = new FileStream(approved.ProjectPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            streams.Add(approved.ProjectPath, projectStream);
            EnsureHash(projectStream, approved.ProjectHash, approved.ProjectPath);

            var writable = staged.Files.Where(file => file.Before != null)
                .Select(file => Path.Combine(projectDirectory, file.RelativePath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var input in approved.Inputs)
            {
                StagedProjectComparison.GetSafeRelativePath(projectDirectory, input.Path);
                var access = writable.Contains(input.Path) ? FileAccess.ReadWrite : FileAccess.Read;
                var stream = new FileStream(input.Path, FileMode.Open, access, FileShare.Read);
                streams.Add(input.Path, stream);
                EnsureHash(stream, input.Hash, input.Path);
            }

            foreach (var file in staged.Files)
            {
                var destination = Path.Combine(projectDirectory, file.RelativePath);
                StagedProjectComparison.GetSafeRelativePath(projectDirectory, destination);
                if (file.Before == null && (File.Exists(destination) || Directory.Exists(destination)))
                {
                    throw new InvalidOperationException($"A generated file would overwrite an existing path: {file.RelativePath}");
                }

                if (file.Before != null && !streams.ContainsKey(destination))
                {
                    throw new InvalidOperationException($"A staged file is not an evaluated SQL input: {file.RelativePath}");
                }
            }

            Directory.CreateDirectory(backupDirectory);
            backupCreated = true;
            foreach (var file in staged.Files.Where(file => file.Before != null))
            {
                var backupPath = Path.Combine(backupDirectory, "Files", file.RelativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(backupPath)!);
                using var backup = new FileStream(backupPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                backup.Write(file.Before!.Value.Span);
                backup.Flush(flushToDisk: true);
            }

            var manifestPath = Path.Combine(backupDirectory, "manifest.json");
            using (var manifest = new FileStream(manifestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(manifest, new ProjectUpdateResult { BackupDirectory = backupDirectory, Files = approved.Files });
                manifest.Flush(flushToDisk: true);
            }

            foreach (var file in staged.Files)
            {
                var destination = Path.Combine(projectDirectory, file.RelativePath);
                StagedProjectComparison.GetSafeRelativePath(projectDirectory, destination);
                if (file.Before == null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    StagedProjectComparison.GetSafeRelativePath(projectDirectory, destination);
                    var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
                    streams.Add(destination, stream);
                    applied.Add(file);
                    Write(stream, file.After!.Value);
                }
                else if (file.After == null)
                {
                    var stream = streams[destination];
                    EnsureBytes(stream, file.Before.Value, destination);
                    stream.Dispose();
                    streams.Remove(destination);
                    File.Delete(destination);
                    applied.Add(file);
                }
                else
                {
                    var stream = streams[destination];
                    EnsureBytes(stream, file.Before.Value, destination);
                    applied.Add(file);
                    Write(stream, file.After.Value);
                }
            }

            return new ProjectUpdateResult { BackupDirectory = backupDirectory, Files = approved.Files };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            var failures = new List<Exception>();
            for (var index = applied.Count - 1; index >= 0; index--)
            {
                var file = applied[index];
                var destination = Path.Combine(projectDirectory, file.RelativePath);
                try
                {
                    if (file.Before == null)
                    {
                        if (streams.Remove(destination, out var created))
                        {
                            created.Dispose();
                        }

                        File.Delete(destination);
                    }
                    else if (streams.TryGetValue(destination, out var existing))
                    {
                        Write(existing, file.Before.Value);
                    }
                    else if (!File.Exists(destination))
                    {
                        using var restored = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        restored.Write(file.Before.Value.Span);
                        restored.Flush(flushToDisk: true);
                    }
                    else
                    {
                        throw new IOException($"Cannot restore {destination}: the path has been recreated.");
                    }
                }
                catch (Exception restoreException) when (restoreException is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
                {
                    failures.Add(restoreException);
                }
            }

            var backupMessage = backupCreated ? $" Backups: {backupDirectory}." : " No project files were written.";
            if (failures.Count != 0)
            {
                failures.Insert(0, exception);
                throw new AggregateException($"Project update failed and restoration was incomplete.{backupMessage}", failures);
            }

            throw new InvalidOperationException($"Project update failed; any completed file changes were restored.{backupMessage}", exception);
        }
        finally
        {
            foreach (var stream in streams.Values)
            {
                stream.Dispose();
            }
        }
    }

    private static void EnsureHash(FileStream stream, string expected, string path)
    {
        stream.Position = 0;
        var actual = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Project file changed after the preview: {path}");
        }
    }

    private static void EnsureBytes(FileStream stream, ReadOnlyMemory<byte> expected, string path) =>
        EnsureHash(stream, Convert.ToHexString(SHA256.HashData(expected.Span)), path);

    private static void Write(FileStream stream, ReadOnlyMemory<byte> bytes)
    {
        stream.Position = 0;
        stream.SetLength(0);
        stream.Write(bytes.Span);
        stream.Flush(flushToDisk: true);
    }
}
