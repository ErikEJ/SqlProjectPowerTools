using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Json;
using DacFXToolLib;
using DacFXToolLib.Common;
using DacFXToolLib.Dab;
using DacFXToolLib.Pipelines;
using Microsoft.SqlServer.Dac;
using Microsoft.SqlServer.Dac.Compare;

[assembly: CLSCompliant(true)]
[assembly: SuppressMessage("Reliability", "CA2007:Consider calling ConfigureAwait on the awaited task", Justification = "Reviewed")]

namespace DacFXTool;

internal static class Program
{
    public static async System.Threading.Tasks.Task<int> Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;

            ArgumentNullException.ThrowIfNull(args);

            if (args.Length > 0)
            {
                if (args.Length == 2
                    && args[0] == "dacpacreport"
                    && new FileInfo(args[1]).Exists)
                {
                    var builder = new DacpacReportBuilder(new FileInfo(args[1]));

                    var buildResult = builder.BuildReport();

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(buildResult);

                    return 0;
                }

                // getobjects "<dacpac path>"
                if (args.Length == 2
                    && args[0] == "getobjects")
                {
                    if (!new FileInfo(args[1]).Exists)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"DACPAC file '{args[1]}' not found");
                        return 1;
                    }

                    var objects = DacpacModelFactory.GetObjects(args[1]);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(objects.Write());

                    return 0;
                }

                // erdiagram <options file> <connection string>
                if (args.Length == 3
                    && args[0] == "erdiagram"
                    && new FileInfo(args[1]).Exists)
                {
                    var dabOptions = DataApiBuilderOptionsExtensions.TryRead(args[1]);

                    if (dabOptions == null)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync("Could not read options");
                        return 1;
                    }

                    dabOptions.ConnectionString = args[2];

                    var builder = new ErDiagramBuilder(dabOptions);

                    var buildResult = builder.GetErDiagramFileName(dabOptions.Optional);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(buildResult);

                    return 0;
                }

                if (args.Length == 3
                    && args[0] == "dabbuilder"
                    && new FileInfo(args[1]).Exists)
                {
                    var dabOptions = DataApiBuilderOptionsExtensions.TryRead(args[1]);

                    if (dabOptions == null)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync("Could not read options");
                        return 1;
                    }

                    dabOptions.ConnectionString = args[2];

                    var builder = new DabBuilder(dabOptions);

                    var buildResult = builder.GetDabConfigCmdFile();

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(buildResult);

                    return 0;
                }

                // import 5 "path" "connection string"
                if (args.Length == 4
                    && args[0] == "import")
                {
                    var importer = new SchemaExtractor(args[3]);

                    var target = int.TryParse(args[1], out int targetType) ? (DacExtractTarget?)targetType : null;

                    if (target == null)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"Invalid target type '{args[1]}'");
                        return 1;
                    }

                    importer.Extract(args[2], target.Value);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync("OK");

                    return 0;
                }

                // getdboptions "connection string" <use DbScopedConfig On/Off workaround>
                if (args.Length == 3
                    && args[0] == "getdboptions")
                {
                    if (!bool.TryParse(args[2], out var useDbScopedConfigOnOffWorkaround))
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"Invalid workaround flag '{args[2]}'");
                        return 1;
                    }

                    var importer = new SchemaExtractor(args[1]);

                    var optionsPath = importer.GetDatabaseOptions(useDbScopedConfigOnOffWorkaround);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(optionsPath);

                    return 0;
                }

                if (args[0] == "getdboptions")
                {
                    await Console.Out.WriteLineAsync("Error:");
                    await Console.Out.WriteLineAsync("Invalid command line");
                    return 1;
                }

                // gettables "connection string"
                if (args.Length == 2
                    && args[0] == "gettables")
                {
                    var extractor = new SchemaExtractor(args[1]);

                    var tables = extractor.GetTables();

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(tables.Write());

                    return 0;
                }

                // unpack "dacpac path" "output path"
                if (args.Length == 3
                    && args[0] == "unpack")
                {
                    if (!new FileInfo(args[1]).Exists)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"DACPAC file '{args[1]}' not found");
                        return 1;
                    }

                    DacPackageUnpacker.Unpack(args[1], args[2]);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync("OK");

                    return 0;
                }

                // unpack "dacpac path" "output path"
                if (args.Length == 3
                    && args[0] == "script")
                {
                    if (!new FileInfo(args[1]).Exists)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"DACPAC file '{args[1]}' not found");
                        return 1;
                    }

                    var result = DacPackageScripter.Script(args[1], args[2]);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(result);

                    return 0;
                }

                // visualcompare "<DACPAC_PATH>" "connectionString" <database_is_source>
                if (args.Length == 4
                    && args[0] == "visualcompare"
                    && bool.TryParse(args[3], out bool visualDbIsSource))
                {
                    if (!new FileInfo(args[1]).Exists)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync($"DACPAC file '{args[1]}' not found");
                        return 1;
                    }

                    var compareResult = DacPackageComparer.CompareVisual(args[1], args[2], visualDbIsSource);

                    var path = Path.Join(Path.GetTempPath(), $"SqlProjVisualCompare_{Guid.NewGuid():N}.json");

                    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(compareResult), Encoding.UTF8);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(path);

                    return 0;
                }

                if (args.Length == 4 && args[0] == "projectpreview")
                {
                    var connection = GetProjectUpdateConnection();
                    var preview = await WithProjectUpdateSourceSnapshotAsync(connection, source =>
                        ProjectUpdateService.PreviewAsync(args[1], args[2], args[3], source));
                    var path = await WriteProjectUpdateResultAsync(preview);
                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(path);
                    return 0;
                }

                if (args.Length == 2 && args[0] == "projectapply")
                {
                    var preview = JsonSerializer.Deserialize<ProjectUpdatePreview>(await File.ReadAllTextAsync(args[1]))
                        ?? throw new InvalidOperationException("The project update preview is invalid.");
                    var connection = GetProjectUpdateConnection();
                    var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                    if (string.IsNullOrEmpty(appData))
                    {
                        throw new InvalidOperationException("Unable to locate the local application data directory for backups.");
                    }

                    var backupRoot = Path.Combine(appData, "SqlProjectPowerTools", "ProjectUpdateBackups");
                    var result = await WithProjectUpdateSourceSnapshotAsync(connection, source =>
                        ProjectUpdateApplier.ApplyAsync(preview, source, backupRoot));
                    var path = await WriteProjectUpdateResultAsync(result);
                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(path);
                    return 0;
                }

                // getrules "<SqlServerVersion>"
                // getrules "<SqlServerVersion>" "<rulesExpression>"
                if ((args.Length == 2 || args.Length == 3)
                    && args[0] == "getrules")
                {
                    try
                    {
                        var lister = new RulesLister(args[1]);
                        var rulesExpression = args.Length == 3 ? args[2] : string.Empty;
                        var rules = lister.GetRules(rulesExpression);

                        var path = Path.Join(Path.GetTempPath(), $"SqlProjRules_{Guid.NewGuid():N}.json");

                        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(rules), Encoding.UTF8);

                        await Console.Out.WriteLineAsync("Result:");
                        await Console.Out.WriteLineAsync(path);

                        return 0;
                    }
                    catch (ArgumentException ex)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync(ex.Message);
                        return 1;
                    }
                }

                // pipeline "<options path>" "<project file path>" "<dacpac path>" "<output root>" <overwrite>
                if (args.Length == 6
                    && args[0] == "pipeline"
                    && bool.TryParse(args[5], out bool overwritePipeline))
                {
                    var pipelineOptions = PipelineOptionsExtensions.TryRead(args[1]);

                    if (pipelineOptions == null)
                    {
                        await Console.Out.WriteLineAsync("Error:");
                        await Console.Out.WriteLineAsync("Could not read options");
                        return 1;
                    }

                    pipelineOptions.ProjectFilePath = args[2];
                    pipelineOptions.DacpacPath = args[3];
                    pipelineOptions.OutputRoot = args[4];
                    pipelineOptions.Overwrite = overwritePipeline;

                    var written = new PipelineGenerator(pipelineOptions).Generate();

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(string.Join("|", written));

                    return 0;
                }

                // merge "projectpath" "connectionString" "tableName" "schema"
                if (args.Length == 5
                    && (args[0] == "merge"))
                {
                    var result = MergeGenerator.Generate(args[1], args[2], args[3], args[4]);

                    await Console.Out.WriteLineAsync("Result:");
                    await Console.Out.WriteLineAsync(result);

                    return 0;
                }
            }
            else
            {
                await Console.Out.WriteLineAsync("Error:");
                await Console.Out.WriteLineAsync("Invalid command line");
                return 1;
            }

            return 0;
        }
        catch (UnsupportedSqlProjectException ex)
        {
            await Console.Out.WriteLineAsync("UnsupportedProject:");
            await Console.Out.WriteLineAsync(ex.Message);
            return 2;
        }
