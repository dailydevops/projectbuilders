namespace NetEvolve.ProjectBuilders;

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CliWrap;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetEvolve.Arguments;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;
using NetEvolve.ProjectBuilders.Models.Output;

/// <summary>
/// Provides fluent API to create, configure, and build .NET projects for testing purposes.
/// </summary>
/// <remarks>
/// <para>
/// This class is the primary entry point for the ProjectBuilders library. It implements the
/// fluent API pattern to allow convenient creation of test projects with various configurations,
/// such as C#, VB.NET, and global.json files.
/// </para>
/// <para>
/// The factory manages the complete lifecycle of test project creation, including:
/// <list type="bullet">
/// <item><description>Creating temporary directories for isolated testing</description></item>
/// <item><description>Building project files with custom properties and item groups</description></item>
/// <item><description>Executing dotnet build and restore commands</description></item>
/// <item><description>Capturing and analyzing SARIF diagnostic output</description></item>
/// <item><description>Managing environment variables for build execution</description></item>
/// </list>
/// </para>
/// <para>
/// Usage example:
/// <code>
/// using var factory = ProjectFactory.Create();
/// factory
///     .AddCSharpProject(pb => pb.WithDefaults())
///     .AddGlobalJson(configure: gb => gb.WithDefaults());
/// var result = await factory.BuildAsync();
/// </code>
/// </para>
/// </remarks>
/// <seealso cref="IProjectFactory"/>
/// <inheritdoc cref="IProjectFactory" />
public sealed partial class ProjectFactory : IProjectFactory
{
    /* language=regex */
    private const string RulesFilterPattern = @"(NU|NEP)\d{4}";

    // PAT only counts as a separate segment, otherwise PATH would be masked.
    private static readonly Regex SensitiveName = new(
        "TOKEN|SECRET|PASSWORD|KEY|CREDENTIAL|CONNECTIONSTRING|(?<![A-Z0-9])PAT(?![A-Z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    private static readonly Regex PropertySwitch = new(
        "^(--?|/)(p|property|rp|restoreProperty)[:=]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    // The value follows as the next argument. dotnet accepts this only with exactly this casing.
    private static readonly Regex SeparatedPropertySwitch = new(
        "^(--?|/)(p|property|rp|restoreProperty):?$",
        RegexOptions.CultureInvariant
    );

    // Splits like MSBuild at ',' and ';' outside of quotes, `\"` is no quote. An unpaired quote is captured as "open".
    private static readonly Regex PropertyPair = new(
        @"(\\\\|\\""|""(?>\\\\|\\""|[^""])*""|(?<open>"")|[^;,""])+",
        RegexOptions.CultureInvariant
    );

    // A quote with its leading backslashes, MSBuild halves them and keeps the quote only if their number is odd.
    private static readonly Regex Quote = new(@"\\*""", RegexOptions.CultureInvariant);

    // MSBuild splits a line of its response files at whitespace outside of quotes.
    private static readonly Regex ResponseFileArgument = new("(\"[^\"]*\"?|[^\\s\"])+", RegexOptions.CultureInvariant);

    private static readonly Regex ResponseFileVariable = new("%([^%]+)%", RegexOptions.CultureInvariant);

    private const string RestoreSourcesName = "RestoreAdditionalProjectSources";
    internal const string NuGetPackagesName = "NUGET_PACKAGES";

    private readonly ILogger<ProjectFactory> _logger;
    private readonly ITestPackageBuilder? _testPackageBuilder;
    private readonly ISubdirectoryBuilder _tempDirectory;
    private readonly bool _ownsDirectory;

    // Only used with a test package builder, never inside the factory directory, which can outlive the factory.
    private TemporaryDirectoryBuilder? _packagesDirectory;
    private bool _disposedValue;
    internal readonly List<string> _output;

    // Built-in values that are not sensitive and therefore stay readable in the output.
    private static readonly Dictionary<string, string> NonSensitiveDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        { "DOTNET_CLI_TELEMETRY_OPTOUT", "true" },
        { "DOTNET_NOLOGO", "true" },
        { "DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "true" },
    };

    // Never cleared, because the output can still contain a value which was overwritten since.
    private readonly HashSet<string> _sensitiveValues = new(StringComparer.Ordinal);

    internal Dictionary<string, string?> EnvironmentVariables { get; init; }
    internal HashSet<IObjectBuilder> ObjectBuilders { get; init; }

    /// <summary>
    /// Gets the directory builder for the temporary directory used by this factory.
    /// </summary>
    /// <remarks>
    /// This directory serves as the root for all project files, subdirectories, and outputs
    /// created during the test project building process.
    /// </remarks>
    /// <inheritdoc cref="IProjectFactory.DirectoryBuilder" />
    public ISubdirectoryBuilder DirectoryBuilder => _tempDirectory;

    private static readonly string[] Severities = ["error", "warning"];
    private static readonly string[] NewLineSeparator = ["\r\n", "\r", "\n"];

    internal ProjectFactory(
        ITestPackageBuilder? testPackageBuilder,
        ISubdirectoryBuilder? directory,
        ILogger<ProjectFactory>? logger
    )
    {
        _logger = logger ?? NullLogger<ProjectFactory>.Instance;
        _testPackageBuilder = testPackageBuilder;
        _tempDirectory = directory ?? new TemporaryDirectoryBuilder();
        _ownsDirectory = directory is null;
        _output = [];

        EnvironmentVariables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            { "CI", null },
            { "GITHUB_ACTIONS", null },
        };
        foreach (var (name, value) in NonSensitiveDefaults)
        {
            EnvironmentVariables.Add(name, value);
        }

        ObjectBuilders = [];
    }

