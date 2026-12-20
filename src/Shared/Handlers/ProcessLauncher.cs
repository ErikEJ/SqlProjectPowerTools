using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using DacFXToolLib.Common;

namespace SqlProjectsPowerTools;

internal sealed class ProcessLauncher
{
    private readonly string toolFolder;
    private readonly string exeName;
    private readonly string zipName;

    public ProcessLauncher()
    {
        var versionSuffix = FileVersionInfo.GetVersionInfo(typeof(VsixPackage).Assembly.Location).FileVersion;
        exeName = $"dacfxtool.dll";
        zipName = $"dacfxtool.exe.zip";
        toolFolder = $"dacfxtool.{versionSuffix}.";
    }

    public async Task<IList<TableModel>> GetTablesAsync(string connectionString, DatabaseType databaseType)
    {
        string arguments;

        if (databaseType == DatabaseType.SQLServerDacpac)
        {
            arguments = "getobjects \"" + connectionString.Replace("\"", "\\\"") + "\"";
        }
        else
        {
            arguments = "gettables \"" + connectionString.Replace("\"", "\\\"") + "\"";
        }

        return await GetTablesInternalAsync(arguments);
    }

    public async Task<string> GetDiagramAsync(string connectionString, string optionsPath, List<string> schemaList)
    {
        var option = "dgml ";

        var arguments = option + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" \"" + string.Join(",", schemaList) + "\"";

        if (schemaList.Count == 0)
        {
            arguments = option + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\"";
        }

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetImportAsync(int fileGenerationMode, string optionsPath, string connectionString)
    {
        var option = "import ";

        var arguments = option + fileGenerationMode.ToString(CultureInfo.InvariantCulture) + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\"";

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetVisualCompareAsync(bool databaseIsSource, string dacpacPath, string connectionString)
    {
        var option = "visualcompare ";

        var arguments = option + "\"" + dacpacPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" " + databaseIsSource.ToString();

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetProjectUpdatePreviewAsync(string projectPath, string configuration, string platform, string connectionString)
    {
        var arguments = "projectpreview " + Quote(projectPath) + " " + Quote(configuration) + " " + Quote(platform);
        return await RunProjectUpdateAsync(arguments, connectionString);
    }

    public async Task<string> ApplyProjectUpdateAsync(string previewPath, string connectionString) => await RunProjectUpdateAsync("projectapply " + Quote(previewPath), connectionString);

    public async Task<string> GetDatabaseSettingsAsync(string connectionString, bool useDbScopedConfigOnOffWorkaround)
    {
        var option = "getdboptions ";

        var arguments = option + " \"" + connectionString.Replace("\"", "\\\"") + "\" " + useDbScopedConfigOnOffWorkaround.ToString();

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetErDiagramAsync(string optionsPath, string connectionString)
    {
        var arguments = "erdiagram " + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" ";

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetUnpackAsync(string optionsPath, string connectionString)
    {
        var arguments = "unpack " + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" ";

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetReportPathAsync(string path)
    {
        var option = "dacpacreport ";

        var arguments = option + " \"" + path.Replace("\"", "\\\"") + "\"";

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    public async Task<string> GetDabConfigPathAsync(string optionsPath, string connectionString)
    {
        var arguments = "dabbuilder " + " \"" + optionsPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" ";

        var filePath = await GetDiagramInternalAsync(arguments);

        return filePath;
    }

    // pipeline "<options path>" "<project file path>" "<dacpac path>" "<output root>" <overwrite>
    public async Task<string> GeneratePipelineAsync(string optionsPath, string projectFilePath, string dacpacPath, string outputRoot, bool overwrite)
    {
        var arguments = "pipeline " + Quote(optionsPath) + " " + Quote(projectFilePath) + " " + Quote(dacpacPath ?? string.Empty) + " " + Quote(outputRoot) + " " + overwrite.ToString();

        return await GetDiagramInternalAsync(arguments);
    }

    public async Task<string> GetRulesPathAsync(string sqlServerVersion, string rulesExpression)
    {
        var arguments = string.IsNullOrEmpty(rulesExpression)
            ? "getrules \"" + sqlServerVersion + "\""
            : "getrules \"" + sqlServerVersion + "\" \"" + rulesExpression.Replace("\"", "\\\"") + "\"";

        return await GetDiagramInternalAsync(arguments);
    }

    // merge "projectpath" "connectionString" "tableName" "schema"
    public async Task<string> CreateMergeScriptAsync(string projectPath, string connectionString, string tablename, string schema)
    {
        var arguments = "merge " + " \"" + projectPath.Replace("\"", "\\\"") + "\" " + " \"" + connectionString.Replace("\"", "\\\"") + "\" \"" + tablename.Replace("\"", "\\\"") + "\" \"" + schema.Replace("\"", "\\\"") + "\"";

        var result = await GetDiagramInternalAsync(arguments);

        return result;
    }

    private static string Quote(string value)
    {
        var escaped = value.Replace("\"", "\\\"");

        // A trailing backslash would escape the closing quote
        if (escaped.EndsWith("\\", StringComparison.Ordinal))
        {
            escaped += "\\";
        }

        return "\"" + escaped + "\"";
    }

    private static async Task<string> RunProcessAsync(ProcessStartInfo startInfo)
        => await ExternalProcessLauncher.RunProcessAsync(startInfo);

    private async Task<string> RunProjectUpdateAsync(string arguments, string connectionString)
    {
        var startInfo = await CreateStartInfoAsync(arguments);
        startInfo.EnvironmentVariables[ProjectUpdatePreview.ConnectionEnvironmentVariable] = connectionString;
        var output = await RunProcessAsync(startInfo);
        const string unsupportedPrefix = "UnsupportedProject:";
        if (output.StartsWith(unsupportedPrefix, StringComparison.Ordinal))
        {
            throw new UnsupportedSqlProjectException(output.Substring(unsupportedPrefix.Length).Trim());
        }

        return ResultDeserializer.BuildDiagramResult(output);
    }

    private async Task<string> GetDiagramInternalAsync(string arguments)
    {
        var startInfo = await CreateStartInfoAsync(arguments);

        try
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "dacfxtoolparams.txt"), startInfo.Arguments, Encoding.UTF8);
        }
        catch
        {
            // Ignore
        }

        var standardOutput = await RunProcessAsync(startInfo);

        return ResultDeserializer.BuildDiagramResult(standardOutput);
    }

    private async Task<IList<TableModel>> GetTablesInternalAsync(string arguments)
    {
        var startInfo = await CreateStartInfoAsync(arguments);

        var standardOutput = await RunProcessAsync(startInfo);

        return ResultDeserializer.BuildTableResult(standardOutput);
    }

    private async Task<ProcessStartInfo> CreateStartInfoAsync(string arguments)
    {
        var version = "8.0";

        if (!await IsDotnetInstalledAsync(version))
        {
            throw new InvalidOperationException($"Reverse engineer error: Unable to launch 'dotnet' version {version}. Do you have the runtime installed? Check with 'dotnet --list-runtimes'");
        }

        var launchPath = DropNetCoreFiles();

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"\"{launchPath}\" {arguments}",
        };
        return startInfo;
    }

    private async Task<bool> IsDotnetInstalledAsync(string version)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "--list-runtimes",
        };

        var result = await RunProcessAsync(startInfo);

        if (string.IsNullOrWhiteSpace(result))
        {
            return false;
        }

        var sdks = result.Split(["\r\n"], StringSplitOptions.RemoveEmptyEntries).ToList();

        return sdks.Exists(s => s.StartsWith($"Microsoft.NETCore.App {version}.", StringComparison.OrdinalIgnoreCase));
    }

    private string DropNetCoreFiles()
    {
        var fromDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);

        Debug.Assert(fromDir != null, nameof(fromDir) + " != null");
        var zipPath = Path.Combine(fromDir, zipName);
        string archiveHash;
        using (var hash = SHA256.Create())
        using (var stream = File.OpenRead(zipPath))
        {
            archiveHash = BitConverter.ToString(hash.ComputeHash(stream));
        }

        var cacheRoot = Path.Combine(Path.GetTempPath(), toolFolder + archiveHash);
        using (var archive = ZipFile.OpenRead(zipPath))
        {
            var publishDirectory = cacheRoot;
            if (Directory.Exists(cacheRoot))
            {
                if (IsValidCache(cacheRoot, archive, archiveHash))
                {
                    return Path.Combine(cacheRoot, exeName);
                }

                publishDirectory = $"{cacheRoot}.recovered";
            }

            if (Directory.Exists(publishDirectory))
            {
                if (IsValidCache(publishDirectory, archive, archiveHash))
                {
                    return Path.Combine(publishDirectory, exeName);
                }

                throw new InvalidOperationException("The extracted CLI cache is invalid and cannot be safely replaced.");
            }

            var extractionDirectory = Path.Combine(Path.GetTempPath(), $"{toolFolder}{archiveHash}.{Guid.NewGuid():N}.tmp");
            Directory.CreateDirectory(extractionDirectory);
            try
            {
                archive.ExtractToDirectory(extractionDirectory);
                File.WriteAllText(Path.Combine(extractionDirectory, ".archive-sha256"), archiveHash);

                try
                {
                    Directory.Move(extractionDirectory, publishDirectory);
                }
                catch (IOException) when (Directory.Exists(publishDirectory))
                {
                    if (IsValidCache(publishDirectory, archive, archiveHash))
                    {
                        return Path.Combine(publishDirectory, exeName);
                    }

                    throw new InvalidOperationException("The extracted CLI cache is invalid and cannot be safely replaced.");
                }

                return Path.Combine(publishDirectory, exeName);
            }
            finally
            {
                TryDeleteDirectory(extractionDirectory);
            }
        }
    }

