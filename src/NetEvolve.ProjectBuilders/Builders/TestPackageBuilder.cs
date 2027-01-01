namespace NetEvolve.ProjectBuilders.Builders;

using System.Text;
using CliWrap;
using CliWrap.Exceptions;
using NetEvolve.Arguments;
using NetEvolve.ProjectBuilders.Abstractions;

/// <summary>
/// Builds NuGet packages from project specifications for testing purposes.
/// </summary>
/// <remarks>
/// <para>
/// This internal class implements <see cref="ITestPackageBuilder"/> to create NuGet packages
/// from referenced project files. It uses <c>dotnet pack</c> to package referenced projects as
/// test packages with a fixed version (999.999.999).
/// </para>
/// <para>
/// The class features:
/// <list type="bullet">
/// <item><description>Thread-safe package creation with semaphore-based locking</description></item>
/// <item><description>Deduplication of package paths to avoid redundant processing</description></item>
/// <item><description>Packs in the order in which the paths are added, so dependencies must be added first</description></item>
/// <item><description>Restores with an own NuGet packages folder, which is deleted on dispose</description></item>
/// <item><description>Each call of <c>CreateAsync</c> packs only the paths which are not packed yet</description></item>
/// </list>
/// </para>
/// </remarks>
/// <seealso cref="ITestPackageBuilder"/>
/// <inheritdoc cref="ITestPackageBuilder" />
internal sealed class TestPackageBuilder : ITestPackageBuilder
{
    private readonly ISubdirectoryBuilder _directoy;
    private readonly bool _ownsDirectory;
    internal bool _isInitialized;
    private volatile bool _disposed;
    private static readonly SemaphoreSlim Lock = new SemaphoreSlim(1, 1);

    // A list, because the packages are packed in the order of the paths.
    internal readonly List<string> _packagePaths = [];

    // Only accessed while holding Lock.
    private readonly HashSet<string> _packedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    // Only accessed while holding Lock, except by DisposeAsync.
    private TemporaryDirectoryBuilder? _packagesDirectory;

    internal string? PackagesDirectoryPath => _packagesDirectory?.FullPath;

    /// <inheritdoc cref="IObjectBuilder.FullPath"/>
    public string FullPath => _directoy.FullPath;

    /// <summary>
    /// Initializes a new instance of the <see cref="TestPackageBuilder"/> class.
    /// </summary>
    /// <param name="directory">
    /// The output directory where created NuGet packages will be stored, a new temporary directory if <see langword="null"/>.
    /// </param>
    /// <param name="ownsDirectory">
    /// Whether <paramref name="directory"/> is disposed together with this instance.
    /// </param>
    internal TestPackageBuilder(ISubdirectoryBuilder? directory, bool ownsDirectory = true)
    {
        _directoy = directory ?? new TemporaryDirectoryBuilder();
        _ownsDirectory = ownsDirectory;
    }

