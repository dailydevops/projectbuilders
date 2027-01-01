namespace NetEvolve.ProjectBuilders.TUnit.Tests.Integration;

using System;
using System.IO;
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
            .AddEnvironmentVariable("RestoreAdditionalProjectSources", packageBuilder.FullPath)
            // The fixed package version must not end up in the global packages folder.
            .AddEnvironmentVariable("NUGET_PACKAGES", factory.DirectoryBuilder.GetFilePath("packages"))
            .AddCSharpProject(builder =>
            {
                _ = builder.WithTargetFramework(TargetFramework.Net10).AddPackageReference(packageId, "999.999.999");
                builder.AddCSharpFile("Consumer", "public class Consumer : Library { }");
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
            builder.AddCSharpFile("Consumer", "public class Consumer : Library { }");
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
            "public class Library { }",
            cancellationToken
        );

        return (packageId, projectPath);
    }
}