    /// <summary>
    /// Creates a new instance of <see cref="IProjectFactory"/>. Use the fluent API to build a project.
    /// </summary>
    /// <param name="testPackageBuilder">
    /// The test package builder to use. If its <see cref="IObjectBuilder.FullPath"/> is an existing directory, it is
    /// added as an additional restore source.
    /// <para>
    /// With a test package builder, restore and build use an own NuGet packages folder (<c>NUGET_PACKAGES</c>) per
    /// factory, which replaces an inherited value and is deleted when the factory is disposed. Without it, NuGet
    /// would keep an earlier package with the same ID and version. Every factory therefore restores all packages of
    /// the project again, which costs time, downloads and disk space in the temporary directory. To use another
    /// folder, set <c>NUGET_PACKAGES</c> with <see cref="IProjectFactory.AddEnvironmentVariable"/>. Such a folder
    /// can bring outdated test packages back.
    /// </para>
    /// </param>
    /// <param name="directory">
    /// The directory builder to use. A provided directory stays owned by the caller and is not disposed by the
    /// factory. If not provided, the factory creates a temporary directory and deletes it when it is disposed.
    /// </param>
    /// <param name="logger">
    /// The logger to use. If not provided, a <see cref="NullLogger{T}"/> will be used.
    /// </param>
    /// <returns>
    /// A new instance of <see cref="IProjectFactory"/>.
    /// </returns>
    public static IProjectFactory Create(
        ITestPackageBuilder? testPackageBuilder = null,
        ISubdirectoryBuilder? directory = null,
        ILogger<ProjectFactory>? logger = null
    ) => new ProjectFactory(testPackageBuilder, directory, logger);

