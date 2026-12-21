using System.Diagnostics;
using DacFXToolLib.Common;

namespace DacFXToolLib.Tests;

public sealed class ProjectUpdateConnectionTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public async Task ProjectUpdateVerbs_RejectBlankConnections(string? connection)
    {
        var previewPath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(previewPath, "{}");

            var (previewExitCode, previewOutput) = await RunAsync(connection, "projectpreview", "missing.csproj", "Debug", "AnyCPU");
            var (applyExitCode, applyOutput) = await RunAsync(connection, "projectapply", previewPath);

            Assert.Equal(1, previewExitCode);
            Assert.Contains("A database connection is required for project update.", previewOutput, StringComparison.Ordinal);
            Assert.Equal(1, applyExitCode);
            Assert.Contains("A database connection is required for project update.", applyOutput, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(previewPath);
        }
    }

    [Fact]
    public async Task ProjectPreview_AcceptsNonblankConnectionForFurtherValidation()
    {
        var (exitCode, output) = await RunAsync("Server=localhost;Database=Test;", "projectpreview", "missing.csproj", "Debug", "AnyCPU");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("A database connection is required for project update.", output, StringComparison.Ordinal);
        Assert.Contains("missing.csproj", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ProjectPreview_ReportsUnsupportedProjectsBeforeConnectingToDatabase()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"UnsupportedSqlProject_{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var project = Path.Combine(directory, "Project.csproj");
        await File.WriteAllTextAsync(project,
            "<Project Sdk=\"MSBuild.Sdk.SqlProj/4.4.0\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup><ItemGroup><PackageReference Include=\"Example\" Version=\"1.0.0\" /></ItemGroup></Project>");
        try
        {
            var (exitCode, output) = await RunAsync("Server=localhost;Database=Test;", "projectpreview", project, "Debug", "AnyCPU");

            Assert.Equal(2, exitCode);
            Assert.Contains("UnsupportedProject:", output, StringComparison.Ordinal);
            Assert.Contains("PackageReference", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(string? connection, params string[] arguments)
    {
        var directory = AppContext.BaseDirectory;
        var startInfo = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        startInfo.ArgumentList.Add("exec");
        startInfo.ArgumentList.Add("--runtimeconfig");
        startInfo.ArgumentList.Add(Path.Combine(directory, "DacFXToolLib.Tests.runtimeconfig.json"));
        startInfo.ArgumentList.Add("--depsfile");
        startInfo.ArgumentList.Add(Path.Combine(directory, "DacFXToolLib.Tests.deps.json"));
        startInfo.ArgumentList.Add(Path.Combine(directory, "DacFXTool.dll"));
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        startInfo.Environment[ProjectUpdatePreview.ConnectionEnvironmentVariable] = connection;
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Unable to start the CLI.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await output + await error);
    }
}
