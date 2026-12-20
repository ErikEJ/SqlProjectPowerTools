using DacFXToolLib.Common;

namespace DacFXToolLib.Tests;

public sealed class EvaluatedSqlProjectTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"EvaluatedSqlProjectTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task LoadAsync_UsesEvaluatedContentAndExcludesDeploymentAndOutputFiles()
    {
        var project = CreateProject();
        Write("dbo\\Table.sql", "CREATE TABLE dbo.T (Id int);");
        Write("Pre-Deployment\\Script.sql", "SELECT 1;");
        Write("obj\\Ignored.sql", "SELECT 1;");
        Write("bin\\Ignored.sql", "SELECT 1;");

        var result = await EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU");

        Assert.Equal("Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider", result.SchemaProvider);
        Assert.Equal(Path.Combine(root, "dbo", "Table.sql"), Assert.Single(result.Files));
    }

    [Fact]
    public async Task LoadAsync_ReflectsAddedAndDeletedFiles()
    {
        var project = CreateProject();
        Write("Old.sql", "CREATE TABLE dbo.OldTable (Id int);");
        var before = await EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU");

        File.Delete(Path.Combine(root, "Old.sql"));
        Write("dbo\\Tables\\New.sql", "CREATE TABLE dbo.NewTable (Id int);");
        var after = await EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU");

        Assert.Equal(Path.Combine(root, "Old.sql"), Assert.Single(before.Files));
        Assert.Equal(Path.Combine(root, "dbo", "Tables", "New.sql"), Assert.Single(after.Files));
    }

    [Theory]
    [InlineData("<ItemGroup><Content Remove=\"Excluded.sql\" /></ItemGroup>")]
    [InlineData("<ItemGroup><ProjectReference Include=\"Other.csproj\" /></ItemGroup>")]
    [InlineData("<PropertyGroup><Collation>Latin1_General_CI_AS</Collation></PropertyGroup>")]
    public async Task LoadAsync_RejectsUnsupportedProjectConfigurations(string content)
    {
        var project = CreateProject(content);

        await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() => EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU"));
    }

    [Fact]
    public async Task LoadAsync_RejectsUnverifiedSdkVersions()
    {
        var project = CreateProject();
        await File.WriteAllTextAsync(project, "<Project Sdk=\"MSBuild.Sdk.SqlProj/5.0.0\" />");

        var exception = await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() => EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU"));

        Assert.Contains("4.4.0", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_RejectsSqlCmdVariables()
    {
        var project = CreateProject();
        Write("Table.sql", "CREATE TABLE dbo.T (Id $(ColumnType));");

        var exception = await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() => EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU"));

        Assert.Contains("SQLCMD", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_RejectsDeploymentScriptsWithSqlCmdIncludes()
    {
        var project = CreateProject("<ItemGroup><PostDeploy Include=\"PostDeployment.sql\" /></ItemGroup>");
        Write("PostDeployment.sql", ":r Included.sql");
        Write("Included.sql", "SELECT 1;");

        var exception = await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() =>
            EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU"));

        Assert.Contains("SQLCMD includes", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LoadAsync_IgnoresAutomaticMsBuildResponseFiles()
    {
        var project = CreateProject();
        await File.WriteAllTextAsync(Path.Combine(root, "MSBuild.rsp"), "-property:SqlServerVersion=Sql120");

        var result = await EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU");

        Assert.Equal("Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider", result.SchemaProvider);
    }

    [Fact]
    public async Task LoadAsync_RejectsNonLiteralTargetFrameworkBeforeEvaluation()
    {
        var project = CreateProject();
        await File.WriteAllTextAsync(project, "<Project Sdk=\"MSBuild.Sdk.SqlProj/4.4.0\"><PropertyGroup><TargetFramework>$(InjectedFramework)</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup></Project>");

        var exception = await Assert.ThrowsAsync<UnsupportedSqlProjectException>(() => EvaluatedSqlProject.LoadAsync(project, "Debug", "AnyCPU"));

        Assert.Contains("TargetFramework literal", exception.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private string CreateProject(string additionalContent = "")
    {
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "Project.csproj");
        File.WriteAllText(path, $"<Project Sdk=\"MSBuild.Sdk.SqlProj/4.4.0\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup>{additionalContent}</Project>");
        return path;
    }

    private void Write(string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath.Replace('\\', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
