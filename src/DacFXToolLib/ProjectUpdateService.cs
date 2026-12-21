using System.Security.Cryptography;
using System.Text.Json;
using DacFXToolLib.Common;
using Microsoft.SqlServer.Dac.Compare;

namespace DacFXToolLib;

/// <summary>
/// Prepares and verifies database-to-project update previews.
/// </summary>
public static class ProjectUpdateService
{
    public static async Task<ProjectUpdatePreview> PreviewAsync(
        string projectPath,
        string configuration,
        string platform,
        Func<SchemaCompareEndpoint> source,
        CancellationToken cancellationToken = default)
    {
        var (preview, _) = await CreatePreviewAsync(projectPath, configuration, platform, source, cancellationToken).ConfigureAwait(false);
        return preview;
    }

    public static async Task<StagedProjectComparisonResult> VerifyAsync(
        ProjectUpdatePreview approved,
        Func<SchemaCompareEndpoint> source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(approved);
        if (approved.Version != 1)
        {
            throw new InvalidOperationException("Unsupported project update preview version. Run the comparison again.");
        }

        var (current, staged) = await CreatePreviewAsync(
            approved.ProjectPath, approved.Configuration, approved.Platform, source, cancellationToken).ConfigureAwait(false);
        if (!JsonSerializer.SerializeToUtf8Bytes(approved).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(current)))
        {
            throw new InvalidOperationException("The database or project changed after the preview. Run the comparison again.");
        }

        return staged;
    }

    private static async Task<(ProjectUpdatePreview Preview, StagedProjectComparisonResult Staged)> CreatePreviewAsync(
        string projectPath,
        string configuration,
        string platform,
        Func<SchemaCompareEndpoint> source,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        var project = await EvaluatedSqlProject.LoadAsync(projectPath, configuration, platform, cancellationToken).ConfigureAwait(false);
        var inputs = await ReadInputsAsync(project.Files, cancellationToken).ConfigureAwait(false);
        var staged = await StagedProjectComparison.CompareAsync(
            source, project.ProjectPath, project.Files, project.SchemaProvider, configuration, platform, project.DeploymentScripts).ConfigureAwait(false);
        var currentProject = await EvaluatedSqlProject.LoadAsync(project.ProjectPath, configuration, platform, cancellationToken).ConfigureAwait(false);
        var currentInputs = await ReadInputsAsync(currentProject.Files, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(project.ProjectHash, currentProject.ProjectHash, StringComparison.Ordinal)
            || !string.Equals(project.SchemaProvider, currentProject.SchemaProvider, StringComparison.Ordinal)
            || !JsonSerializer.SerializeToUtf8Bytes(inputs).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(currentInputs)))
        {
            throw new InvalidOperationException("The project changed during comparison. Run the comparison again.");
        }

        var files = new List<ProjectUpdateFile>();
        foreach (var file in staged.Files)
        {
            ValidateGeneratedPath(file.RelativePath);
            files.Add(new ProjectUpdateFile
            {
                Path = file.RelativePath,
                Action = file.Before == null ? "Add" : file.After == null ? "Delete" : "Change",
                BeforeHash = Hash(file.Before),
                AfterHash = Hash(file.After),
            });
        }

        var differences = staged.Differences
            .OrderBy(item => item.ObjectType, StringComparer.Ordinal)
            .ThenBy(item => item.SourceObjectName, StringComparer.Ordinal)
            .ThenBy(item => item.TargetObjectName, StringComparer.Ordinal)
            .ThenBy(item => item.UpdateAction, StringComparer.Ordinal)
            .ThenBy(item => item.SourceScript, StringComparer.Ordinal)
            .ThenBy(item => item.TargetScript, StringComparer.Ordinal)
            .ToList();
        if (differences.Any(item => item.ObjectType.Contains("DatabaseOptions", StringComparison.OrdinalIgnoreCase)
            || item.ObjectType.Contains("DatabaseScopedConfiguration", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Database settings cannot be updated in a SQL project by this feature.");
        }

        return (new ProjectUpdatePreview
        {
            Version = 1,
            ProjectPath = project.ProjectPath,
            Configuration = project.Configuration,
            Platform = project.Platform,
            ProjectHash = project.ProjectHash,
            SchemaProvider = project.SchemaProvider,
            Inputs = inputs,
            Differences = differences,
            Files = files,
        }, staged);
    }

    private static async Task<List<ProjectUpdateInput>> ReadInputsAsync(IReadOnlyList<string> files, CancellationToken cancellationToken)
    {
        var inputs = new List<ProjectUpdateInput>();
        foreach (var file in files)
        {
            var bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            inputs.Add(new ProjectUpdateInput { Path = file, Hash = Convert.ToHexString(SHA256.HashData(bytes)) });
        }

        return inputs;
    }

    private static string? Hash(ReadOnlyMemory<byte>? bytes) => bytes == null ? null : Convert.ToHexString(SHA256.HashData(bytes.Value.Span));

    private static void ValidateGeneratedPath(string path)
    {
        var parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (Path.IsPathRooted(path) || parts.Length == 0
            || parts.Any(part => part is "." or ".." || part.IndexOfAny([';', '*', '?', '%']) >= 0)
            || !path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
            || new[] { "bin", "obj", "Pre-Deployment", "Pre-Plan", "Post-Deployment" }.Contains(parts[0], StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"A staged file is not included by the supported SQL project defaults: {path}");
        }
    }
}
