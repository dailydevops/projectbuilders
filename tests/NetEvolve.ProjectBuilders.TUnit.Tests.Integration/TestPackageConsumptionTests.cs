namespace NetEvolve.ProjectBuilders.TUnit.Tests.Integration;

using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.ProjectBuilders;
using NetEvolve.ProjectBuilders.Builders;
using NetEvolve.ProjectBuilders.Models;

// Uses the public API only, like a package user.
[ClassDataSource<TemporaryDirectory>]
public class TestPackageConsumptionTests(TemporaryDirectory directory)
{
    [Test]
    public async Task BuildAsync_PackageReferenceToPackedProject_BuildsAgainstPackage(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var (packageId, projectPath) = await CreateLibraryAsync(cancellationToken);
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        packageBuilder.SetPackagePaths([projectPath]);
        await packageBuilder.CreateAsync(cancellationToken);

        await using var factory = ProjectFactory.Create(packageBuilder);
        _ = factory
            // The fixed package version must not end up in the global packages folder.
            .AddEnvironmentVariable("NUGET_PACKAGES", factory.DirectoryBuilder.GetFilePath("packages"))
            .AddCSharpProject(builder =>
            {
                _ = builder.WithTargetFramework(TargetFramework.Net10).AddPackageReference(packageId, "999.999.999");
                builder.AddCSharpFile("Consumer", $"public class Consumer : {packageId}.Library {{ }}");
            });

        // Act
        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        // Assert
        _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_PackedProjectAndConfiguredSource_RestoresFromBoth(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var (configuredId, configuredProjectPath) = await CreateLibraryAsync(cancellationToken);
        await using var configuredSource = ProjectFactory.CreateTestPackageBuilder();
        configuredSource.SetPackagePaths([configuredProjectPath]);
        await configuredSource.CreateAsync(cancellationToken);

        var (packageId, projectPath) = await CreateLibraryAsync(cancellationToken);
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        packageBuilder.SetPackagePaths([projectPath]);
        await packageBuilder.CreateAsync(cancellationToken);

        await using var factory = ProjectFactory.Create(packageBuilder);
        await factory.DirectoryBuilder.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            factory.DirectoryBuilder.GetFilePath("nuget.config"),
            $"""<configuration><packageSources><add key="synthetic" value="{configuredSource.FullPath}" /></packageSources></configuration>""",
            cancellationToken
        );
        _ = factory
            // The fixed package version must not end up in the global packages folder.
            .AddEnvironmentVariable("NUGET_PACKAGES", factory.DirectoryBuilder.GetFilePath("packages"))
            .AddCSharpProject(builder =>
            {
                _ = builder
                    .WithTargetFramework(TargetFramework.Net10)
                    .AddPackageReference(packageId, "999.999.999")
                    .AddPackageReference(configuredId, "999.999.999");
                builder.AddCSharpFile("Consumer", $"public class Consumer : {packageId}.Library {{ }}");
            });

        // Act
        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        // Assert
        _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_ProjectReferenceWithPackageBuilder_PacksReferencedProject(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var (packageId, projectPath) = await CreateLibraryAsync(cancellationToken);
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        await using var factory = ProjectFactory.Create(packageBuilder);
        _ = factory.AddCSharpProject(builder =>
        {
            _ = builder.WithTargetFramework(TargetFramework.Net10).AddProjectReference(projectPath);
            builder.AddCSharpFile("Consumer", $"public class Consumer : {packageId}.Library {{ }}");
        });

        // Act
        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        // Assert
        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
            _ = await Assert
                .That(File.Exists(Path.Combine(packageBuilder.FullPath, $"{packageId}.999.999.999.nupkg")))
                .IsTrue();
        }
    }

