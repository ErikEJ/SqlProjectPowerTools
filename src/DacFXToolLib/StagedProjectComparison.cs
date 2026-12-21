using DacFXToolLib.Common;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;

namespace DacFXToolLib;

/// <summary>
/// Computes project file changes in a temporary copy without modifying the project.
/// </summary>
public static class StagedProjectComparison
{
    public static async Task<StagedProjectComparisonResult> CompareAsync(
        Func<SchemaCompareEndpoint> sourceFactory,
        string projectPath,
        IReadOnlyCollection<string> sourceFiles,
        string schemaProvider,
        string configuration,
        string platform)
    {
        var project = await EvaluatedSqlProject.LoadAsync(projectPath, configuration, platform).ConfigureAwait(false);
        return await CompareAsync(sourceFactory, projectPath, sourceFiles, schemaProvider, configuration, platform, project.DeploymentScripts).ConfigureAwait(false);
    }

    internal static async Task<StagedProjectComparisonResult> CompareAsync(
        Func<SchemaCompareEndpoint> sourceFactory,
        string projectPath,
        IReadOnlyCollection<string> sourceFiles,
        string schemaProvider,
        string configuration,
        string platform,
        IReadOnlyCollection<string> deploymentScripts)
    {
        ArgumentNullException.ThrowIfNull(sourceFactory);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentNullException.ThrowIfNull(sourceFiles);
        ArgumentException.ThrowIfNullOrWhiteSpace(schemaProvider);

        projectPath = Path.GetFullPath(projectPath);
        var projectDirectory = Path.GetDirectoryName(projectPath)
            ?? throw new ArgumentException("The project path has no parent directory.", nameof(projectPath));
        for (var directory = new DirectoryInfo(projectDirectory); directory != null; directory = directory.Parent)
        {
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidOperationException($"Symbolic links and junctions are not supported: {directory.FullName}");
            }
        }

