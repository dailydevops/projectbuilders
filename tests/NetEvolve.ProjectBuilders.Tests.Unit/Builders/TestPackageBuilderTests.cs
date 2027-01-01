namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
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