    /// <summary>
    /// Creates the built-in <see cref="ITestPackageBuilder"/>, which packs projects with <c>dotnet pack</c> as
    /// packages with the version <c>999.999.999</c>.
    /// </summary>
    /// <param name="directory">
    /// The output directory of the packages. A provided directory stays owned by the caller and is not disposed by
    /// the builder. If not provided, the builder creates a temporary directory and deletes it when it is disposed.
    /// </param>
    /// <returns>
    /// A new instance of <see cref="ITestPackageBuilder"/>. The caller owns and disposes it, also if it is passed to
    /// <see cref="Create"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    /// A factory with this builder packs the projects added as project references before it builds. Other projects
    /// can be packed with <see cref="ITestPackageBuilder.SetPackagePaths"/> and
    /// <see cref="IObjectBuilder.CreateAsync"/>.
    /// </para>
    /// <para>
    /// The projects are packed in the order in which their paths are added. A project which depends on another one
    /// through a package reference must therefore be added after it. <c>dotnet pack</c> also restores from the
    /// output directory and uses an own NuGet packages folder (<c>NUGET_PACKAGES</c>) per builder, which replaces an
    /// inherited value and is deleted when the builder is disposed. Every builder therefore restores all packages
    /// again, which costs time, downloads and disk space in the temporary directory. The restore of a packed project
    /// refers to this folder, restore it again before building it with <c>--no-restore</c>.
    /// </para>
    /// <para>
    /// <c>dotnet pack</c> runs in the directory of the packed project, so its <c>global.json</c> applies, with the
    /// same default environment variables as the build of a factory. A factory also passes the variables of
    /// <see cref="IProjectFactory.AddEnvironmentVariable"/> and masks their values in the failure message. The own
    /// <c>NUGET_PACKAGES</c> folder wins over them, and the output directory is appended to
    /// <c>RestoreAdditionalProjectSources</c>. A packed path is not packed again, so variables of a later factory,
    /// or of the first one after <see cref="IObjectBuilder.CreateAsync"/> was called directly, do not affect it.
    /// A custom or wrapping <see cref="ITestPackageBuilder"/> does not receive the variables.
    /// </para>
    /// <para>
    /// The factory adds the output directory as a restore source, in addition to the sources of <c>nuget.config</c>
    /// files and of the <c>RestoreAdditionalProjectSources</c> environment variable. If <c>nuget.config</c> uses
    /// package source mapping, NuGet ignores this source unless a mapping names it.
    /// </para>
    /// <para>
    /// Because the version is always the same, the factory also uses an own NuGet packages folder, see the
    /// <c>testPackageBuilder</c> parameter of <see cref="Create"/>.
    /// </para>
    /// </remarks>
    public static ITestPackageBuilder CreateTestPackageBuilder(ISubdirectoryBuilder? directory = null) =>
        new TestPackageBuilder(directory, ownsDirectory: directory is null);

    /// <inheritdoc cref="IProjectFactory.AddEnvironmentVariable"/>
    public IProjectFactory AddEnvironmentVariable(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        if (!EnvironmentVariables.TryAdd(name, value))
        {
            EnvironmentVariables[name] = value;
        }

        if (!NonSensitiveDefaults.TryGetValue(name, out var defaultValue) || value != defaultValue)
        {
            AddSensitiveValue(value);
        }

        return this;
    }

    // Values which reach the dotnet commands without AddEnvironmentVariable, recognized by their name.
    // The directories default to the factory directory, `dotnet pack` runs in the one of the packed project.
    internal void AddSensitiveValues(string[]? args, string? projectDirectory = null, string? workingDirectory = null)
    {
        projectDirectory ??= _tempDirectory.FullPath;
        workingDirectory ??= _tempDirectory.FullPath;

        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
        {
            if (SensitiveName.IsMatch((string)variable.Key))
            {
                AddSensitiveValue((string)variable.Value!);
            }
        }

        var automaticArguments = ExpandResponseFiles(
            AutomaticResponseFiles(projectDirectory).Select(path => "@" + path),
            new HashSet<string>(StringComparer.Ordinal),
            workingDirectory,
            ReadMSBuildArguments
        );
        var explicitArguments = ExpandResponseFiles(
            args ?? [],
            new HashSet<string>(StringComparer.Ordinal),
            workingDirectory,
            ReadCliArguments
        );

        var isValue = false;
        foreach (var arg in automaticArguments.Concat(explicitArguments))
        {
            if (isValue)
            {
                AddSensitiveProperties(arg);
                isValue = false;
            }
            else if (SeparatedPropertySwitch.IsMatch(arg))
            {
                isValue = true;
            }
            else if (PropertySwitch.Match(arg) is { Success: true } propertySwitch)
            {
                AddSensitiveProperties(arg.Substring(propertySwitch.Length));
            }
        }
    }