    [Test]
    public async Task BuildAsync_RelativeProjectReferenceWithPackageBuilder_PacksReferencedProject(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var (packageId, projectPath) = await CreateLibraryAsync(cancellationToken);
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        await using var factory = ProjectFactory.Create(packageBuilder);
        var include = Path.GetRelativePath(factory.DirectoryBuilder.FullPath, projectPath);
        _ = factory.AddCSharpProject(builder =>
        {
            _ = builder.WithTargetFramework(TargetFramework.Net10).AddProjectReference(include);
            builder.AddCSharpFile("Consumer", $"public class Consumer : {packageId}.Library {{ }}");
        });

        // Act
        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        // Assert
        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
            _ = await Assert
                .That(File.Exists(Path.Combine(packageBuilder.FullPath, $"{packageId}.999.999.999.nupkg")))
                .IsTrue();
        }
    }

    // The package ID and version stay the same, like in two test runs of a package user.
    [Test]
    public async Task BuildAsync_ProjectChangedAndPackedAgain_BuildsAgainstNewPackage(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        const string packageId = "SyntheticRepackedLibrary";
        var libraryDirectory = directory.CreateDirectory(packageId);
        var projectPath = libraryDirectory.GetFilePath($"{packageId}.csproj");
        await File.WriteAllTextAsync(
            projectPath,
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""",
            cancellationToken
        );

        foreach (var member in new[] { "First", "Second" })
        {
            await File.WriteAllTextAsync(
                libraryDirectory.GetFilePath("Library.cs"),
                $"namespace {packageId} {{ public static class Library {{ public const int {member} = 1; }} }}",
                cancellationToken
            );
            await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
            packageBuilder.SetPackagePaths([projectPath]);
            await packageBuilder.CreateAsync(cancellationToken);

            await using var factory = ProjectFactory.Create(packageBuilder);
            _ = factory.AddCSharpProject(builder =>
            {
                _ = builder.WithTargetFramework(TargetFramework.Net10).AddPackageReference(packageId, "999.999.999");
                builder.AddCSharpFile(
                    "Consumer",
                    $"public static class Consumer {{ public const int Value = {packageId}.Library.{member}; }}"
                );
            });

            // Act
            var result = await factory.BuildAsync(cancellationToken: cancellationToken);

            // Assert
            _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
        }
    }

    // The dependency is changed and packed again under the same ID and version, like in two test runs.
    [Test]
    public async Task CreateAsync_PackageDependsOnEarlierAddedPackage_PacksAgainstCurrentDependency(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var (dependencyId, dependencyPath) = await CreateLibraryAsync(cancellationToken);
        var (packageId, projectPath) = await CreateLibraryAsync(cancellationToken);
        await File.WriteAllTextAsync(
            projectPath,
            $"""<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include="{dependencyId}" Version="999.999.999" /></ItemGroup></Project>""",
            cancellationToken
        );
        var globalPackages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

        foreach (var member in new[] { "First", "Second" })
        {
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(dependencyPath)!, "Library.cs"),
                $"namespace {dependencyId} {{ public static class Library {{ public const int {member} = 1; }} }}",
                cancellationToken
            );
            await File.WriteAllTextAsync(
                Path.Combine(Path.GetDirectoryName(projectPath)!, "Library.cs"),
                $"namespace {packageId} {{ public static class Library {{ public const int Value = {dependencyId}.Library.{member}; }} }}",
                cancellationToken
            );
            await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
            packageBuilder.SetPackagePaths([dependencyPath]);
            packageBuilder.SetPackagePaths([projectPath]);

            // Act
            await packageBuilder.CreateAsync(cancellationToken);

            // Assert
            using (Assert.Multiple())
            {
                _ = await Assert
                    .That(File.Exists(Path.Combine(packageBuilder.FullPath, $"{packageId}.999.999.999.nupkg")))
                    .IsTrue();
                _ = await Assert
                    .That(
                        Directory
                            .EnumerateDirectories(globalPackages)
                            .Any(x => x.EndsWith(dependencyId, StringComparison.OrdinalIgnoreCase))
                    )
                    .IsFalse();
            }
        }
    }

    private async Task<(string PackageId, string ProjectPath)> CreateLibraryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var packageId = $"Library{Guid.NewGuid():N}";
        var libraryDirectory = directory.CreateDirectory(packageId);
        var projectPath = libraryDirectory.GetFilePath($"{packageId}.csproj");

        await File.WriteAllTextAsync(
            projectPath,
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""",
            cancellationToken
        );
        await File.WriteAllTextAsync(
            libraryDirectory.GetFilePath("Library.cs"),
            $"namespace {packageId} {{ public class Library {{ }} }}",
            cancellationToken
        );

        return (packageId, projectPath);
    }
}
