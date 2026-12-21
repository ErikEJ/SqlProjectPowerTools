using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using DacFXToolLib.Common;

namespace DacFXToolLib;

/// <summary>
/// Evaluates the SQL inputs of a narrowly supported MSBuild.Sdk.SqlProj project.
/// </summary>
public sealed class EvaluatedSqlProject
{
    private static readonly HashSet<string> SupportedProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "TargetFramework",
        "SqlServerVersion",
    };

    private static readonly HashSet<string> SupportedVersions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Sql120", "Sql130", "Sql140", "Sql150", "Sql160", "Sql170",
    };

    private EvaluatedSqlProject(string projectPath, string configuration, string platform, string provider, string projectHash, IReadOnlyList<string> files, IReadOnlyList<string> deploymentScripts)
    {
        ProjectPath = projectPath;
        Configuration = configuration;
        Platform = platform;
        SchemaProvider = provider;
        ProjectHash = projectHash;
        Files = files;
        DeploymentScripts = deploymentScripts;
    }

    public string ProjectPath { get; }

    public string Configuration { get; }

    public string Platform { get; }

    public string SchemaProvider { get; }

    public string ProjectHash { get; }

    public IReadOnlyList<string> Files { get; }

    public IReadOnlyList<string> DeploymentScripts { get; }

    public static async Task<EvaluatedSqlProject> LoadAsync(string projectPath, string configuration, string platform, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ValidateMSBuildLiteral(configuration, nameof(configuration));
        ValidateMSBuildLiteral(platform, nameof(platform));
        projectPath = Path.GetFullPath(projectPath);
        var directory = Path.GetDirectoryName(projectPath) ?? throw new InvalidOperationException("The project has no parent directory.");
        var projectBytes = await File.ReadAllBytesAsync(projectPath, cancellationToken).ConfigureAwait(false);
        ValidateProject(projectPath, projectBytes);
        ValidateDirectoryBuildFiles(directory);

        var runtimeDirectory = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
        var hostPath = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var startInfo = new ProcessStartInfo(hostPath)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = directory,
        };
        startInfo.ArgumentList.Add("msbuild");
        startInfo.ArgumentList.Add(projectPath);
        startInfo.ArgumentList.Add("-nologo");
        startInfo.ArgumentList.Add("-noAutoResponse");
        startInfo.ArgumentList.Add("-getProperty:UsingMSBuildSdkSqlProj,SqlServerVersion,Configuration,Platform,CustomBeforeNoTargetsProps,CustomAfterNoTargetsProps");
        startInfo.ArgumentList.Add("-getItem:Content,PreDeploy,PostDeploy,ProjectReference,PackageReference,SqlCmdVariable,ArtifactReference");
        startInfo.ArgumentList.Add($"-property:Configuration={configuration}");
        startInfo.ArgumentList.Add($"-property:Platform={platform}");
        startInfo.ArgumentList.Add("-property:BuildingInsideVisualStudio=true");
        startInfo.Environment.Remove(DacFXToolLib.Common.ProjectUpdatePreview.ConnectionEnvironmentVariable);
        foreach (var name in startInfo.Environment.Keys
            .Where(name => name.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("CustomBefore", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("CustomAfter", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("DOTNET_MSBUILD_SDK_RESOLVER_", StringComparison.OrdinalIgnoreCase)
                || name.Equals("DirectoryBuildPropsPath", StringComparison.OrdinalIgnoreCase)
                || name.Equals("DirectoryBuildTargetsPath", StringComparison.OrdinalIgnoreCase))
            .ToArray())
        {
            startInfo.Environment.Remove(name);
        }

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start MSBuild to evaluate the SQL project.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        var output = await outputTask.ConfigureAwait(false);
        var error = await errorTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"SQL project evaluation failed: {error}{Environment.NewLine}{output}");
        }

        using var document = JsonDocument.Parse(output);
        var properties = document.RootElement.GetProperty("Properties");
        var items = document.RootElement.GetProperty("Items");
        if (!string.Equals(ReadProperty(properties, "UsingMSBuildSdkSqlProj"), "true", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(ReadProperty(properties, "Configuration"), configuration, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(ReadProperty(properties, "Platform"), platform, StringComparison.OrdinalIgnoreCase))
        {
            throw new UnsupportedSqlProjectException("The project could not be evaluated with the active configuration and platform.");
        }

        if (!string.IsNullOrEmpty(ReadProperty(properties, "CustomBeforeNoTargetsProps"))
            || !string.IsNullOrEmpty(ReadProperty(properties, "CustomAfterNoTargetsProps")))
        {
            throw new UnsupportedSqlProjectException("Custom SDK imports are not supported.");
        }

        var sqlVersion = ReadProperty(properties, "SqlServerVersion");
        if (!SupportedVersions.Contains(sqlVersion))
        {
            throw new UnsupportedSqlProjectException($"Unsupported SQL Server version: {sqlVersion}");
        }

        var unsupportedItem = new[] { "ProjectReference", "PackageReference", "SqlCmdVariable", "ArtifactReference" }
            .FirstOrDefault(type => items.GetProperty(type).GetArrayLength() != 0);
        if (unsupportedItem != null)
        {
            throw new UnsupportedSqlProjectException($"Projects with {unsupportedItem} items are not supported.");
        }

        var deploymentScripts = ReadItemPaths(items, "PreDeploy")
            .Concat(ReadItemPaths(items, "PostDeploy"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var schemaFiles = ReadItemPaths(items, "Content")
            .Where(file => file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            .ToArray();

        try
        {
            StagedProjectComparison.GetSafeRelativePath(Path.GetPathRoot(directory)!, directory);
            foreach (var file in deploymentScripts.Concat(schemaFiles))
            {
                StagedProjectComparison.GetSafeRelativePath(directory, file);
            }
        }
        catch (InvalidOperationException exception)
        {
            throw new UnsupportedSqlProjectException(exception.Message);
        }

        foreach (var deploymentScript in deploymentScripts)
        {
            if (!File.Exists(deploymentScript))
            {
                throw new InvalidOperationException($"Evaluated deployment script does not exist: {deploymentScript}");
            }

            using var scriptStream = new FileStream(deploymentScript, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, bufferSize: 4096, useAsync: true);
            using var scriptReader = new StreamReader(scriptStream);
            var scriptText = await scriptReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            if (System.Text.RegularExpressions.Regex.IsMatch(scriptText, @"(?im)^\s*:\s*r\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                throw new UnsupportedSqlProjectException($"Deployment scripts with SQLCMD includes are not supported: {deploymentScript}");
            }
        }

        var files = new List<string>();
        foreach (var item in items.GetProperty("Content").EnumerateArray())
        {
            var file = Path.GetFullPath(item.GetProperty("FullPath").GetString()!);
            if (!file.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (deploymentScripts.Contains(file))
            {
                throw new UnsupportedSqlProjectException($"A deployment script is also a schema input: {file}");
            }

            var relativePath = Path.GetRelativePath(directory, file);
            if (Path.IsPathRooted(relativePath) || relativePath.Equals("..", StringComparison.Ordinal)
                || relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                throw new UnsupportedSqlProjectException($"Linked or external SQL files are not supported: {file}");
            }

            if (!File.Exists(file))
            {
                throw new InvalidOperationException($"Evaluated project input does not exist: {file}");
            }

            using var sqlStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 4096, useAsync: true);
            using var reader = new StreamReader(sqlStream);
            var text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            if (text.Contains("$(", StringComparison.Ordinal)
                || System.Text.RegularExpressions.Regex.IsMatch(text, @"(?im)^\s*:(?:r|setvar)\b", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            {
                throw new UnsupportedSqlProjectException($"SQLCMD variables or includes are not supported: {file}");
            }

            files.Add(file);
        }

        if (files.Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Count)
        {
            throw new UnsupportedSqlProjectException("The evaluated project contains duplicate SQL inputs.");
        }

        var currentProjectBytes = await File.ReadAllBytesAsync(projectPath, cancellationToken).ConfigureAwait(false);
        if (!projectBytes.AsSpan().SequenceEqual(currentProjectBytes))
        {
            throw new InvalidOperationException("The project changed while it was being evaluated. Try again.");
        }

        files.Sort(StringComparer.OrdinalIgnoreCase);
        var provider = $"Microsoft.Data.Tools.Schema.Sql.{sqlVersion}DatabaseSchemaProvider";
        return new EvaluatedSqlProject(projectPath, configuration, platform, provider, Convert.ToHexString(SHA256.HashData(projectBytes)), files, deploymentScripts.ToArray());
    }

    private static string ReadProperty(JsonElement properties, string name) => properties.GetProperty(name).GetString() ?? string.Empty;

    private static IEnumerable<string> ReadItemPaths(JsonElement items, string name) =>
        items.GetProperty(name).EnumerateArray().Select(item => Path.GetFullPath(item.GetProperty("FullPath").GetString()!));

    private static void ValidateProject(string projectPath, byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var project = XDocument.Load(stream).Root ?? throw new InvalidOperationException("Invalid project XML.");
        var sdk = (string?)project.Attribute("Sdk");
        if (!string.Equals(project.Name.LocalName, "Project", StringComparison.Ordinal)
            || !IsSupportedSdk(sdk)
            || project.Attributes().Any(attribute => attribute.Name.LocalName != "Sdk"))
        {
            throw new UnsupportedSqlProjectException("Only simple MSBuild.Sdk.SqlProj projects are supported.");
        }

        var properties = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in project.Elements())
        {
            if (group.HasAttributes || (group.Name.LocalName != "PropertyGroup" && group.Name.LocalName != "ItemGroup"))
            {
                throw new UnsupportedSqlProjectException($"Unsupported project configuration in {projectPath}: {group.Name.LocalName}.");
            }

            foreach (var item in group.Elements())
            {
                if (group.Name.LocalName == "PropertyGroup")
                {
                    if (!SupportedProperties.Contains(item.Name.LocalName) || item.HasAttributes || item.HasElements)
                    {
                        throw new UnsupportedSqlProjectException($"Unsupported project property: {item.Name.LocalName}.");
                    }

                    if (!properties.TryGetValue(item.Name.LocalName, out var values))
                    {
                        values = [];
                        properties.Add(item.Name.LocalName, values);
                    }

                    values.Add(item.Value);
                }
                else if ((item.Name.LocalName != "PreDeploy" && item.Name.LocalName != "PostDeploy")
                    || item.HasElements || item.Attributes().Any(attribute => attribute.Name.LocalName != "Include"))
                {
                    throw new UnsupportedSqlProjectException($"Unsupported project item: {item.Name.LocalName}.");
                }
            }
        }

        if (!properties.TryGetValue("TargetFramework", out var targetFrameworks)
            || targetFrameworks.Count != 1
            || !System.Text.RegularExpressions.Regex.IsMatch(
                targetFrameworks[0],
                @"^net(?:standard|coreapp)?[0-9]+(?:\.[0-9]+)?(?:-[a-zA-Z0-9.]+)?$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase,
                TimeSpan.FromSeconds(1)))
        {
            throw new UnsupportedSqlProjectException("The project must declare one supported TargetFramework literal.");
        }

        if (!properties.TryGetValue("SqlServerVersion", out var sqlVersions)
            || sqlVersions.Count != 1
            || !SupportedVersions.Contains(sqlVersions[0]))
        {
            throw new UnsupportedSqlProjectException("The project must declare one supported SqlServerVersion literal.");
        }
    }

    private static bool IsSupportedSdk(string? sdk)
    {
        const string name = "MSBuild.Sdk.SqlProj";
        if (string.Equals(sdk, name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return sdk != null
            && sdk.StartsWith($"{name}/", StringComparison.OrdinalIgnoreCase)
            && System.Text.RegularExpressions.Regex.IsMatch(
                sdk[(name.Length + 1)..],
                @"^[0-9]+(?:\.[0-9]+){0,3}(?:-[0-9A-Za-z.-]+)?(?:\+[0-9A-Za-z.-]+)?$",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant,
                TimeSpan.FromSeconds(1));
    }

    private static void ValidateMSBuildLiteral(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        if (!string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.Any(character => !char.IsLetterOrDigit(character) && character is not '_' and not '.' and not '-' and not ' '))
        {
            throw new ArgumentException($"The {name} must be a plain MSBuild value.", name);
        }
    }

    private static void ValidateDirectoryBuildFiles(string directory)
    {
        for (var current = new DirectoryInfo(directory); current != null; current = current.Parent)
        {
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets" })
            {
                var path = Path.Combine(current.FullName, name);
                if (File.Exists(path))
                {
                    throw new UnsupportedSqlProjectException($"Projects using {name} are not supported: {path}");
                }
            }
        }
    }
}