    // The files dotnet reads without being asked to: MSBuild.rsp of the project directory and the nearest
    // Directory.Build.rsp. MSBuild.rsp in the .NET SDK directory is not evaluated, finding that directory
    // would start additional dotnet processes on every build.
    private static IEnumerable<string> AutomaticResponseFiles(string projectDirectory)
    {
        yield return Path.Combine(projectDirectory, "MSBuild.rsp");

        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "Directory.Build.rsp");
            if (File.Exists(path))
            {
                yield return path;
                yield break;
            }
        }
    }

    // Reads `@file` arguments like dotnet does, also in nested files the path is relative to the working directory.
    private static IEnumerable<string> ExpandResponseFiles(
        IEnumerable<string> args,
        HashSet<string> openFiles,
        string workingDirectory,
        Func<string, string[], IEnumerable<string>> readArguments
    )
    {
        foreach (var arg in args)
        {
            var path =
                arg.Length > 1 && arg[0] == '@'
                    ? Path.GetFullPath(Path.Combine(workingDirectory, arg.Substring(1).Trim('"')))
                    : null;

            if (path is null || !File.Exists(path))
            {
                yield return arg;
                continue;
            }

            // A file which references itself would recurse forever.
            if (!openFiles.Add(path))
            {
                continue;
            }

            string[] lines;
            try
            {
                lines = File.ReadAllLines(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Masking must not fail the build, dotnet reports the file itself if it needs it.
                lines = [];
            }

            foreach (
                var argument in ExpandResponseFiles(
                    readArguments(path, lines),
                    openFiles,
                    workingDirectory,
                    readArguments
                )
            )
            {
                yield return argument;
            }

            _ = openFiles.Remove(path);
        }
    }

    // Response files passed to the dotnet command: one argument per line.
    private static IEnumerable<string> ReadCliArguments(string path, string[] lines) =>
        lines
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && line[0] != '#')
            .Select(line => line.Length > 1 && line[0] == '"' && line[^1] == '"' ? line[1..^1] : line);

    // Automatic response files are read by MSBuild: several arguments per line and `%variable%` expansion.
    private IEnumerable<string> ReadMSBuildArguments(string path, string[] lines)
    {
        var directory = Path.GetDirectoryName(path) + Path.DirectorySeparatorChar;

        foreach (var line in lines.Select(line => line.Trim()).Where(line => line.Length > 0 && line[0] != '#'))
        {
            var expanded = ResponseFileVariable.Replace(line, match =>
                ExpandVariable(match.Groups[1].Value, directory) ?? match.Value
            );

            foreach (Match match in ResponseFileArgument.Matches(expanded))
            {
                var argument = match.Value;
                yield return argument.Length > 1 && argument[0] == '"' && argument[^1] == '"'
                    ? argument[1..^1]
                    : argument;
            }
        }
    }

    private string? ExpandVariable(string name, string responseFileDirectory)
    {
        if (name.Equals("MSBuildThisFileDirectory", StringComparison.OrdinalIgnoreCase))
        {
            return responseFileDirectory;
        }

        return EnvironmentVariables.TryGetValue(name, out var value) ? value : Environment.GetEnvironmentVariable(name);
    }

    private void AddSensitiveProperties(string properties)
    {
        // A part without a property name belongs to the value of the property before it.
        var isSensitive = false;
        // After an unpaired quote MSBuild does not split at ',', so the following parts can belong to the value.
        var isOpenQuote = false;
        foreach (Match pair in PropertyPair.Matches(properties))
        {
            var separator = pair.Value.IndexOf('=', StringComparison.Ordinal);
            if (separator > 0 && !isOpenQuote)
            {
                // MSBuild removes quotes from the property name, e.g. `ApiK"ey"` sets ApiKey.
                var name = pair.Value.Substring(0, separator).Replace("\"", "", StringComparison.Ordinal);
                isSensitive = SensitiveName.IsMatch(name);
            }

            if (!isSensitive)
            {
                continue;
            }

            isOpenQuote |= pair.Groups["open"].Success;

            var value = pair.Value.Substring(separator + 1);
            // MSBuild rejects some values with `""` and prints only a part of them.
            Array.ForEach(value.Split("\"\""), AddPropertyValue);
            AddPropertyValue(value);
            // Also the rest as written, the value can be meant to contain separators.
            AddPropertyValue(properties.Substring(pair.Index + separator + 1));
        }
    }

    // MSBuild removes quotes and decodes escaped characters, e.g. %3B, before it prints a value.
    private void AddPropertyValue(string value)
    {
        value = value.Trim();
        var unquoted = Quote.Replace(value, quote =>
            new string('\\', (quote.Length - 1) / 2) + (quote.Length % 2 == 0 ? "\"" : "")
        );

        foreach (var candidate in new[] { value.Trim('"'), unquoted })
        {
            AddSensitiveValue(candidate);
            AddSensitiveValue(Uri.UnescapeDataString(candidate));
        }
    }

    // The output is processed line by line, so each line of a multi-line value is masked on its own.
    private void AddSensitiveValue(string value) =>
        _sensitiveValues.UnionWith(
            value.Split(NewLineSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        );

    /// <inheritdoc cref="IProjectFactory.AddEnvironmentVariables"/>
    public IProjectFactory AddEnvironmentVariables(params KeyValuePair<string, string?>[] variables)
    {
        ArgumentNullException.ThrowIfNull(variables);

        foreach (var variable in variables)
        {
            _ = AddEnvironmentVariable(variable.Key, variable.Value);
        }

        return this;
    }

    /// <inheritdoc cref="IProjectFactory.AddFileBuilder{TInterface, TImplementation}(TImplementation)"/>
    public TInterface AddFileBuilder<TInterface, TImplementation>(TImplementation builder)
        where TInterface : IFileBuilder
        where TImplementation : class, TInterface
    {
        ArgumentNullException.ThrowIfNull(builder);

        if (ObjectBuilders.Contains(builder))
        {
            throw new ArgumentException("`builder` already registered.", nameof(builder));
        }

        // Both write into the factory directory, and `dotnet restore` accepts only one project file there.
        if (builder is ProjectBuilder && ObjectBuilders.OfType<ProjectBuilder>().Any())
        {
            throw new ArgumentException("A factory supports only one project.", nameof(builder));
        }

        if (builder is GlobalJsonBuilder && ObjectBuilders.OfType<GlobalJsonBuilder>().Any())
        {
            throw new ArgumentException("A factory supports only one global.json.", nameof(builder));
        }

        _ = ObjectBuilders.Add(builder);

        return builder;
    }

    /// <inheritdoc cref="IProjectFactory.BuildAsync"/>
    public async ValueTask<OutputFile> BuildAsync(string[]? args = null, CancellationToken cancellationToken = default)
    {
        if (ObjectBuilders.Count == 0)
        {
            throw new ArgumentException("No file builders were added.");
        }

        if (!ObjectBuilders.OfType<ProjectBuilder>().Any())
        {
            throw new ArgumentException("No project builder were added.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // The result must only be enriched with the output of this build.
        _output.Clear();

        // Create temporary directory for testing
        await _tempDirectory.CreateAsync(cancellationToken).ConfigureAwait(false);

        // A build which fails before compiling writes no SARIF file, so an earlier one must not remain.
        var sarifFileNames = ObjectBuilders.OfType<ProjectBuilder>().Single().ErrorLogFileNames;
        Array.ForEach(GetSarifPaths(sarifFileNames), File.Delete);

        await PrepareNuGetPackagesAsync(cancellationToken).ConfigureAwait(false);

        await Parallel
            .ForEachAsync(ObjectBuilders, cancellationToken, async (file, token) =>
                await file.CreateAsync(token).ConfigureAwait(false)
            )
            .ConfigureAwait(false);

        // After the file builders, because they can create response files.
        AddSensitiveValues(args);

        var result = await ExecuteDotNetCommandAsync([Constants.CommandRestore, "-v", "quiet"], cancellationToken)
            .ConfigureAwait(false);

        LogProcessExitCode(Constants.CommandRestore, result.ExitCode);

        result = await ExecuteDotNetCommandAsync([Constants.CommandBuild, .. (args ?? [])], cancellationToken)
            .ConfigureAwait(false);

        LogProcessExitCode(Constants.CommandBuild, result.ExitCode);

        var sarif = await ReadSarifFilesAsync(GetSarifPaths(sarifFileNames), cancellationToken).ConfigureAwait(false);

        EnrichSarifResults(sarif);

        if (result.ExitCode != 0)
        {
            AddBuildFailureIfNoError(sarif, result.ExitCode);
        }

        if (!sarif.HasNoErrorsOrWarnings() && _logger.IsEnabled(LogLevel.Information))
        {
#pragma warning disable CA1873 // Avoid potentially expensive logging
            LogSarifResult(MaskSensitiveValues(string.Join('\n', sarif.Results.Select(x => x.ToString()))));
#pragma warning restore CA1873 // Avoid potentially expensive logging
        }

        return sarif;
    }

    // The existing SARIF files: first the expected ones, then those of target frameworks set outside of the project
    // builder, ordered by name.
    private string[] GetSarifPaths(string[] expectedFileNames)
    {
        var others = Directory
            .GetFiles(_tempDirectory.FullPath, $"{Constants.TargetFrameworkOutputFilePrefix}*.sarif")
            .Select(path => _tempDirectory.GetFilePath(Path.GetFileName(path)))
            .Order(StringComparer.Ordinal);

        return [.. expectedFileNames.Select(_tempDirectory.GetFilePath).Where(File.Exists).Union(others)];
    }

    // Keeps one run per file, in the order of the paths.
    private static async Task<OutputFile> ReadSarifFilesAsync(string[] paths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var runs = new List<OutputRun>();

        foreach (var path in paths)
        {
            var file = JsonSerializer.Deserialize<OutputFile>(
                await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false)
            )!;
            runs.AddRange(file.Runs);
        }

        return new OutputFile { Runs = runs };
    }

    // Failures without a known diagnostic code, e.g. a missing SDK, must not look like a successful build.
    // Reads Runs instead of Results, because Results is cached on first access.
    private void AddBuildFailureIfNoError(OutputFile sarif, int exitCode)
    {
        if (sarif.Runs.Exists(run => run.Results?.Exists(x => x.Level == "error") == true))
        {
            return;
        }

        var message =
            $"`dotnet {Constants.CommandBuild}` failed with exit code {exitCode} without reporting an error."
            + $"\n{MaskSensitiveValues(string.Join('\n', _output))}";

        sarif.Runs.Add(
            new OutputRun
            {
                Results =
                [
                    new OutputRunResult
                    {
                        Level = "error",
                        Message = new() { Text = message },
                    },
                ],
            }
        );
    }

    private async Task PrepareNuGetPackagesAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_testPackageBuilder is null)
        {
            return;
        }

        var lookupPaths = ObjectBuilders
            .OfType<ProjectBuilder>()
            .SelectMany(x => x.ItemGroup.Items)
            .OfType<IReference>()
            .SelectMany(x => x.LookUpPaths)
            .Distinct()
            .ToArray();

        if (lookupPaths.Length > 0)
        {
            _testPackageBuilder.SetPackagePaths(lookupPaths);

            // Prepare nuget packages for testings
            // Only the built-in builder takes the environment variables, the public interface has no place for them.
            var creation = _testPackageBuilder is TestPackageBuilder builtIn
                ? builtIn.CreateAsync(this, cancellationToken)
                : _testPackageBuilder.CreateAsync(cancellationToken);
            await creation.ConfigureAwait(false);
        }
    }

    // With a test package builder, uses an own packages folder and adds the output directory of the test packages.
    // The packages folder is needed, because all test packages have the same version and NuGet would not replace them.
    // The output directory is added as a restore source, in addition to the configured ones.
    // A property would replace the sources of the environment variable, so the environment variable is extended.
    internal Dictionary<string, string?> DotNetEnvironmentVariables()
    {
        var variables = new Dictionary<string, string?>(EnvironmentVariables, StringComparer.OrdinalIgnoreCase);

        if (_testPackageBuilder is not null && !variables.ContainsKey(NuGetPackagesName))
        {
            // Only accessible for the current user, the packages can come from private feeds.
            _packagesDirectory ??= new TemporaryDirectoryBuilder(Directory.CreateTempSubdirectory("nuget-packages-"));
            variables.Add(NuGetPackagesName, _packagesDirectory.FullPath);
        }

        var packageDirectory = _testPackageBuilder?.FullPath;

        // A restore fails on a source which does not exist.
        if (!Directory.Exists(packageDirectory))
        {
            return variables;
        }

        AddRestoreSource(variables, packageDirectory);

        return variables;
    }

    // Extends the sources of the given variables, else of the inherited ones.
    internal static void AddRestoreSource(Dictionary<string, string?> variables, string directory)
    {
        // Names of inherited variables are case-sensitive on Linux, MSBuild property names are not.
        var name = Environment
            .GetEnvironmentVariables()
            .Keys.Cast<string>()
            .FirstOrDefault(x => x.Equals(RestoreSourcesName, StringComparison.OrdinalIgnoreCase))
            ?? RestoreSourcesName;

        if (!variables.TryGetValue(name, out var sources))
        {
            sources = Environment.GetEnvironmentVariable(name);
        }

        variables[name] = string.IsNullOrWhiteSpace(sources) ? directory : $"{sources};{directory}";
    }

    private async Task<CommandResult> ExecuteDotNetCommandAsync(
        IEnumerable<string> args,
        CancellationToken cancellationToken
    ) =>
        await Cli.Wrap("dotnet")
            .WithWorkingDirectory(_tempDirectory.FullPath)
            .WithArguments(args)
            .WithEnvironmentVariables(env =>
            {
                var variables = DotNetEnvironmentVariables();
                if (variables.Count == 0)
                {
                    return;
                }

                LogEnvironmentVariables();

                foreach (var kvp in variables)
                {
                    LogEnvironmentVariable(kvp.Key);
                    _ = env.Set(kvp.Key, kvp.Value);
                }
            })
            .WithStandardOutputPipe(PipeTarget.ToDelegate(TrackStandardOutput))
            .WithStandardErrorPipe(PipeTarget.ToDelegate(TrackErrorOutput))
            .WithValidation(CommandResultValidation.None)
            .ExecuteAsync(cancellationToken);

    /// <summary>
    /// Regular expression pattern used to extract diagnostic rule IDs from build output.
    /// Matches patterns like "NU1234" or "NEP5678".
    /// </summary>
    /// <remarks>
    /// The pattern matches NuGet (NU) or NetEvolve.ProjectBuilders (NEP) diagnostic codes
    /// followed by a four-digit number. This is used to filter and enrich SARIF output
    /// with diagnostic information extracted from the dotnet build command output.
    /// </remarks>