    private static bool IsValidCache(string directory, ZipArchive archive, string archiveHash)
    {
        var markerPath = Path.Combine(directory, ".archive-sha256");
        if (!File.Exists(Path.Combine(directory, "dacfxtool.dll"))
            || !File.Exists(markerPath)
            || !string.Equals(File.ReadAllText(markerPath), archiveHash, StringComparison.Ordinal))
        {
            return false;
        }

        return archive.Entries.Where(entry => !string.IsNullOrEmpty(entry.Name)).All(entry =>
        {
            if (!TryGetArchiveEntryPath(directory, entry.FullName, out var path))
            {
                return false;
            }

            var extracted = new FileInfo(path);
            if (!extracted.Exists || extracted.Length != entry.Length)
            {
                return false;
            }

            using (var archivedFile = entry.Open())
            using (var extractedFile = File.OpenRead(path))
            using (var hash = SHA256.Create())
            {
                return hash.ComputeHash(archivedFile).SequenceEqual(hash.ComputeHash(extractedFile));
            }
        });
    }

    private static bool TryGetArchiveEntryPath(string directory, string entryName, out string path)
    {
        var root = Path.GetFullPath(directory);
        if (!root.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
            && !root.EndsWith(Path.AltDirectorySeparatorChar.ToString(), StringComparison.Ordinal))
        {
            root += Path.DirectorySeparatorChar;
        }

        path = Path.GetFullPath(Path.Combine(root, entryName));
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch
        {
            // Ignore
        }
    }
}
