using System.Text;
using Microsoft.SqlServer.Dac.Compare;

namespace DacFXToolLib.Tests;

public sealed class StagedProjectComparisonTests : IDisposable
{
    private const string Provider = "Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"StagedProjectComparisonTests_{Guid.NewGuid():N}");

    [Fact]
    public async Task Compare_StagesAddChangeAndDelete_WithoutModifyingProject()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "Parent.sql", "CREATE TABLE dbo.Parent (Id int NOT NULL PRIMARY KEY);");
        Write(target, "Parent.sql", "CREATE TABLE dbo.Parent (Id int NOT NULL PRIMARY KEY);");
        Write(source, "Child.sql", "CREATE TABLE dbo.Child (Id int NOT NULL PRIMARY KEY, ParentId int NULL);\nGO\nALTER TABLE dbo.Child ADD CONSTRAINT FK_Child_Parent FOREIGN KEY (ParentId) REFERENCES dbo.Parent(Id);");
        var originalChild = "CREATE TABLE dbo.Child (Id int NOT NULL PRIMARY KEY, ParentId int NULL);";
        Write(target, "Child.sql", originalChild);
        Write(source, "NewTable.sql", "CREATE TABLE dbo.NewTable (Id int NOT NULL);");
        Write(target, "Obsolete.sql", "CREATE TABLE dbo.Obsolete (Id int NOT NULL);");

        var sourceEndpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);
        var sourceCount = 0;
        var preview = await StagedProjectComparison.CompareAsync(
            () =>
            {
                sourceCount++;
                return sourceEndpoint();
            }, Path.Combine(target, "Project.csproj"), Directory.GetFiles(target, "*.sql"), Provider, "Debug", "AnyCPU");

        Assert.Equal(1, sourceCount);
        Assert.Contains(preview.Files, f => f.RelativePath.EndsWith("NewTable.sql", StringComparison.OrdinalIgnoreCase) && f.Before == null && f.After != null);
        var child = Assert.Single(preview.Files, f => f.RelativePath == "Child.sql");
        Assert.Contains("FK_Child_Parent", Encoding.UTF8.GetString(child.After!.Value.Span), StringComparison.Ordinal);
        Assert.Contains(preview.Files, f => f.RelativePath == "Obsolete.sql" && f.Before != null && f.After == null);
        Assert.Equal(originalChild, await File.ReadAllTextAsync(Path.Combine(target, "Child.sql")));
        Assert.True(File.Exists(Path.Combine(target, "Obsolete.sql")));
        Assert.False(File.Exists(Path.Combine(target, "dbo", "Tables", "NewTable.sql")));
    }

    [Fact]
    public async Task Compare_MixedObjectFile_PreservesTheOtherObject()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "First.sql", "CREATE TABLE dbo.First (Id int, Added int);");
        Write(source, "Second.sql", "CREATE TABLE dbo.Second (Id int);");
        var original = "CREATE TABLE dbo.First (Id int);\nGO\nCREATE TABLE dbo.Second (Id int);";
        Write(target, "Mixed.sql", original);
        var endpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);

        var preview = await StagedProjectComparison.CompareAsync(
            endpoint, Path.Combine(target, "Project.csproj"), Directory.GetFiles(target, "*.sql"), Provider, "Debug", "AnyCPU");

        var change = Assert.Single(preview.Files, f => f.RelativePath == "Mixed.sql");
        var stagedText = Encoding.UTF8.GetString(change.After!.Value.Span);
        Assert.Contains("Second", stagedText, StringComparison.Ordinal);
        Assert.Contains("Added", stagedText, StringComparison.Ordinal);
        Assert.Equal(original, await File.ReadAllTextAsync(Path.Combine(target, "Mixed.sql")));
    }

    [Fact]
    public async Task Compare_RejectsInputsOutsideProject()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "Table.sql", "CREATE TABLE dbo.T (Id int);");
        var endpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StagedProjectComparison.CompareAsync(
            endpoint, Path.Combine(target, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider, "Debug", "AnyCPU"));

        Assert.Contains("outside the project directory", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Compare_RejectsCollisionWithNonInputFile()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "Table.sql", "CREATE TABLE dbo.NewTable (Id int);");
        var collisionDirectory = Path.Combine(target, "dbo", "Tables");
        Directory.CreateDirectory(collisionDirectory);
        Write(collisionDirectory, "NewTable.sql", "unrelated content");
        var endpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StagedProjectComparison.CompareAsync(
            endpoint, Path.Combine(target, "Project.csproj"), [], Provider, "Debug", "AnyCPU"));

        Assert.Contains("overwrite an existing path", exception.Message, StringComparison.Ordinal);
        Assert.Equal("unrelated content", await File.ReadAllTextAsync(Path.Combine(collisionDirectory, "NewTable.sql")));
    }

    [Fact]
    public async Task Compare_RejectsFileBlockingGeneratedDirectory()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "Table.sql", "CREATE TABLE dbo.NewTable (Id int);");
        Write(target, "dbo", "unrelated content");
        var endpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StagedProjectComparison.CompareAsync(
            endpoint, Path.Combine(target, "Project.csproj"), [], Provider, "Debug", "AnyCPU"));

        Assert.Contains("directory is required", exception.Message, StringComparison.Ordinal);
        Assert.Equal("unrelated content", await File.ReadAllTextAsync(Path.Combine(target, "dbo")));
    }

    [Fact]
    public async Task Compare_RejectsObjectNamesContainingPathSeparators()
    {
        var source = CreateProject("source");
        var target = CreateProject("target");
        Write(source, "Table.sql", "CREATE TABLE dbo.[../escape] (Id int);");
        var endpoint = () => new SchemaCompareProjectEndpoint(
            Path.Combine(source, "Project.csproj"), Directory.GetFiles(source, "*.sql"), Provider);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StagedProjectComparison.CompareAsync(
            endpoint, Path.Combine(target, "Project.csproj"), [], Provider, "Debug", "AnyCPU"));

        Assert.Contains("path characters", exception.Message, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    private string CreateProject(string name)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "Project.csproj"), "<Project Sdk=\"MSBuild.Sdk.SqlProj/4.4.0\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><SqlServerVersion>Sql170</SqlServerVersion></PropertyGroup></Project>");
        return directory;
    }

    private static void Write(string directory, string name, string content) => File.WriteAllText(Path.Combine(directory, name), content);
}
