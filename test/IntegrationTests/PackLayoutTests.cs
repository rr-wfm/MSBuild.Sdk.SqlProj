using System.IO.Compression;
using System.Text;
using NuGet.Packaging;
using Shouldly;

namespace MSBuild.Sdk.SqlProj.IntegrationTests;

[TestClass]
[TestCategory("Pack")]
public sealed class PackLayoutTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public async Task Pack_PlacesDacpacInToolsFolder()
    {
        var directory = Directory.CreateTempSubdirectory("SqlProjPack_");
        try
        {
            var projectPath = RepositoryWorkspace.PrepareTestProject(directory);

            await ProcessRunner.RunAsync(
                directory.FullName,
                "dotnet",
                ["pack", projectPath, "-c", "Release", RepositoryWorkspace.DacpacToolProperty],
                TestContext.WriteLine,
                TestContext.CancellationToken);

            var package = Directory.EnumerateFiles(directory.FullName, "*.nupkg", SearchOption.AllDirectories).SingleOrDefault();
            package.ShouldNotBeNull("Expected the pack output to produce a single NuGet package.");

            using var stream = File.OpenRead(package);
            using var reader = new PackageArchiveReader(stream);
            var dacpacEntries = reader.GetFiles()
                .Where(path => path.EndsWith(".dacpac", StringComparison.OrdinalIgnoreCase))
                .ToList();
            dacpacEntries.ShouldContain("tools/TestProject.dacpac");
            dacpacEntries.ShouldAllBe(path => path.StartsWith("tools/", StringComparison.Ordinal));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [TestMethod]
    public async Task Pack_TemplatesHaveValidPathsAndCanBeInstalled()
    {
        var directory = Directory.CreateTempSubdirectory("SqlProjTemplates_");
        try
        {
            var templates = Path.Combine(RepositoryWorkspace.Root, "src", "MSBuild.Sdk.SqlProj.Templates");
            var packageDirectory = Path.Combine(directory.FullName, "packages");
            await ProcessRunner.RunAsync(
                directory.FullName,
                "dotnet",
                ["pack", Path.Combine(templates, "MSBuild.Sdk.SqlProj.Templates.msbuildproj"), "-c", "Release", "-o", packageDirectory],
                TestContext.WriteLine,
                TestContext.CancellationToken);

            var package = Directory.EnumerateFiles(packageDirectory, "*.nupkg").Single();
            using (var archive = ZipFile.OpenRead(package))
            {
                var entries = archive.Entries.Select(entry => entry.FullName).ToList();
                entries.ShouldAllBe(path => !path.Contains('\\') && !path.Contains("//", StringComparison.Ordinal));
                var templateDirectory = Path.Combine(templates, "templates");
                foreach (var file in Directory.EnumerateFiles(templateDirectory, "*", SearchOption.AllDirectories))
                {
                    var relativePath = Path.GetRelativePath(templateDirectory, file).Replace('\\', '/');
                    entries.ShouldContain($"content/{relativePath}");
                }
            }

            var hive = Path.Combine(directory.FullName, "hive");
            var output = new StringBuilder();
            await ProcessRunner.RunAsync(
                directory.FullName,
                "dotnet",
                ["new", "install", package, "--debug:custom-hive", hive],
                text => { output.Append(text); TestContext.WriteLine(text); },
                TestContext.CancellationToken);
            output.ToString().ShouldNotContain("Error:");

            var projectDirectory = Path.Combine(directory.FullName, "project");
            await ProcessRunner.RunAsync(
                directory.FullName,
                "dotnet",
                ["new", "sqlproj", "-n", "Example", "-o", projectDirectory, "--erDiagram", "true", "--sqlServerVersion", "Sql160", "--debug:custom-hive", hive],
                TestContext.WriteLine,
                TestContext.CancellationToken);
            File.Exists(Path.Combine(projectDirectory, "Example.csproj")).ShouldBeTrue();
            File.Exists(Path.Combine(projectDirectory, "README.md")).ShouldBeTrue();
            File.Exists(Path.Combine(projectDirectory, "Example_erdiagram.json")).ShouldBeTrue();
            File.ReadAllText(Path.Combine(projectDirectory, "Example.csproj")).ShouldContain("<SqlServerVersion>Sql160</SqlServerVersion>");

            await ProcessRunner.RunAsync(
                directory.FullName,
                "dotnet",
                ["new", "table", "-n", "ExampleTable", "-o", projectDirectory, "--debug:custom-hive", hive],
                TestContext.WriteLine,
                TestContext.CancellationToken);
            File.Exists(Path.Combine(projectDirectory, "ExampleTable.sql")).ShouldBeTrue();
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