        GetSafeRelativePath(projectDirectory, projectPath);
        var stagingDirectory = Path.Combine(Path.GetTempPath(), $"SqlProjectCompare_{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDirectory);

        try
        {
            var stagedProject = Path.Combine(stagingDirectory, Path.GetFileName(projectPath));
            File.Copy(projectPath, stagedProject);
            var globalJson = FindGlobalJson(projectDirectory);
            var globalJsonBytes = globalJson == null
                ? System.Text.Encoding.UTF8.GetBytes("{}")
                : await File.ReadAllBytesAsync(globalJson).ConfigureAwait(false);
            var stagedGlobalJson = Path.Combine(stagingDirectory, "global.json");
            await File.WriteAllBytesAsync(stagedGlobalJson, globalJsonBytes).ConfigureAwait(false);
            var originals = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var stagedFiles = new List<string>();
            var stagedDeploymentScripts = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            foreach (var script in deploymentScripts)
            {
                var relativePath = GetSafeRelativePath(projectDirectory, script);
                var bytes = await File.ReadAllBytesAsync(script).ConfigureAwait(false);
                stagedDeploymentScripts.Add(relativePath, bytes);
                var stagedScript = Path.Combine(stagingDirectory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedScript)!);
                await File.WriteAllBytesAsync(stagedScript, bytes).ConfigureAwait(false);
            }

            foreach (var file in sourceFiles)
            {
                var relativePath = GetSafeRelativePath(projectDirectory, file);
                if (!string.Equals(Path.GetExtension(relativePath), ".sql", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"Project input is not a SQL file: {file}");
                }

                var bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                if (!originals.TryAdd(relativePath, bytes))
                {
                    throw new InvalidOperationException($"Duplicate project input: {relativePath}");
                }

                var stagedFile = Path.Combine(stagingDirectory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(stagedFile)!);
                await File.WriteAllBytesAsync(stagedFile, bytes).ConfigureAwait(false);
                stagedFiles.Add(stagedFile);
            }

            var target = new SchemaCompareProjectEndpoint(stagedProject, stagedFiles.ToArray(), schemaProvider);
            var sourceEndpoint = sourceFactory();
            var comparison = new SchemaComparison(sourceEndpoint, target);
            comparison.Options.IgnorePermissions = true;
            comparison.Options.DropObjectsNotInSource = true;
            var result = comparison.Compare();
            if (!result.IsValid)
            {
                throw new InvalidOperationException($"Schema comparison failed: {string.Join(Environment.NewLine, result.GetErrors())}");
            }

            var differences = new List<SchemaDifferenceModel>();
            foreach (var difference in result.Differences)
            {
                ValidateDifferenceNames(difference);
                var sourceName = difference.SourceObject?.Name?.ToString() ?? string.Empty;
                var targetName = difference.TargetObject?.Name?.ToString() ?? string.Empty;

                differences.Add(new SchemaDifferenceModel
                {
                    Name = difference.Name,
                    ObjectType = difference.SourceObject?.ObjectType?.Name ?? difference.TargetObject?.ObjectType?.Name ?? "Unknown",
                    DifferenceType = difference.DifferenceType.ToString(),
                    UpdateAction = difference.UpdateAction.ToString(),
                    SourceObjectName = sourceName,
                    TargetObjectName = targetName,
                    SourceScript = result.GetDiffEntrySourceScript(difference) ?? string.Empty,
                    TargetScript = result.GetDiffEntryTargetScript(difference) ?? string.Empty,
                });
            }

            if (!result.IsEqual)
            {
                var publish = result.PublishChangesToProject(stagingDirectory, DacExtractTarget.SchemaObjectType);
                if (!publish.Success)
                {
                    throw new InvalidOperationException($"Could not stage project changes: {publish.ErrorMessage}");
                }
            }

            var staged = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var stagedProjectBytes = await File.ReadAllBytesAsync(stagedProject).ConfigureAwait(false);
                var currentProjectBytes = await File.ReadAllBytesAsync(projectPath).ConfigureAwait(false);
                if (!stagedProjectBytes.AsSpan().SequenceEqual(currentProjectBytes))
                {
                    throw new InvalidOperationException("DacFx unexpectedly modified the staged project file.");
                }

                var stagedGlobalJsonBytes = await File.ReadAllBytesAsync(stagedGlobalJson).ConfigureAwait(false);
                var currentGlobalJson = FindGlobalJson(projectDirectory);
                var currentGlobalJsonBytes = currentGlobalJson == null
                    ? System.Text.Encoding.UTF8.GetBytes("{}")
                    : await File.ReadAllBytesAsync(currentGlobalJson).ConfigureAwait(false);
                if (!globalJsonBytes.AsSpan().SequenceEqual(stagedGlobalJsonBytes)
                    || !string.Equals(globalJson, currentGlobalJson, StringComparison.OrdinalIgnoreCase)
                    || !globalJsonBytes.AsSpan().SequenceEqual(currentGlobalJsonBytes))
                {
                    throw new InvalidOperationException("The SDK configuration changed during comparison.");
                }

                staged.Clear();
                foreach (var file in Directory.EnumerateFiles(stagingDirectory, "*", SearchOption.AllDirectories))
                {
                    if (string.Equals(file, stagedProject, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(file, stagedGlobalJson, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var relativePath = GetSafeRelativePath(stagingDirectory, file);
                    if (stagedDeploymentScripts.TryGetValue(relativePath, out var scriptBytes))
                    {
                        var currentScriptBytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                        if (!scriptBytes.AsSpan().SequenceEqual(currentScriptBytes))
                        {
                            throw new InvalidOperationException($"DacFx unexpectedly modified a staged deployment script: {relativePath}");
                        }

                        continue;
                    }

                    if (!string.Equals(Path.GetExtension(relativePath), ".sql", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException($"Unexpected staged file: {relativePath}");
                    }

                    staged.Add(relativePath, await File.ReadAllBytesAsync(file).ConfigureAwait(false));
                }

                if (stagedDeploymentScripts.Keys.Any(path => !File.Exists(Path.Combine(stagingDirectory, path))))
                {
                    throw new InvalidOperationException("DacFx unexpectedly removed a staged deployment script.");
                }

                var stagedTarget = new SchemaCompareProjectEndpoint(
                    stagedProject,
                    staged.Keys.Select(path => Path.Combine(stagingDirectory, path)).ToArray(),
                    schemaProvider);
                var verification = new SchemaComparison(sourceEndpoint, stagedTarget);
                verification.Options.IgnorePermissions = true;
                verification.Options.DropObjectsNotInSource = true;
                var verifiedResult = verification.Compare();
                if (!verifiedResult.IsValid)
                {
                    throw new InvalidOperationException($"Could not verify the staged project: {string.Join(Environment.NewLine, verifiedResult.GetErrors())}");
                }

                if (verifiedResult.IsEqual)
                {
                    break;
                }

                if (attempt != 0)
                {
                    throw new InvalidOperationException("The staged project does not match the source schema after publishing.");
                }

                foreach (var difference in verifiedResult.Differences)
                {
                    ValidateDifferenceNames(difference);
                }

                // DacFx can emit duplicate foreign keys on the first publish; let it reconcile once more.
                var retry = verifiedResult.PublishChangesToProject(stagingDirectory, DacExtractTarget.SchemaObjectType);
                if (!retry.Success)
                {
                    throw new InvalidOperationException($"Could not reconcile staged project changes: {retry.ErrorMessage}");
                }
            }

            var evaluated = await EvaluatedSqlProject.LoadAsync(stagedProject, configuration, platform).ConfigureAwait(false);
            var stagedSchemaFiles = staged.Keys
                .Select(path => Path.GetFullPath(Path.Combine(stagingDirectory, path)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!stagedSchemaFiles.SetEquals(evaluated.Files))
            {
                throw new UnsupportedSqlProjectException("The staged SQL files do not match the project's evaluated schema inputs.");
            }

            var changes = new List<StagedProjectFileChange>();
            foreach (var relativePath in originals.Keys.Union(staged.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                originals.TryGetValue(relativePath, out var before);
                staged.TryGetValue(relativePath, out var after);
                if (before != null && after != null && before.AsSpan().SequenceEqual(after))
                {
                    continue;
                }

                var destination = Path.Combine(projectDirectory, relativePath);
                GetSafeRelativePath(projectDirectory, destination);
                if (before == null && (File.Exists(destination) || Directory.Exists(destination)))
                {
                    throw new InvalidOperationException($"A generated file would overwrite an existing path: {relativePath}");
                }

                changes.Add(new StagedProjectFileChange(
                    relativePath,
                    before == null ? (ReadOnlyMemory<byte>?)null : new ReadOnlyMemory<byte>(before),
                    after == null ? (ReadOnlyMemory<byte>?)null : new ReadOnlyMemory<byte>(after)));
            }

            return new StagedProjectComparisonResult(differences, changes);
        }
        finally
        {
            Directory.Delete(stagingDirectory, true);
        }
    }

    private static string? FindGlobalJson(string directory)
    {
        for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
        {
            var path = Path.Combine(current.FullName, "global.json");
            if (File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }

    private static void ValidateDifferenceNames(SchemaDifference difference)
    {
        var sourceName = difference.SourceObject?.Name?.ToString() ?? string.Empty;
        var targetName = difference.TargetObject?.Name?.ToString() ?? string.Empty;
        if (ContainsUnsafePathCharacters(sourceName) || ContainsUnsafePathCharacters(targetName))
        {
            throw new InvalidOperationException("A schema object name contains path characters that cannot be safely published.");
        }

        foreach (var child in difference.Children)
        {
            ValidateDifferenceNames(child);
        }
    }

    private static bool ContainsUnsafePathCharacters(string name) =>
        name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal)
        || name.Contains(':', StringComparison.Ordinal) || name.Contains("..", StringComparison.Ordinal);

    internal static string GetSafeRelativePath(string directory, string file)
    {
        var fullPath = Path.GetFullPath(file);
        var relativePath = Path.GetRelativePath(directory, fullPath);
        if (Path.IsPathRooted(relativePath)
            || relativePath.Equals("..", StringComparison.Ordinal)
            || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Path is outside the project directory: {file}");
        }

        var current = directory;
        var components = relativePath.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < components.Length; index++)
        {
            current = Path.Combine(current, components[index]);
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidOperationException($"Symbolic links and junctions are not supported: {current}");
                }
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }

            if (index < components.Length - 1 && File.Exists(current))
            {
                throw new InvalidOperationException($"A project path has a file where a directory is required: {current}");
            }
        }

        return relativePath;
    }
}