    /// <inheritdoc cref="IObjectBuilder.CreateAsync(CancellationToken)"/>
    /// <exception cref="ObjectDisposedException">The builder is disposed.</exception>
    /// <exception cref="CommandExecutionException">
    /// <c>dotnet pack</c> failed. The message contains its output, with sensitive values masked.
    /// </exception>
    public async ValueTask CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Without a factory the defaults of one apply. It does not own the directory and keeps it on dispose.
        var factory = new ProjectFactory(testPackageBuilder: null, _directoy, logger: null);
        await using (factory.ConfigureAwait(false))
        {
            await CreateAsync(factory, cancellationToken).ConfigureAwait(false);
        }
    }

    // Packs with the environment variables of the factory and masks its sensitive values.
    internal async ValueTask CreateAsync(ProjectFactory factory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await Lock.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // A new folder would never be deleted.
            ObjectDisposedException.ThrowIf(_disposed, this);

            // SetPackagePaths can be called by another user of this builder while it packs.
            string[] pendingPaths;
            lock (_packagePaths)
            {
                pendingPaths = _packagePaths.Where(x => !_packedPaths.Contains(x)).ToArray();
            }

            if (_isInitialized && pendingPaths.Length == 0)
            {
                return;
            }

            await _directoy.CreateAsync(cancellationToken).ConfigureAwait(false);

            // All test packages have the same version, so the machine-wide folder would keep outdated ones.
            // Only accessible for the current user, the packages can come from private feeds.
            _packagesDirectory ??= new TemporaryDirectoryBuilder(Directory.CreateTempSubdirectory("nuget-packages-"));

            foreach (var packagePath in pendingPaths.Where(File.Exists))
            {
                // nuget.exe pack does not support SDK-style projects (NU5049); dotnet pack does,
                // restoring and building the referenced project as part of packing it.
                // Absolute, because `dotnet pack` runs in the directory of the project.
                var projectPath = Path.GetFullPath(packagePath);
                string[] args =
                [
                    "pack",
                    projectPath,
                    "-c",
                    "Debug",
                    "-o",
                    Path.GetFullPath(_directoy.FullPath),
                    "-p:PackageVersion=999.999.999", // To prevent version conflicts during testing
                ];

                await PackAsync(factory, projectPath, args, cancellationToken).ConfigureAwait(false);
                _ = _packedPaths.Add(packagePath);
            }

            _isInitialized = true;
        }
        finally
        {
            _ = Lock.Release();
        }
    }

    private async Task PackAsync(
        ProjectFactory factory,
        string projectPath,
        string[] args,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The global.json of the packed project applies, as when it is packed in its repository.
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        var output = new StringBuilder();
        var error = new StringBuilder();
        var command = Cli.Wrap("dotnet")
            .WithArguments(args)
            .WithWorkingDirectory(projectDirectory)
            .WithEnvironmentVariables(env =>
            {
                var variables = new Dictionary<string, string?>(
                    factory.EnvironmentVariables,
                    StringComparer.OrdinalIgnoreCase
                );
                // The folder of the builder always wins. Removed first, a key with another casing would be kept.
                _ = variables.Remove(ProjectFactory.NuGetPackagesName);
                variables.Add(ProjectFactory.NuGetPackagesName, _packagesDirectory!.FullPath);
                // A package can depend on a package which is packed before.
                ProjectFactory.AddRestoreSource(variables, _directoy.FullPath);

                foreach (var (name, value) in variables)
                {
                    _ = env.Set(name, value);
                }
            })
            .WithStandardOutputPipe(PipeTarget.ToStringBuilder(output))
            .WithStandardErrorPipe(PipeTarget.ToStringBuilder(error))
            .WithValidation(CommandResultValidation.None);

        var result = await command.ExecuteAsync(cancellationToken).ConfigureAwait(false);

        if (result.ExitCode == 0)
        {
            return;
        }

        factory.AddSensitiveValues(args: null, projectDirectory, workingDirectory: projectDirectory);

        throw new CommandExecutionException(
            // The variables of the command can contain secrets, and loggers can destructure the exception.
            command.WithEnvironmentVariables(new Dictionary<string, string?>()),
            result.ExitCode,
            factory.MaskSensitiveValues(
                $"`dotnet pack` failed with exit code {result.ExitCode}.\nCommand: {command}\n{output}\n{error}"
            )
        );
    }

    public void SetPackagePaths(string[] packagePaths)
    {
        ArgumentNullException.ThrowIfNull(packagePaths);

        lock (_packagePaths)
        {
            foreach (var packagePath in packagePaths.Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                if (!_packagePaths.Contains(packagePath, StringComparer.OrdinalIgnoreCase))
                {
                    _packagePaths.Add(packagePath);
                }
            }
        }
    }

    /// <inheritdoc cref="IAsyncDisposable.DisposeAsync"/>
    public async ValueTask DisposeAsync()
    {
        _disposed = true;

        if (_packagesDirectory is not null)
        {
            await _packagesDirectory.DisposeAsync().ConfigureAwait(false);
        }

        if (_ownsDirectory)
        {
            await _directoy.DisposeAsync().ConfigureAwait(false);
        }
    }
}
