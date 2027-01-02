namespace NetEvolve.ProjectBuilders.Tests.Unit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NetEvolve.ProjectBuilders;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;
using NetEvolve.ProjectBuilders.Models.Output;

public class ProjectFactoryTests
{
    [Test]
    public async Task BuildAsync_NoFileBuilder_ThrowsArgumentException()
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await using var builder = ProjectFactory.Create();

            _ = await builder.BuildAsync();
        });

        using (Assert.Multiple())
        {
            _ = await Assert.That(ex).IsNotNull();
            _ = await Assert.That(ex.Message).IsNotNullOrWhiteSpace().And.EqualTo("No file builders were added.");
        }
    }

    [Test]
    public async Task BuildAsync_NoProjectBuilder_ThrowsArgumentException()
    {
        var ex = await Assert.ThrowsAsync<ArgumentException>(async () =>
        {
            await using var builder = ProjectFactory.Create();

            _ = await builder.AddGlobalJson("8.0.204").BuildAsync();
        });

        using (Assert.Multiple())
        {
            _ = await Assert.That(ex).IsNotNull();
            _ = await Assert.That(ex.Message).IsNotNullOrWhiteSpace().And.EqualTo("No project builder were added.");
        }
    }

    [Test]
    [Arguments("test.csproj")]
    [Arguments("global.json")]
    public async Task BuildAsync_FileSuppliedByCaller_IsNotOverwritten(
        string fileName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken);
        var path = directory.GetFilePath(fileName);
        await File.WriteAllTextAsync(path, "caller", cancellationToken);
        await using var factory = ProjectFactory.Create(directory: directory);
        _ = factory.AddCSharpProject().AddGlobalJson();

        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await factory.BuildAsync(cancellationToken: cancellationToken)
        );
        _ = await Assert.ThrowsAsync<ArgumentException>(async () =>
            await factory.BuildAsync(cancellationToken: cancellationToken)
        );

        _ = await Assert.That(await File.ReadAllTextAsync(path, cancellationToken)).IsEqualTo("caller");
    }

    [Test]
    public async Task CreateAsync_GeneratedFileReplacedByLink_DoesNotWriteThroughLink(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        Skip.When(OperatingSystem.IsWindows(), "Creating symbolic links requires elevated rights on Windows.");

        await using var directory = new TemporaryDirectoryBuilder();
        await using var outside = new TemporaryDirectoryBuilder();
        await outside.CreateAsync(cancellationToken);
        var target = outside.GetFilePath("caller.txt");
        await File.WriteAllTextAsync(target, "caller", cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        await builder.CreateAsync(cancellationToken);
        File.Delete(builder.FullPath);
        _ = File.CreateSymbolicLink(builder.FullPath, target);

        await builder.CreateAsync(cancellationToken);

        _ = await Assert.That(await File.ReadAllTextAsync(target, cancellationToken)).IsEqualTo("caller");
        _ = await Assert.That(new FileInfo(builder.FullPath).LinkTarget).IsNull();
    }

    [Test]
    public async Task AddEnvironmentVariable_WithNullName_ThrowsArgumentException()
    {
        await using var factory = ProjectFactory.Create();

        void Act() => factory.AddEnvironmentVariable(null!, "value");

        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddEnvironmentVariable_WithNullValue_ThrowsArgumentException()
    {
        await using var factory = ProjectFactory.Create();

        void Act() => factory.AddEnvironmentVariable("NAME", null);

        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddEnvironmentVariable_NewName_AddsVariable()
    {
        await using var factory = ProjectFactory.Create();

        _ = factory.AddEnvironmentVariable("MY_VAR", "1");

        _ = await Assert.That(((ProjectFactory)factory).EnvironmentVariables["MY_VAR"]).IsEqualTo("1");
    }

    [Test]
    public async Task AddEnvironmentVariable_ExistingName_OverwritesValue()
    {
        await using var factory = ProjectFactory.Create();

        _ = factory.AddEnvironmentVariable("MY_VAR", "1");
        _ = factory.AddEnvironmentVariable("MY_VAR", "2");

        _ = await Assert.That(((ProjectFactory)factory).EnvironmentVariables["MY_VAR"]).IsEqualTo("2");
    }

    [Test]
    public async Task AddEnvironmentVariables_WithNullArray_ThrowsArgumentNullException()
    {
        await using var factory = ProjectFactory.Create();

        void Act() => factory.AddEnvironmentVariables(null!);

        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddEnvironmentVariables_WithMultipleValues_AddsAll()
    {
        await using var factory = ProjectFactory.Create();

        _ = factory.AddEnvironmentVariables(
            new KeyValuePair<string, string?>("VAR_A", "a"),
            new KeyValuePair<string, string?>("VAR_B", "b")
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(((ProjectFactory)factory).EnvironmentVariables["VAR_A"]).IsEqualTo("a");
            _ = await Assert.That(((ProjectFactory)factory).EnvironmentVariables["VAR_B"]).IsEqualTo("b");
        }
    }

    [Test]
    public async Task Create_Default_SetsDefaultEnvironmentVariables()
    {
        await using var factory = ProjectFactory.Create();

        var variables = ((ProjectFactory)factory).EnvironmentVariables;

        using (Assert.Multiple())
        {
            _ = await Assert.That(variables.Count).IsEqualTo(5);
            _ = await Assert.That(variables.ContainsKey("CI")).IsTrue();
            _ = await Assert.That(variables["CI"]).IsNull();
            _ = await Assert.That(variables["DOTNET_CLI_TELEMETRY_OPTOUT"]).IsEqualTo("true");
            _ = await Assert.That(variables["DOTNET_NOLOGO"]).IsEqualTo("true");
            _ = await Assert.That(variables["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"]).IsEqualTo("true");
            _ = await Assert.That(variables.ContainsKey("GITHUB_ACTIONS")).IsTrue();
            _ = await Assert.That(variables["GITHUB_ACTIONS"]).IsNull();
            _ = await Assert.That(variables.ContainsKey("ci")).IsTrue();
        }
    }

    [Test]
    public async Task Create_WithoutDirectory_UsesTemporaryDirectoryBuilder()
    {
        await using var factory = ProjectFactory.Create();

        _ = await Assert.That(factory.DirectoryBuilder).IsTypeOf<TemporaryDirectoryBuilder>();
    }

    [Test]
    public async Task Create_WithDirectory_UsesProvidedDirectory()
    {
        await using var directory = new TemporaryDirectoryBuilder();
        await using var factory = ProjectFactory.Create(directory: directory);

        _ = await Assert.That(factory.DirectoryBuilder).IsSameReferenceAs(directory);
    }

    [Test]
    public async Task AddFileBuilder_WithNullBuilder_ThrowsArgumentNullException()
    {
        await using var factory = ProjectFactory.Create();

        void Act() => factory.AddFileBuilder<IProjectBuilder, ProjectBuilder>(null!);

        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddFileBuilder_WithDuplicateInstance_ThrowsArgumentException()
    {
        await using var factory = ProjectFactory.Create();
        var directory = ((ProjectFactory)factory).DirectoryBuilder;
        await using var projectBuilder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        _ = factory.AddFileBuilder<IProjectBuilder, ProjectBuilder>(projectBuilder);

        void Act() => factory.AddFileBuilder<IProjectBuilder, ProjectBuilder>(projectBuilder);

        var ex = Assert.Throws<ArgumentException>(Act);
        _ = await Assert.That(ex.Message).Contains("already registered");
    }

    [Test]
    public async Task DisposeAsync_CalledTwice_DoesNotThrow()
    {
        var factory = ProjectFactory.Create();
        var directory = ((ProjectFactory)factory).DirectoryBuilder;
        await using var projectBuilder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        _ = factory.AddFileBuilder<IProjectBuilder, ProjectBuilder>(projectBuilder);

        await factory.DisposeAsync();
        await factory.DisposeAsync();
    }

    [Test]
    public async Task DisposeAsync_WithDefaultDirectory_RemovesDirectory(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var factory = ProjectFactory.Create();
        await factory.DirectoryBuilder.CreateAsync(cancellationToken);
        var path = factory.DirectoryBuilder.FullPath;

        await factory.DisposeAsync();

        _ = await Assert.That(Directory.Exists(path)).IsFalse();
    }

    [Test]
    public async Task DisposeAsync_WithProvidedDirectory_KeepsDirectory(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var directory = new TemporaryDirectoryBuilder();
        var factory = ProjectFactory.Create(directory: directory);
        await directory.CreateAsync(cancellationToken);

        await factory.DisposeAsync();

        _ = await Assert.That(Directory.Exists(directory.FullPath)).IsTrue();
    }

    [Test]
    public async Task RulesFilter_MatchesNuGetRuleId()
    {
        var match = ProjectFactory.RulesFilter().Match("warning NU1605: some message");

        using (Assert.Multiple())
        {
            _ = await Assert.That(match.Success).IsTrue();
            _ = await Assert.That(match.Value).IsEqualTo("NU1605");
        }
    }

    [Test]
    public async Task RulesFilter_MatchesNetEvolveRuleId()
    {
        var match = ProjectFactory.RulesFilter().Match("error NEP1234: some other message");

        using (Assert.Multiple())
        {
            _ = await Assert.That(match.Success).IsTrue();
            _ = await Assert.That(match.Value).IsEqualTo("NEP1234");
        }
    }

    [Test]
    public async Task RulesFilter_NoMatch_ReturnsUnsuccessful()
    {
        var match = ProjectFactory.RulesFilter().Match("just a plain line without a rule id");

        _ = await Assert.That(match.Success).IsFalse();
    }

    [Test]
    public async Task EnrichSarifResults_WithNuGetErrorInOutput_AddsRunWithParsedResult()
    {
        // Arrange - mirrors a real `dotnet restore`/`dotnet build` console line for an unresolvable
        // package reference, which is how BuildAsync enriches its SARIF output with diagnostics
        // that never made it into the compiler's own SARIF file (NuGet errors don't).
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        projectFactory._output.Add("test.csproj : error NU1101: Unable to find package 'Some.Missing.Package'.");
        var sarif = new OutputFile { Runs = [] };

        // Act
        projectFactory.EnrichSarifResults(sarif);

        // Assert
        using (Assert.Multiple())
        {
            _ = await Assert.That(sarif.Runs.Count).IsEqualTo(1);
            _ = await Assert.That(sarif.Results.Count).IsEqualTo(1);
            _ = await Assert.That(sarif.Results[0].RuleId).IsEqualTo("NU1101");
            _ = await Assert.That(sarif.Results[0].Level).IsEqualTo("error");
            _ = await Assert.That(sarif.Results[0].Message?.Text).Contains("Unable to find package");
        }
    }

    [Test]
    [Arguments("test.csproj : warning NU1701")]
    [Arguments("test.csproj : warning NU1701:")]
    public async Task EnrichSarifResults_RuleIdAtEndOfLine_AddsResultWithEmptyMessage(string outputLine)
    {
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        projectFactory._output.Add(outputLine);
        var sarif = new OutputFile { Runs = [] };

        projectFactory.EnrichSarifResults(sarif);

        using (Assert.Multiple())
        {
            _ = await Assert.That(sarif.Results.Count).IsEqualTo(1);
            _ = await Assert.That(sarif.Results[0].RuleId).IsEqualTo("NU1701");
            _ = await Assert.That(sarif.Results[0].Level).IsEqualTo("warning");
            _ = await Assert.That(sarif.Results[0].Message?.Text).IsEmpty();
        }
    }

    [Test]
    public async Task EnrichSarifResults_WithDuplicateRuleAndLevel_DeduplicatesResults()
    {
        // Arrange
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        projectFactory._output.Add("test.csproj : error NU1101: Unable to find package 'A'.");
        projectFactory._output.Add("test.csproj : error NU1101: Unable to find package 'A'.");
        var sarif = new OutputFile { Runs = [] };

        // Act
        projectFactory.EnrichSarifResults(sarif);

        // Assert
        _ = await Assert.That(sarif.Results.Count).IsEqualTo(1);
    }

    [Test]
    public async Task EnrichSarifResults_WithNoRuleIdInOutput_LeavesSarifUnchanged()
    {
        // Arrange
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        projectFactory._output.Add("Build succeeded.");
        var sarif = new OutputFile { Runs = [] };

        // Act
        projectFactory.EnrichSarifResults(sarif);

        // Assert
        using (Assert.Multiple())
        {
            _ = await Assert.That(sarif.Runs.Count).IsEqualTo(1);
            _ = await Assert.That(sarif.Results).IsEmpty();
        }
    }

    [Test]
    public async Task EnrichSarifResults_WithEmptyOutput_DoesNotAddRun()
    {
        // Arrange
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        var sarif = new OutputFile { Runs = [] };

        // Act
        projectFactory.EnrichSarifResults(sarif);

        // Assert
        _ = await Assert.That(sarif.Runs).IsEmpty();
    }

    [Test]
    public async Task EnrichSarifResults_WithNullSarif_DoesNotThrow()
    {
        // Arrange
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        projectFactory._output.Add("test.csproj : error NU1101: Unable to find package 'A'.");

        // Act & Assert
        projectFactory.EnrichSarifResults(null);
    }

    [Test]
    public async Task TrackOutput_FromStdoutAndStderrThreads_LosesNoLines(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var stdout = typeof(ProjectFactory)
            .GetMethod("TrackStandardOutput", flags)!
            .CreateDelegate<Action<string>>(projectFactory);
        var stderr = typeof(ProjectFactory)
            .GetMethod("TrackErrorOutput", flags)!
            .CreateDelegate<Action<string>>(projectFactory);
        const int perThread = 200_000;

        await Task.WhenAll(
            Task.Run(
                () =>
                {
                    for (var i = 0; i < perThread; i++)
                    {
                        stdout("o");
                    }
                },
                cancellationToken
            ),
            Task.Run(
                () =>
                {
                    for (var i = 0; i < perThread; i++)
                    {
                        stderr("e");
                    }
                },
                cancellationToken
            )
        );

        _ = await Assert.That(projectFactory._output.Count).IsEqualTo(2 * perThread);
    }

    [Test]
    public async Task TrackOutput_WithEnvironmentVariables_LogsMaskedValues()
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        _ = factory
            .AddEnvironmentVariable("SHORT", "synthetic")
            .AddEnvironmentVariable("LONG", "synthetic-token")
            .AddEnvironmentVariable("MULTILINE", "line-one\nline-two")
            .AddEnvironmentVariable("ROTATED", "old-value")
            .AddEnvironmentVariable("ROTATED", "new-value")
            .AddEnvironmentVariable("DOTNET_NOLOGO", "true");

        Track(factory, "TrackStandardOutput", "a synthetic-token b synthetic true");
        Track(factory, "TrackErrorOutput", "  line-two old-value new-value");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b *** true", "  *** *** ***"]);
    }

    [Test]
    [Arguments("abcdef", "***")]
    [Arguments("x abcdef y", "x *** y")]
    [Arguments("abcdefgh", "***")]
    [Arguments("zzzzz", "***")]
    [Arguments("abcdcdef", "******")]
    public async Task TrackOutput_WithOverlappingSensitiveValues_LeavesNoFragment(string line, string expected)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        _ = factory
            .AddEnvironmentVariable("FIRST", "abcd")
            .AddEnvironmentVariable("SECOND", "cdef")
            .AddEnvironmentVariable("THIRD", "efgh")
            .AddEnvironmentVariable("REPEATED", "zzz");

        Track(factory, "TrackStandardOutput", line);

        _ = await Assert.That(logger.Messages).IsEquivalentTo([expected]);
    }

    [Test]
    public async Task EnrichSarifResults_WithEnvironmentVariableInOutput_MasksLevelAndMessage()
    {
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        _ = factory.AddEnvironmentVariable("TOKEN", "synthetic-token").AddEnvironmentVariable("WORD", "error");
        projectFactory._output.Add("test.csproj : error NU1101: feed rejected synthetic-token.");
        projectFactory._output.Add("synthetic-token NU1102: no severity");
        var sarif = new OutputFile { Runs = [] };

        projectFactory.EnrichSarifResults(sarif);

        using (Assert.Multiple())
        {
            _ = await Assert.That(sarif.Results[0].Level).IsEqualTo("error");
            _ = await Assert.That(sarif.Results[0].Message?.Text).IsEqualTo(" feed rejected ***.");
            _ = await Assert.That(sarif.Results[1].Level).IsEqualTo("***");
        }
    }

    [Test]
    [Arguments("NU1101: synthetic-tail", "test.csproj : error NU1101: synthetic-tail rejected", "***", "*** rejected")]
    [Arguments("1101: synthetic-tail", "test.csproj : error NU1101: synthetic-tail rejected", "NU***", "*** rejected")]
    [Arguments("synthetic-head NU11", "synthetic-head NU1101: rejected", "***01", " rejected")]
    [Arguments("synthetic-NU1101-key", "test.csproj : error synthetic-NU1101-key: rejected", "***", "***: rejected")]
    [Arguments("NU1101", "test.csproj : error NU1101: rejected NU1101", "***", " rejected ***")]
    public async Task EnrichSarifResults_WithSensitiveValueAtRuleId_LeavesNoFragment(
        string value,
        string outputLine,
        string expectedRuleId,
        string expectedMessage
    )
    {
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        _ = factory.AddEnvironmentVariable("TOKEN", value);
        projectFactory._output.Add(outputLine);
        var sarif = new OutputFile { Runs = [] };

        projectFactory.EnrichSarifResults(sarif);

        using (Assert.Multiple())
        {
            _ = await Assert.That(sarif.Results[0].RuleId).IsEqualTo(expectedRuleId);
            _ = await Assert.That(sarif.Results[0].Message?.Text).IsEqualTo(expectedMessage);
            _ = await Assert.That(sarif.Results[0].Level).DoesNotContain("synthetic");
        }
    }

    [Test]
    [Arguments("synthetic-token", "test.csproj : error synthetic-token NU1101: rejected", "error")]
    [Arguments("synthetic-token", "test.csproj : warning synthetic-token NU1101: rejected", "warning")]
    [Arguments("synthetic:token", "test.csproj : error synthetic:token NU1101: rejected", "error")]
    [Arguments(" synthetic-token", "test.csproj : error synthetic-token NU1101: rejected", "error")]
    [Arguments("error", "test.csproj : error error NU1101: rejected", "error")]
    public async Task EnrichSarifResults_WithSensitiveValueAfterSeverity_KeepsLevel(
        string value,
        string outputLine,
        string expectedLevel
    )
    {
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        _ = factory.AddEnvironmentVariable("TOKEN", value);
        projectFactory._output.Add(outputLine);
        var sarif = new OutputFile { Runs = [] };

        projectFactory.EnrichSarifResults(sarif);

        _ = await Assert.That(sarif.Results[0].Level).IsEqualTo(expectedLevel);
    }

    [Test]
    public async Task EnrichSarifResults_WithRuleIdsMaskedAlike_KeepsDistinctResults()
    {
        await using var factory = ProjectFactory.Create();
        var projectFactory = (ProjectFactory)factory;
        _ = factory.AddEnvironmentVariable("FIRST", "NU1101").AddEnvironmentVariable("SECOND", "NU1102");
        projectFactory._output.Add("test.csproj : error NU1101: first");
        projectFactory._output.Add("test.csproj : error NU1102: second");
        projectFactory._output.Add("test.csproj : error NU1102: second");
        var sarif = new OutputFile { Runs = [] };

        projectFactory.EnrichSarifResults(sarif);

        _ = await Assert.That(sarif.Results.Select(x => x.Message!.Text!)).IsEquivalentTo([" first", " second"]);
    }

    [Test]
    [Arguments("-p:ApiKey=synthetic-value")]
    [Arguments("/p:GH_TOKEN=synthetic-value")]
    [Arguments("-property:ClientSecret=synthetic-value")]
    [Arguments("/property:DbPassword=synthetic-value")]
    [Arguments("--property:Credential=synthetic-value")]
    [Arguments("--p:ConnectionString=synthetic-value")]
    [Arguments("-P:pat=synthetic-value")]
    [Arguments("-p:PAT_AZURE=synthetic-value")]
    [Arguments("-p:Name=plain;GH_PAT=synthetic-value")]
    [Arguments("-p:ApiKey=other;synthetic-value")]
    [Arguments("-p:ConnectionString=\"synthetic-value\";Name=plain")]
    [Arguments("-p:Name=it\"s;ApiKey=synthetic-value")]
    [Arguments("-p:ApiKey=synthetic%2Dvalue")]
    [Arguments("-p:ApiK\"ey\"=synthetic-value")]
    [Arguments("-p:\"ApiK\"ey=synthetic-value")]
    [Arguments("-p:ApiK\"\"ey=synthetic-value")]
    [Arguments("-p:ApiK\"ey=synthetic-value")]
    [Arguments("-p:P\"AT\"=synthetic-value")]
    [Arguments("-p:Name=plain;Client\"Sec\"ret=synthetic-value")]
    public async Task AddSensitiveValues_SensitiveProperty_MasksValue(string arg)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues([arg]);
        Track(factory, "TrackStandardOutput", "a synthetic-value b plain");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b plain"]);
    }

    [Test]
    [Arguments("-rp:ApiKey=synthetic-value")]
    [Arguments("/rp:ApiKey=synthetic-value")]
    [Arguments("-restoreProperty:ApiKey=synthetic-value")]
    [Arguments("--restoreProperty:Name=plain;ApiKey=synthetic-value")]
    [Arguments("-p=ApiKey=synthetic-value")]
    [Arguments("--property=ApiKey=synthetic-value")]
    [Arguments("-rp=ApiKey=synthetic-value")]
    [Arguments("--property", "ApiKey=synthetic-value")]
    [Arguments("--property", "Name=plain;ApiKey=synthetic-value")]
    [Arguments("-property", "ApiKey=synthetic-value")]
    [Arguments("-p", "ApiKey=synthetic-value")]
    [Arguments("/p:", "ApiKey=synthetic-value")]
    [Arguments("--restoreProperty", "ApiKey=synthetic-value")]
    [Arguments("-rp", "ApiKey=synthetic-value")]
    public async Task AddSensitiveValues_OtherPropertyForm_MasksValue(params string[] args)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues(args);
        Track(factory, "TrackStandardOutput", "a synthetic-value b plain");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b plain"]);
    }

    [Test]
    // dotnet rejects these casings, if the value is a separate argument.
    [Arguments("-P", "ApiKey=synthetic-value")]
    [Arguments("--restoreproperty", "ApiKey=synthetic-value")]
    [Arguments("--property", "Path=synthetic-value")]
    [Arguments("-t", "ApiKey=synthetic-value")]
    [Arguments("-p:Name=plain", "ApiKey=synthetic-value")]
    [Arguments("@missing-431.rsp", "ApiKey=synthetic-value")]
    public async Task AddSensitiveValues_OtherSeparateArgument_MasksNothing(params string[] args)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues(args);
        Track(factory, "TrackStandardOutput", "a synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a synthetic-value b"]);
    }

    [Test]
    [Arguments("-p:ApiKey=synthetic-value")]
    [Arguments("  -rp:ApiKey=synthetic-value  ")]
    [Arguments("\"-p:ApiKey=synthetic-value\"")]
    [Arguments("# comment\n\n--property\n\n# comment\nApiKey=synthetic-value")]
    [Arguments("@sub/inner.rsp")]
    public async Task AddSensitiveValues_ResponseFile_MasksValue(string content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        // Nested paths are relative to the working directory, and a file may reference itself.
        _ = factory.DirectoryBuilder.CreateDirectory("sub");
        await WriteFileAsync(factory, "sub/inner.rsp", "@args.rsp\n-p:ApiKey=synthetic-value", cancellationToken);
        await WriteFileAsync(factory, "args.rsp", content, cancellationToken);

        ((ProjectFactory)factory).AddSensitiveValues(["@args.rsp"]);
        Track(factory, "TrackStandardOutput", "a synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b"]);
    }

    [Test]
    [Arguments("Directory.Build.rsp", "-p:ApiKey=synthetic-value")]
    [Arguments("MSBuild.rsp", "-p:ApiKey=synthetic-value")]
    // MSBuild syntax: several switches per line, quotes, comments, property lists and nested files.
    [Arguments("Directory.Build.rsp", "  # comment\n-nologo -p:Name=plain\t\"-p:ApiKey=synthetic-value\"")]
    [Arguments("Directory.Build.rsp", "-p:Name=\"a b\" -p:ApiKey=\"synthetic-value\"")]
    [Arguments("MSBuild.rsp", "-nologo /rp:Name=plain;ApiKey=synthetic-value")]
    [Arguments("Directory.Build.rsp", "-nologo @sub/inner.rsp")]
    [Arguments("Directory.Build.rsp", "@%MSBuildThisFileDirectory%sub/inner.rsp")]
    [Arguments("MSBuild.rsp", "@\"sub/inner.rsp\"")]
    public async Task AddSensitiveValues_AutomaticResponseFile_MasksValue(
        string fileName,
        string content,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        _ = factory.DirectoryBuilder.CreateDirectory("sub");
        await WriteFileAsync(factory, "sub/inner.rsp", "-v:q -p:ApiKey=synthetic-value", cancellationToken);
        await WriteFileAsync(factory, fileName, content, cancellationToken);

        ((ProjectFactory)factory).AddSensitiveValues(null);
        Track(factory, "TrackStandardOutput", "a synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b"]);
    }

    [Test]
    public async Task AddSensitiveValues_AutomaticResponseFileWithVariable_MasksExpandedValue(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        _ = factory.AddEnvironmentVariable("SYNTHETIC_436", "synthetic-value");
        // The factory variable is sensitive on its own, so the file adds a prefix to it.
        await WriteFileAsync(factory, "MSBuild.rsp", "-p:ApiKey=pre-%SYNTHETIC_436%", cancellationToken);

        ((ProjectFactory)factory).AddSensitiveValues(null);
        Track(factory, "TrackStandardOutput", "a pre-synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b"]);
    }

    [Test]
    [Arguments("Directory.Build.rsp", true, "a *** b")]
    // dotnet reads MSBuild.rsp next to the project, but not in parent directories.
    [Arguments("MSBuild.rsp", true, "a synthetic-value b")]
    // Only the nearest Directory.Build.rsp is read.
    [Arguments("Directory.Build.rsp", false, "a synthetic-value b")]
    public async Task AddSensitiveValues_ResponseFileInParentDirectory_MasksLikeDotNet(
        string fileName,
        bool isNearest,
        string expected,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var parent = ProjectFactory.Create();
        var directory = parent.DirectoryBuilder.CreateDirectory("child");
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(directory: directory, logger: logger);
        await WriteFileAsync(parent, fileName, "-p:ApiKey=synthetic-value", cancellationToken);
        if (!isNearest)
        {
            await WriteFileAsync(factory, fileName, "-p:Name=plain", cancellationToken);
        }

        ((ProjectFactory)factory).AddSensitiveValues(null);
        Track(factory, "TrackStandardOutput", "a synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo([expected]);
    }

    [Test]
    [Arguments("Directory.Build.rsp")]
    [Arguments("MSBuild.rsp")]
    public async Task AddSensitiveValues_UnreadableResponseFile_DoesNotThrow(
        string fileName,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var factory = ProjectFactory.Create();
        await WriteFileAsync(factory, fileName, "-p:ApiKey=synthetic-value", cancellationToken);
        await using var exclusive = new FileStream(
            factory.DirectoryBuilder.GetFilePath(fileName),
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None
        );

        _ = await Assert.That(() => ((ProjectFactory)factory).AddSensitiveValues(null)).ThrowsNothing();
    }

    [Test]
    [Arguments("args.rsp", "@args.rsp")]
    [Arguments("Directory.Build.rsp", "-nologo")]
    [Arguments("MSBuild.rsp", "-nologo")]
    public async Task BuildAsync_ResponseFileCreatedByFileBuilder_MasksValue(
        string fileName,
        string argument,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        await using var responseFile = new ResponseFileBuilder(factory.DirectoryBuilder, fileName);
        _ = factory.AddCSharpProject(project => project.WithDefaults());
        _ = factory.AddFileBuilder<IFileBuilder, ResponseFileBuilder>(responseFile);

        // The missing target makes dotnet print the value.
        var result = await factory.BuildAsync([argument, "-t:Missing_synthetic-value"], cancellationToken);

        var output = string.Join('\n', logger.Messages) + result.Results[0].Message?.Text;
        _ = await Assert.That(output).Contains("Missing_***").And.DoesNotContain("synthetic-value");
    }

    private static async Task WriteFileAsync(
        IProjectFactory factory,
        string fileName,
        string content,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var writer = new StreamWriter(factory.DirectoryBuilder.CreateFile(fileName));
        await writer.WriteAsync(content.AsMemory(), cancellationToken);
    }

    private sealed class ResponseFileBuilder(ISubdirectoryBuilder directory, string fileName) : IFileBuilder
    {
        public string FullPath => directory.GetFilePath(fileName);

        public async ValueTask CreateAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await File.WriteAllTextAsync(FullPath, "-p:ApiKey=synthetic-value", cancellationToken);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Test]
    public async Task AddSensitiveValues_QuotedValueWithSemicolons_MasksWholeValue()
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues(["-p:ConnectionString=\"Server=a;Name=synthetic-value\""]);
        Track(factory, "TrackStandardOutput", "a Server=a;Name=synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b"]);
    }

    [Test]
    [Arguments("-p:Name=plain,ApiKey=synthetic-value", "a synthetic-value b")]
    [Arguments("-p:ApiKey=synthetic,value", "a value b")]
    [Arguments("-p:ApiKey=synthetic,value", "a synthetic,value b")]
    [Arguments("-p:ApiKey=synthetic,=value", "a value b")]
    [Arguments("-p:ApiKey=synthetic,part=value", "a synthetic,part=value b")]
    [Arguments("-p:ApiKey=synthetic\",Name=value", "a synthetic,Name=value b")]
    [Arguments("-p:ApiKey=synthetic\",Name=value", "a value b")]
    [Arguments("-p:Name=\\\"plain,ApiKey=synthetic-value\\\"", "a synthetic-value\" b")]
    [Arguments("-p:ApiKey=synthetic\\\"value", "a synthetic\"value b")]
    [Arguments("-p:ApiKey=syn\"thetic,val\"ue", "a synthetic,value b")]
    [Arguments("-p:ApiKey=\"synthetic\"\"left,over\"", "a left,over b")]
    public async Task AddSensitiveValues_CommaSeparatedProperties_MasksSensitiveValue(string arg, string line)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues([arg]);
        Track(factory, "TrackStandardOutput", line);

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a *** b"]);
    }

    [Test]
    [Arguments("-p:Path=synthetic-value")]
    [Arguments("-p:PATTERN=synthetic-value")]
    [Arguments("-p:ApiKey=")]
    [Arguments("-p:ApiKey=\"\"")]
    [Arguments("-p:ApiKey=plain-other;Name=synthetic-value")]
    [Arguments("-p:ApiKey=plain-other,Name=synthetic-value")]
    [Arguments("-t:ApiKey=synthetic-value")]
    [Arguments("ApiKey=synthetic-value")]
    public async Task AddSensitiveValues_OtherArgument_MasksNothing(string arg)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);

        ((ProjectFactory)factory).AddSensitiveValues([arg]);
        Track(factory, "TrackStandardOutput", "a synthetic-value b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo(["a synthetic-value b"]);
    }

    [Test]
    [Arguments("PB405_TOKEN", true)]
    [Arguments("pb405_connectionstring", true)]
    [Arguments("PB405_PAT", true)]
    [Arguments("PB405_PATH", false)]
    public async Task AddSensitiveValues_InheritedVariable_MasksSensitiveNamesOnly(string name, bool isMasked)
    {
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        // The cases run in parallel and see each other's variables, so each one needs its own value.
        var value = $"{name}-value";
        Environment.SetEnvironmentVariable(name, value);

        try
        {
            ((ProjectFactory)factory).AddSensitiveValues(null);
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }

        Track(factory, "TrackStandardOutput", $"a {value} b");

        _ = await Assert.That(logger.Messages).IsEquivalentTo([isMasked ? "a *** b" : $"a {value} b"]);
    }

    private static void Track(IProjectFactory factory, string method, string line) =>
        typeof(ProjectFactory)
            .GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<string>>(factory)(line);

    private sealed class ListLogger : ILogger<ProjectFactory>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Add(formatter(state, exception));
    }

    [Test]
    public async Task CreateTestPackageBuilder_WithoutDirectory_DeletesOwnDirectoryOnDispose(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var builder = ProjectFactory.CreateTestPackageBuilder();
        await builder.CreateAsync(cancellationToken);
        var existedBeforeDispose = Directory.Exists(builder.FullPath);

        await builder.DisposeAsync();

        using (Assert.Multiple())
        {
            _ = await Assert.That(existedBeforeDispose).IsTrue();
            _ = await Assert.That(Directory.Exists(builder.FullPath)).IsFalse();
        }
    }

    [Test]
    public async Task CreateTestPackageBuilder_WithDirectory_KeepsDirectoryOnDispose(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var directory = new TemporaryDirectoryBuilder();
        var builder = ProjectFactory.CreateTestPackageBuilder(directory);
        await builder.CreateAsync(cancellationToken);

        await builder.DisposeAsync();

        using (Assert.Multiple())
        {
            _ = await Assert.That(builder.FullPath).IsEqualTo(directory.FullPath);
            _ = await Assert.That(Directory.Exists(directory.FullPath)).IsTrue();
        }
    }

    [Test]
    [Arguments(null, null)]
    [Arguments("synthetic-factory-source", "synthetic-inherited-source")]
    [Arguments(null, "synthetic-inherited-source")]
    [NotInParallel(RestoreSources)]
    public async Task DotNetEnvironmentVariables_WithPackageFolder_KeepsConfiguredSources(
        string? factoryValue,
        string? inheritedValue,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        await packageBuilder.CreateAsync(cancellationToken);
        await using var factory = (ProjectFactory)ProjectFactory.Create(packageBuilder);
        if (factoryValue is not null)
        {
            // Another casing must not result in a second variable.
            _ = factory.AddEnvironmentVariable(RestoreSources.ToUpperInvariant(), factoryValue);
        }

        var previous = Environment.GetEnvironmentVariable(RestoreSources);
        Environment.SetEnvironmentVariable(RestoreSources, null);
        // Inherited with another casing, too.
        const string inheritedName = "restoreadditionalprojectsources";
        Environment.SetEnvironmentVariable(inheritedName, inheritedValue);
        try
        {
            var first = factory.DotNetEnvironmentVariables();
            var second = factory.DotNetEnvironmentVariables();

            var configured = factoryValue ?? inheritedValue;
            var expected = configured is null ? packageBuilder.FullPath : $"{configured};{packageBuilder.FullPath}";
            using (Assert.Multiple())
            {
                _ = await Assert.That(first[RestoreSources]).IsEqualTo(expected);
                _ = await Assert.That(second[RestoreSources]).IsEqualTo(expected);
                _ = await Assert
                    .That(first.Keys.Count(x => x.Equals(RestoreSources, StringComparison.OrdinalIgnoreCase)))
                    .IsEqualTo(1);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(inheritedName, null);
            Environment.SetEnvironmentVariable(RestoreSources, previous);
        }
    }

    [Test]
    public async Task DotNetEnvironmentVariables_WithoutPackageBuilder_AddsNoSource()
    {
        await using var factory = (ProjectFactory)ProjectFactory.Create();

        var variables = factory.DotNetEnvironmentVariables();

        _ = await Assert.That(variables.ContainsKey(RestoreSources)).IsFalse();
    }

    // A restore fails on a source which does not exist.
    [Test]
    public async Task DotNetEnvironmentVariables_PackageFolderNotCreated_AddsNoSource()
    {
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        await using var factory = (ProjectFactory)ProjectFactory.Create(packageBuilder);

        var variables = factory.DotNetEnvironmentVariables();

        _ = await Assert.That(variables.ContainsKey(RestoreSources)).IsFalse();
    }

    [Test]
    [NotInParallel(NuGetPackages)]
    public async Task DotNetEnvironmentVariables_WithPackageBuilder_UsesOwnPackagesFolderPerFactory()
    {
        var previous = Environment.GetEnvironmentVariable(NuGetPackages);
        Environment.SetEnvironmentVariable(NuGetPackages, "synthetic-inherited-packages");
        try
        {
            await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
            await using var first = (ProjectFactory)ProjectFactory.Create(packageBuilder);
            await using var second = (ProjectFactory)ProjectFactory.Create(packageBuilder);

            var folder = first.DotNetEnvironmentVariables()[NuGetPackages]!;

            using (Assert.Multiple())
            {
                _ = await Assert.That(Path.IsPathFullyQualified(folder)).IsTrue();
                _ = await Assert
                    .That(folder.StartsWith(first.DirectoryBuilder.FullPath, StringComparison.Ordinal))
                    .IsFalse();
                _ = await Assert.That(first.DotNetEnvironmentVariables()[NuGetPackages]).IsEqualTo(folder);
                _ = await Assert.That(second.DotNetEnvironmentVariables()[NuGetPackages]).IsNotEqualTo(folder);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(NuGetPackages, previous);
        }
    }

    [Test]
    public async Task DotNetEnvironmentVariables_WithPackagesFolderOfCaller_KeepsIt()
    {
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        await using var factory = (ProjectFactory)ProjectFactory.Create(packageBuilder);
        _ = factory.AddEnvironmentVariable(NuGetPackages, "synthetic-packages");

        var variables = factory.DotNetEnvironmentVariables();

        _ = await Assert.That(variables[NuGetPackages]).IsEqualTo("synthetic-packages");
    }

    [Test]
    public async Task DotNetEnvironmentVariables_WithoutPackageBuilder_KeepsPackagesFolder()
    {
        await using var factory = (ProjectFactory)ProjectFactory.Create();

        var variables = factory.DotNetEnvironmentVariables();

        _ = await Assert.That(variables.ContainsKey(NuGetPackages)).IsFalse();
    }

    [Test]
    public async Task DisposeAsync_WithPackagesFolder_DeletesItWithoutFollowingLinks(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var directory = new TemporaryDirectoryBuilder();
        await using var target = new TemporaryDirectoryBuilder();
        await target.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(target.GetFilePath("keep.txt"), "synthetic", cancellationToken);
        await using var packageBuilder = ProjectFactory.CreateTestPackageBuilder();
        var factory = (ProjectFactory)ProjectFactory.Create(packageBuilder, directory);
        var folder = factory.DotNetEnvironmentVariables()[NuGetPackages]!;
        _ = Directory.CreateDirectory(folder);
        try
        {
            _ = Directory.CreateSymbolicLink(Path.Combine(folder, "link"), target.FullPath);
        }
        catch (IOException ex) when (OperatingSystem.IsWindows())
        {
            await factory.DisposeAsync();
            Skip.Test($"Creating symbolic links requires a privilege on Windows: {ex.Message}");
        }

        await factory.DisposeAsync();

        using (Assert.Multiple())
        {
            _ = await Assert.That(Directory.Exists(folder)).IsFalse();
            _ = await Assert.That(File.Exists(target.GetFilePath("keep.txt"))).IsTrue();
        }
    }

    private const string NuGetPackages = "NUGET_PACKAGES";
    private const string RestoreSources = "RestoreAdditionalProjectSources";
}
