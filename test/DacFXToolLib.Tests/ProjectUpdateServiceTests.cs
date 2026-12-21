using System.Security.AccessControl;
using System.Security.Principal;
using DacFXToolLib.Common;
using Microsoft.SqlServer.Dac.Compare;

namespace DacFXToolLib.Tests;

public sealed class ProjectUpdateServiceTests : IDisposable
{
    private const string Provider = "Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"ProjectUpdateServiceTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task VerifyAsync_RejectsChangesToUnchangedSqlInput()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(target, "First.sql", "CREATE TABLE dbo.First (Id int);");
        Write(source, "Other.sql", "CREATE TABLE dbo.Other (Id int);");
        Write(target, "Other.sql", "CREATE TABLE dbo.Other (Id int);");
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);
        await File.AppendAllTextAsync(Path.Combine(target, "Other.sql"), "\n-- changed after preview");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectUpdateService.VerifyAsync(preview, endpoint));

        Assert.Contains("changed after the preview", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Added", await File.ReadAllTextAsync(Path.Combine(target, "First.sql")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task VerifyAsync_RejectsChangesToSourceSchema()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        Write(target, "First.sql", original);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Different int);");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectUpdateService.VerifyAsync(preview, endpoint));

        Assert.Contains("changed after the preview", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "First.sql")));
    }

    [Fact]
    public async Task VerifyAsync_ReturnsTheApprovedStagedFilesWhenNothingChanges()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(target, "First.sql", "CREATE TABLE dbo.First (Id int);");
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);

        var staged = await ProjectUpdateService.VerifyAsync(preview, endpoint);

        Assert.Single(staged.Files);
        Assert.Equal("Change", Assert.Single(preview.Files).Action);
        Assert.DoesNotContain("Added", await File.ReadAllTextAsync(Path.Combine(target, "First.sql")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PreviewAsync_RejectsGeneratedFileThatWouldBecomeDeploymentScript()
    {
        var source = CreateProject("source");
        var target = CreateProject("target", "<ItemGroup><PreDeploy Include=\"dbo/Tables/*.sql\" /></ItemGroup>");
        Write(source, "NewTable.sql", "CREATE TABLE dbo.NewTable (Id int);");
        var endpoint = () => Endpoint(source);

        await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() =>
            ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint));
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("3.2.0")]
    [InlineData("4.4.0")]
    [InlineData("5.0.1")]
    [InlineData("")]
    public async Task PreviewAsync_UsesSqlProjectSdkVersion(string version)
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        var sdk = string.IsNullOrEmpty(version) ? "MSBuild.Sdk.SqlProj" : $"MSBuild.Sdk.SqlProj/{version}";
        await File.WriteAllTextAsync(Path.Combine(target, "Project.csproj"), $"<Project Sdk=\"{sdk}\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup></Project>");
        if (string.IsNullOrEmpty(version))
        {
            await File.WriteAllTextAsync(Path.Combine(root, "global.json"), "{\"msbuild-sdks\":{\"MSBuild.Sdk.SqlProj\":\"5.0.1\"}}");
        }

        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(target, "First.sql", "CREATE TABLE dbo.First (Id int);");

        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", () => Endpoint(source));

        Assert.Equal("Change", Assert.Single(preview.Files).Action);
    }

    [WindowsFact]
    public async Task ApplyAsync_WritesApprovedFilesAndKeepsOriginalsInBackup()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(source, "NewTable.sql", "CREATE TABLE dbo.NewTable (Id int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        var obsolete = "CREATE TABLE dbo.Obsolete (Id int);";
        Write(target, "First.sql", original);
        Write(target, "Obsolete.sql", obsolete);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);

        var result = await ProjectUpdateApplier.ApplyAsync(preview, endpoint, Path.Combine(root, "backups"));

        Assert.Contains("Added", await File.ReadAllTextAsync(Path.Combine(target, "First.sql")), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(target, "dbo", "Tables", "NewTable.sql")));
        Assert.False(File.Exists(Path.Combine(target, "Obsolete.sql")));
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(result.BackupDirectory, "Files", "First.sql")));
        Assert.Equal(obsolete, await File.ReadAllTextAsync(Path.Combine(result.BackupDirectory, "Files", "Obsolete.sql")));
        Assert.True(File.Exists(Path.Combine(result.BackupDirectory, "manifest.json")));
    }

    [WindowsFact]
    public async Task ApplyAsync_RejectsHardLinkedInputBeforeWriting()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        Write(target, "First.sql", original);
        var external = Path.Combine(root, "external.sql");
        var targetFile = Path.Combine(target, "First.sql");
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            Arguments = $"/d /c mklink /H \"{external}\" \"{targetFile}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        using var process = System.Diagnostics.Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to create the test hard link.");
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);
        var backupRoot = Path.Combine(root, "backups");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectUpdateApplier.ApplyAsync(preview, endpoint, backupRoot));

        Assert.Contains("Hard-linked", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(targetFile));
        Assert.Equal(original, await File.ReadAllTextAsync(external));
        Assert.False(Directory.Exists(backupRoot));
    }

    [Fact]
    public async Task ApplyAsync_RejectsNonWindowsBeforeWriting()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        Write(target, "First.sql", original);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);
        var backupRoot = Path.Combine(root, "backups");

        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => ProjectUpdateApplier.ApplyAsync(preview, endpoint, backupRoot));

        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "First.sql")));
        Assert.False(Directory.Exists(backupRoot));
    }

    [Theory]
    [InlineData("PreDeploy", "Pre-Deployment")]
    [InlineData("PostDeploy", "Post-Deployment")]
    public async Task PreviewAsync_PreservesDeploymentScripts(string itemType, string folder)
    {
        var source = CreateProject("source");
        var target = CreateProject("target", $"<ItemGroup><{itemType} Include=\"{folder}/Script.sql\" /></ItemGroup>");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(target, "First.sql", "CREATE TABLE dbo.First (Id int);");
        var scriptDirectory = Directory.CreateDirectory(Path.Combine(target, folder)).FullName;
        const string script = "PRINT 'deployment';";
        Write(scriptDirectory, "Script.sql", script);

        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", () => Endpoint(source));

        Assert.Single(preview.Files);
        Assert.Equal("First.sql", preview.Files[0].Path);
        Assert.Equal(script, await File.ReadAllTextAsync(Path.Combine(scriptDirectory, "Script.sql")));
    }

    [WindowsFact]
    public async Task ApplyAsync_RestoresCompletedChangesWhenALaterWriteFails()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(source, "Schema.sql", "CREATE SCHEMA zblocker;");
        Write(source, "NewTable.sql", "CREATE TABLE zblocker.NewTable (Id int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        var obsolete = "CREATE TABLE dbo.Obsolete (Id int);";
        Write(target, "First.sql", original);
        Write(target, "Obsolete.sql", obsolete);
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("This test uses Windows directory permissions.");
        }

        var blockedDirectory = Directory.CreateDirectory(Path.Combine(target, "zblocker"));
        var originalSecurity = blockedDirectory.GetAccessControl();
        var deniedSecurity = blockedDirectory.GetAccessControl();
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Unable to identify the current Windows user.");
        deniedSecurity.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.CreateDirectories, AccessControlType.Deny));
        var endpoint = () => Endpoint(source);
        var backupRoot = Path.Combine(root, "backups");
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);

        try
        {
            blockedDirectory.SetAccessControl(deniedSecurity);
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectUpdateApplier.ApplyAsync(preview, endpoint, backupRoot));

            Assert.Contains("restored", exception.Message, StringComparison.Ordinal);
            Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "First.sql")));
            Assert.Equal(obsolete, await File.ReadAllTextAsync(Path.Combine(target, "Obsolete.sql")));
            var schemaFile = Assert.Single(preview.Files, file => file.Path.EndsWith("zblocker.sql", StringComparison.OrdinalIgnoreCase));
            Assert.False(File.Exists(Path.Combine(target, schemaFile.Path)));
            var backup = Assert.Single(Directory.GetDirectories(backupRoot));
            Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(backup, "Files", "First.sql")));
            Assert.Equal(obsolete, await File.ReadAllTextAsync(Path.Combine(backup, "Files", "Obsolete.sql")));
            Assert.True(File.Exists(Path.Combine(backup, "manifest.json")));
        }
        finally
        {
            blockedDirectory.SetAccessControl(originalSecurity);
        }
    }

    [Fact]
    public async Task ApplyAsync_RejectsBackupInsideProjectBeforeWriting()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        Write(target, "First.sql", original);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => ProjectUpdateApplier.ApplyAsync(preview, endpoint, Path.Combine(target, "backups")));

        Assert.Contains("outside the SQL project", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "First.sql")));
        Assert.False(Directory.Exists(Path.Combine(target, "backups")));
    }

    [Fact]
    public async Task ApplyAsync_RejectsBackupPathThatResolvesIntoProjectThroughSymlink()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        var original = "CREATE TABLE dbo.First (Id int);";
        Write(target, "First.sql", original);
        var endpoint = () => Endpoint(source);
        var preview = await ProjectUpdateService.PreviewAsync(Path.Combine(target, "Project.csproj"), "Debug", "AnyCPU", endpoint);
        var link = Path.Combine(root, "backup-link");
        if (OperatingSystem.IsWindows())
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                Arguments = "/d /c mklink /J backup-link target",
                WorkingDirectory = root,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var process = System.Diagnostics.Process.Start(startInfo)
                ?? throw new InvalidOperationException("Unable to start cmd.exe to create the test junction.");
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
        else
        {
            Directory.CreateSymbolicLink(link, target);
        }

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ProjectUpdateApplier.ApplyAsync(preview, endpoint, Path.Combine(link, "backups")));

        Assert.Contains("Symbolic links and junctions are not supported", exception.Message, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "First.sql")));
        Assert.False(Directory.Exists(Path.Combine(target, "backups")));
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            var backupLink = Path.Combine(root, "backup-link");
            if (Directory.Exists(backupLink) && (File.GetAttributes(backupLink) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(backupLink);
            }

            Directory.Delete(root, true);
        }
    }

    private string CreateProject(string name, string additionalContent = "")
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Project.csproj"), $"<Project Sdk=\"MSBuild.Sdk.SqlProj/4.4.0\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup>{additionalContent}</Project>");
        return directory;
    }

    private static SchemaCompareProjectEndpoint Endpoint(string directory) => new(
        Path.Combine(directory, "Project.csproj"), Directory.GetFiles(directory, "*.sql"), Provider);

    private static void Write(string directory, string name, string content) => File.WriteAllText(Path.Combine(directory, name), content);

    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class WindowsFactAttribute : FactAttribute
    {
        public WindowsFactAttribute()
        {
            if (!OperatingSystem.IsWindows())
            {
                Skip = "This test requires Windows.";
            }
        }
    }
}
