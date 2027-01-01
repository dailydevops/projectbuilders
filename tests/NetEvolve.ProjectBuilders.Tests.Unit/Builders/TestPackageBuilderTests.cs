namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CliWrap.Exceptions;
using NetEvolve.ProjectBuilders.Builders;

// Note: TestPackageBuilder.CreateAsync's happy path (actually invoking `dotnet pack` to pack a
// project) requires the .NET SDK plus network access for restore and is out of scope for a fast,
// deterministic unit test - that behavior is covered by a real integration test instead.
public class TestPackageBuilderTests
{
    [Test]
    public async Task SetPackagePaths_WithNull_ThrowsArgumentNullException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);

        // Act
        void Act() => builder.SetPackagePaths(null!);

        // Assert
        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task SetPackagePaths_WithWhitespaceEntries_FiltersThemOut()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);
        string[] paths = ["  ", string.Empty, "\t", "C:\\project\\a.csproj"];

        // Act
        builder.SetPackagePaths(paths);

        // Assert
        using (Assert.Multiple())
        {
            _ = await Assert.That(builder._packagePaths.Count).IsEqualTo(1);
            _ = await Assert.That(builder._packagePaths).Contains("C:\\project\\a.csproj");
        }
    }

    [Test]
    public async Task SetPackagePaths_WithDuplicates_Dedupes()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);
        string[] paths = ["C:\\project\\a.csproj", "C:\\PROJECT\\A.CSPROJ", "C:\\project\\b.csproj"];

        // Act
        builder.SetPackagePaths(paths);

        // Assert
        _ = await Assert.That(builder._packagePaths.Count).IsEqualTo(2);
    }

    [Test]
    public async Task SetPackagePaths_CalledTwice_AccumulatesAcrossCalls()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);

        // Act
        builder.SetPackagePaths(["C:\\project\\a.csproj"]);
        builder.SetPackagePaths(["C:\\project\\a.csproj", "C:\\project\\b.csproj"]);

        // Assert
        _ = await Assert.That(builder._packagePaths.Count).IsEqualTo(2);
    }

    [Test]
    public async Task CreateAsync_WithCancelledToken_ThrowsOperationCanceledException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        // Act
        async Task Act() => await builder.CreateAsync(cts.Token);

        // Assert
        _ = await Assert.ThrowsAsync<OperationCanceledException>(Act);
    }

    [Test]
    public async Task CreateAsync_WhenAlreadyInitialized_ReturnsEarlyWithoutCreatingDirectory(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);
        builder._isInitialized = true;

        // Act
        await builder.CreateAsync(cancellationToken);

        // Assert - the directory was never created because CreateAsync returned early.
        _ = await Assert.That(Directory.Exists(directory.FullPath)).IsFalse();
    }

    [Test]
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of directory is transferred to builder and disposed via builder.DisposeAsync."
    )]
    public async Task DisposeAsync_DisposesDirectory(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken);
        var builder = new TestPackageBuilder(directory);

        // Act
        await builder.DisposeAsync();

        // Assert
        _ = await Assert.That(Directory.Exists(directory.FullPath)).IsFalse();
    }

    [Test]
    public async Task CreateAsync_WhenPackFails_ThrowsWithMaskedToolOutput(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        const string variableName = "NEP_SYNTHETIC_TOKEN_374";
        await using var project = new TemporaryDirectoryBuilder();
        await project.CreateAsync(cancellationToken);
        var projectPath = project.GetFilePath("broken.proj");
        // Fails without an SDK or a restore, so `dotnet pack` needs no network.
        await File.WriteAllTextAsync(
            projectPath,
            $"""
            <Project>
              <Target Name="Restore" />
              <Target Name="Pack">
                <Error Text="synthetic-failure $({variableName}) $(SyntheticApiKey)" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        await File.WriteAllTextAsync(
            project.GetFilePath("Directory.Build.rsp"),
            "-p:SyntheticApiKey=synthetic-rsp-value",
            cancellationToken
        );
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);
        builder.SetPackagePaths([projectPath]);
        Environment.SetEnvironmentVariable(variableName, "synthetic-env-value");

        try
        {
            // Act
            async Task Act() => await builder.CreateAsync(cancellationToken);

            // Assert
            var exception = await Assert.ThrowsAsync<CommandExecutionException>(Act);
            using (Assert.Multiple())
            {
                _ = await Assert.That(exception!.ExitCode).IsNotEqualTo(0);
                _ = await Assert.That(exception.Message).Contains("synthetic-failure *** ***");
                _ = await Assert.That(exception.Message).DoesNotContain("synthetic-env-value");
                _ = await Assert.That(exception.Message).DoesNotContain("synthetic-rsp-value");
                _ = await Assert.That(builder._isInitialized).IsFalse();
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(variableName, null);
        }
    }

    [Test]
    public async Task CreateAsync_WithPathsAddedAfterFirstCall_PacksOnlyTheNewPaths(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var projects = new TemporaryDirectoryBuilder();
        await projects.CreateAsync(cancellationToken);
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new TestPackageBuilder(directory);

        builder.SetPackagePaths([await CreateMarkerProjectAsync(projects, "first", cancellationToken)]);
        await builder.CreateAsync(cancellationToken);
        builder.SetPackagePaths([await CreateMarkerProjectAsync(projects, "second", cancellationToken)]);
        await builder.CreateAsync(cancellationToken);

        var packed = await File.ReadAllLinesAsync(directory.GetFilePath("packed.log"), cancellationToken);
        _ = await Assert.That(string.Join(',', packed)).IsEqualTo("first,second");
    }

    // Each `dotnet pack` appends the name to a log. Needs no SDK, restore or network.
    private static async Task<string> CreateMarkerProjectAsync(
        TemporaryDirectoryBuilder directory,
        string name,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = directory.GetFilePath($"{name}.proj");
        await File.WriteAllTextAsync(
            path,
            $"""
            <Project>
              <Target Name="Restore" />
              <Target Name="Pack">
                <WriteLinesToFile File="$(PackageOutputPath)/packed.log" Lines="{name}" />
              </Target>
            </Project>
            """,
            cancellationToken
        );

        return path;
    }

    [Test]
    [NotInParallel]
    public async Task CreateAsync_WithoutFactory_PacksInProjectDirectoryWithFactoryDefaults(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var projects = new TemporaryDirectoryBuilder();
        await projects.CreateAsync(cancellationToken);
        var projectPath = await CreateEnvironmentProjectAsync(projects, fails: false, cancellationToken);
        await using var builder = ProjectFactory.CreateTestPackageBuilder();
        // A relative path must still be found, although `dotnet pack` runs in another directory.
        builder.SetPackagePaths([Path.GetRelativePath(Environment.CurrentDirectory, projectPath)]);
        var previous = Environment.GetEnvironmentVariable("CI");
        Environment.SetEnvironmentVariable("CI", "synthetic-ci");

        try
        {
            await builder.CreateAsync(cancellationToken);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CI", previous);
        }

        var lines = await File.ReadAllLinesAsync(projects.GetFilePath("pack.log"), cancellationToken);
        using (Assert.Multiple())
        {
            _ = await Assert.That(lines).Contains("nologo=true");
            _ = await Assert.That(lines).Contains("telemetry=true");
            _ = await Assert.That(lines).Contains("firsttime=true");
            _ = await Assert.That(lines).Contains("ci=");
            // The temporary directory can be a link, so only the name is compared.
            _ = await Assert
                .That(lines.Single(x => x.StartsWith("cwd=", StringComparison.Ordinal)))
                .EndsWith(Path.GetFileName(projects.FullPath));
        }
    }

    [Test]
    public async Task BuildAsync_WhenPackFails_UsesFactoryVariablesAndMasksThem(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var projects = new TemporaryDirectoryBuilder();
        await projects.CreateAsync(cancellationToken);
        var projectPath = await CreateEnvironmentProjectAsync(projects, fails: true, cancellationToken);
        await using var builder = ProjectFactory.CreateTestPackageBuilder();
        await using var factory = ProjectFactory.Create(builder);
        _ = factory
            .AddEnvironmentVariable("SYNTHETIC_375", "synthetic-secret-375")
            .AddEnvironmentVariable("DOTNET_NOLOGO", "synthetic-nologo")
            // Another casing must not replace the folder of the builder.
            .AddEnvironmentVariable("nuget_packages", "synthetic-packages")
            .AddEnvironmentVariable("RestoreAdditionalProjectSources", "synthetic-source")
            .AddCSharpProject(x => x.AddProjectReference(projectPath));

        async Task Act() => _ = await factory.BuildAsync(cancellationToken: cancellationToken);

        var exception = await Assert.ThrowsAsync<CommandExecutionException>(Act);
        var lines = await File.ReadAllLinesAsync(projects.GetFilePath("pack.log"), cancellationToken);
        var packagesDirectory = ((TestPackageBuilder)builder).PackagesDirectoryPath;
        using (Assert.Multiple())
        {
            _ = await Assert.That(lines).Contains("value=synthetic-secret-375");
            _ = await Assert.That(lines).Contains("nologo=synthetic-nologo");
            _ = await Assert.That(lines).Contains($"packages={packagesDirectory}");
            _ = await Assert.That(lines).Contains($"sources=synthetic-source;{builder.FullPath}");
            _ = await Assert.That(exception!.Message).Contains("synthetic-failure ***");
            _ = await Assert.That(exception.Message).DoesNotContain("synthetic-secret-375");
            // Loggers can destructure the exception, including the command.
            _ = await Assert.That(exception.Command.EnvironmentVariables.Values).DoesNotContain("synthetic-secret-375");
        }
    }

    // `dotnet pack` writes what it sees to a log. Needs no SDK, restore or network.
    private static async Task<string> CreateEnvironmentProjectAsync(
        TemporaryDirectoryBuilder directory,
        bool fails,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = directory.GetFilePath("environment.proj");
        var error = fails ? """<Error Text="synthetic-failure $(SYNTHETIC_375)" />""" : string.Empty;
        await File.WriteAllTextAsync(
            path,
            $"""
            <Project>
              <Target Name="Restore" />
              <Target Name="Pack">
                <ItemGroup>
                  <Line Include="cwd=$(MSBuildStartupDirectory)" />
                  <Line Include="nologo=$(DOTNET_NOLOGO)" />
                  <Line Include="telemetry=$(DOTNET_CLI_TELEMETRY_OPTOUT)" />
                  <Line Include="firsttime=$(DOTNET_SKIP_FIRST_TIME_EXPERIENCE)" />
                  <Line Include="ci=$(CI)" />
                  <Line Include="value=$(SYNTHETIC_375)" />
                  <Line Include="packages=$(NUGET_PACKAGES)" />
                  <Line Include="sources=$([MSBuild]::Escape('$(RestoreAdditionalProjectSources)'))" />
                </ItemGroup>
                <WriteLinesToFile File="$(MSBuildProjectDirectory)/pack.log" Lines="@(Line)" />
                {error}
              </Target>
            </Project>
            """,
            cancellationToken
        );

        return path;
    }

    [Test]
    public async Task CreateAsync_AfterDispose_ThrowsAndCreatesNoDirectory(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var builder = new TestPackageBuilder(directory: null);
        await builder.DisposeAsync();
        builder.SetPackagePaths([typeof(TestPackageBuilderTests).Assembly.Location]);

        _ = await Assert.ThrowsAsync<ObjectDisposedException>(async () => await builder.CreateAsync(cancellationToken));
        using (Assert.Multiple())
        {
            _ = await Assert.That(Directory.Exists(builder.FullPath)).IsFalse();
            _ = await Assert.That(builder.PackagesDirectoryPath).IsNull();
        }
    }
}