#pragma warning disable CA1031 // Do not catch general exception types
        catch (Exception ex)
        {
            await Console.Out.WriteLineAsync("Error:");
            await Console.Out.WriteLineAsync(ex.Demystify().ToString());
            return 1;
        }
#pragma warning restore CA1031 // Do not catch general exception types
    }

    private static string GetProjectUpdateConnection()
    {
        var connection = Environment.GetEnvironmentVariable(ProjectUpdatePreview.ConnectionEnvironmentVariable);
        return string.IsNullOrWhiteSpace(connection)
            ? throw new InvalidOperationException("A database connection is required for project update.")
            : connection;
    }

    private static async Task<T> WithProjectUpdateSourceSnapshotAsync<T>(
        string connection,
        Func<Func<SchemaCompareEndpoint>, Task<T>> action)
    {
        var path = Path.Combine(Path.GetTempPath(), $"SqlProjSource_{Guid.NewGuid():N}.dacpac");
        SchemaCompareEndpoint? endpoint = null;
        SchemaCompareEndpoint GetSource()
        {
            if (endpoint == null)
            {
                new SchemaExtractor(connection).Extract(path, DacExtractTarget.SchemaObjectType);
                endpoint = new SchemaCompareDacpacEndpoint(path);
            }

            return endpoint;
        }

        try
        {
            return await action(GetSource);
        }
        finally
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static async Task<string> WriteProjectUpdateResultAsync<T>(T result)
    {
        var path = Path.Combine(Path.GetTempPath(), $"SqlProjUpdate_{Guid.NewGuid():N}.json");
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await JsonSerializer.SerializeAsync(stream, result);
        return path;
    }
}