#if NET8_0_OR_GREATER
    [GeneratedRegex(RulesFilterPattern, RegexOptions.Compiled)]
    public static partial Regex RulesFilter();
#else
    public static Regex RulesFilter() => RulesFilterField;

    private static readonly Regex RulesFilterField = new Regex(RulesFilterPattern, RegexOptions.Compiled);
#endif

    internal void EnrichSarifResults(OutputFile? sarif)
    {
        if (_output.Count == 0 || sarif is null)
        {
            return;
        }

        var outputLines = _output
            .SelectMany(x =>
                x.Split(NewLineSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            )
            .ToArray();
        var filteredResults = new List<OutputRunResult>();
        var knownRules = new HashSet<(string RuleId, string Level)>();

        foreach (var outputLine in outputLines)
        {
            var match = RulesFilter().Match(outputLine);
            if (!match.Success)
            {
                continue;
            }

            // Mask parts of the whole line, a sensitive value may span or contain the rule ID.
            var ruleId = MaskSensitiveValues(outputLine, match.Index, match.Index + match.Length);
            var previousColonIndex = outputLine.AsSpan(0, match.Index).LastIndexOf(':');
            var ruleLevel = outputLine.Substring(previousColonIndex + 1, match.Index - previousColonIndex - 1).Trim();

            var message = MaskSensitiveValues(
                outputLine,
                Math.Min(match.Index + match.Length + 1, outputLine.Length),
                outputLine.Length
            );

            // The severity must survive masking, any other text in front of the rule ID must not leak.
            if (ruleLevel is not ("error" or "warning"))
            {
                var prefix = MaskSensitiveValues(outputLine, 0, match.Index);
                var maskedLevel = prefix[(prefix.AsSpan().LastIndexOf(':') + 1)..].Trim();

                // A sensitive value behind the severity must not become part of the level.
                ruleLevel = TryGetSeverity(ruleLevel) ?? TryGetSeverity(maskedLevel) ?? maskedLevel;
            }

            // Compare the unmasked rule id, different rule ids can be masked to the same text.
            if (!knownRules.Add((match.Value, ruleLevel)))
            {
                continue;
            }

            filteredResults.Add(
                new OutputRunResult
                {
                    RuleId = ruleId,
                    Level = ruleLevel,
                    Message = new OutputRunResultMessage { Text = message },
                }
            );
        }

        sarif.Runs.Add(new OutputRun { Results = filteredResults });
    }

    // Returns "error" or "warning", if the text starts with that word.
    private static string? TryGetSeverity(string text)
    {
        foreach (var severity in Severities)
        {
            if (
                text.StartsWith(severity, StringComparison.Ordinal)
                && (text.Length == severity.Length || !char.IsLetter(text[severity.Length]))
            )
            {
                return severity;
            }
        }

        return null;
    }

    /// <inheritdoc cref="IAsyncDisposable.DisposeAsync"/>
    public ValueTask DisposeAsync() => DisposeAsync(disposing: true);

    private async ValueTask DisposeAsync(bool disposing)
    {
        if (!_disposedValue)
        {
            if (disposing)
            {
                await Parallel
                    .ForEachAsync(ObjectBuilders, async (file, _) => await file.DisposeAsync().ConfigureAwait(false))
                    .ConfigureAwait(false);

                if (_packagesDirectory is not null)
                {
                    await _packagesDirectory.DisposeAsync().ConfigureAwait(false);
                }

                if (_ownsDirectory)
                {
                    await _tempDirectory.DisposeAsync().ConfigureAwait(false);
                }
            }

            _disposedValue = true;
        }
    }

    private void TrackStandardOutput(string message)
    {
        var masked = MaskSensitiveValues(message);
        LogStandardOutput(masked);
        AppendOutput(message);
    }

    private void TrackErrorOutput(string message)
    {
        var masked = MaskSensitiveValues(message);
        LogErrorOutput(masked);
        AppendOutput(message);
    }

    internal string MaskSensitiveValues(string text) => MaskSensitiveValues(text, 0, text.Length);

    // Returns the masked part of the text between from and to.
    // All occurrences are located in the unmodified text, so overlapping values do not leave a remainder behind.
    private string MaskSensitiveValues(string text, int from, int to)
    {
        var ranges = new List<(int Start, int End)>();

        foreach (var value in _sensitiveValues)
        {
            for (
                var index = text.IndexOf(value, StringComparison.Ordinal);
                index >= 0;
                index = text.IndexOf(value, index + 1, StringComparison.Ordinal)
            )
            {
                if (index < to && index + value.Length > from)
                {
                    ranges.Add((Math.Max(index, from), Math.Min(index + value.Length, to)));
                }
            }
        }

        if (ranges.Count == 0)
        {
            return text[from..to];
        }

        ranges.Sort();

        var result = new StringBuilder();
        var (start, end) = ranges[0];
        var copied = from;

        foreach (var range in ranges)
        {
            if (range.Start < end)
            {
                end = Math.Max(end, range.End);
                continue;
            }

            _ = result.Append(text, copied, start - copied).Append("***");
            copied = end;
            (start, end) = range;
        }

        return result.Append(text, copied, start - copied).Append("***").Append(text, end, to - end).ToString();
    }

    // CliWrap invokes the stdout and stderr delegates concurrently.
    private void AppendOutput(string message)
    {
        lock (_output)
        {
            _output.Add(message);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "{Message}")]
    private partial void LogStandardOutput(string message);

    [LoggerMessage(EventId = 2, Level = LogLevel.Error, Message = "{Message}")]
    private partial void LogErrorOutput(string message);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Process `{Name}` exit code: {ExitCode}")]
    private partial void LogProcessExitCode(string name, int exitCode);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "Result:\n{result}")]
    private partial void LogSarifResult(string result);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Environment Variables:")]
    private partial void LogEnvironmentVariables();

    [LoggerMessage(EventId = 6, Level = LogLevel.Debug, Message = "  `{Key}`")]
    private partial void LogEnvironmentVariable(string key);
}
