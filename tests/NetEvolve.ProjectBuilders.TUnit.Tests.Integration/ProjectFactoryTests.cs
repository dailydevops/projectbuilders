namespace NetEvolve.ProjectBuilders.TUnit.Tests.Integration;

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using NetEvolve.Extensions.TUnit.Logging;
using NetEvolve.ProjectBuilders;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;
using NetEvolve.ProjectBuilders.Models;

[ClassDataSource<TemporaryDirectory>]
public class ProjectFactoryTests(TemporaryDirectory directory)
{
    [Test]
    public async Task BuildAsync_MissingPackage_ReportsNU1101(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var factory = ProjectFactory.Create();
        _ = factory.AddCSharpProject(pb =>
        {
            _ = pb.WithDefaults().AddPackageReference("Missing.Package.Zz9", "1.0.0");
            pb.AddCSharpFile("Program", "public static class Program { public static void Main() { } }");
        });

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        _ = await Assert.That(result.HasError("NU1101")).IsTrue();
    }

    [Test]
    public async Task BuildAsync_SdkNotInstalled_ReportsError(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var factory = ProjectFactory.Create();
        _ = factory.AddCSharpProject(pb => pb.WithDefaults()).AddGlobalJson("99.0.100");

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasErrors()).IsTrue();
            _ = await Assert.That(result.Results[0].Message?.Text).Contains("99.0.100");
        }
    }

    [Test]
    public async Task BuildAsync_CSharpProject_Expected(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = TestContext.Current!.GetDefaultLogger();
        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_CSharpProject_Expected));
        await using var factory = ProjectFactory.Create(
            directory: subdirectory,
            logger: logger.ConvertTo<ProjectFactory>()
        );

        var result = await factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_BuildPrintsEnvironmentVariable_MasksValueInLogAndResult(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_BuildPrintsEnvironmentVariable_MasksValueInLogAndResult)
        );
        await subdirectory.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            subdirectory.GetFilePath("Directory.Build.targets"),
            """
            <Project>
              <Target Name="PrintVariable" BeforeTargets="CoreCompile">
                <Message Importance="high" Text="printed: $(SYNTHETIC_FEED_PASSWORD)" />
                <Warning Code="NEP0001" Text="printed: $(SYNTHETIC_FEED_PASSWORD)" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory, logger: logger);

        var result = await factory
            .AddEnvironmentVariable("SYNTHETIC_FEED_PASSWORD", "synthetic-secret-value")
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(logger.Messages).Contains(x => x.Contains("printed: ***", StringComparison.Ordinal));
            _ = await Assert
                .That(logger.Messages)
                .DoesNotContain(x => x.Contains("synthetic-secret-value", StringComparison.Ordinal));
            _ = await Assert.That(result.HasWarning("NEP0001")).IsTrue();
            _ = await Assert
                .That(result.Results)
                .DoesNotContain(x =>
                    x.RuleId == "NEP0001"
                    && x.Message!.Text!.Contains("synthetic-secret-value", StringComparison.Ordinal)
                );
        }
    }

    [Test]
    public async Task BuildAsync_SdkFailurePrintsEnvironmentVariable_MasksValueInLogAndResult(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The SDK resolution error prints the requested version, which stands in for a secret here.
        var logger = new ListLogger();
        await using var factory = ProjectFactory.Create(logger: logger);
        _ = factory.AddEnvironmentVariable("SYNTHETIC_VERSION", "99.0.100");
        _ = factory.AddCSharpProject(pb => pb.WithDefaults()).AddGlobalJson("99.0.100");

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasErrors()).IsTrue();
            _ = await Assert.That(result.Results[0].Message?.Text).Contains("***");
            _ = await Assert.That(result.Results[0].Message?.Text).DoesNotContain("99.0.100");
            _ = await Assert
                .That(logger.Messages)
                .DoesNotContain(x => x.Contains("99.0.100", StringComparison.Ordinal));
        }
    }

    [Test]
    public async Task BuildAsync_InheritedVariableAndPropertyArgument_AreMasked(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_InheritedVariableAndPropertyArgument_AreMasked));
        await subdirectory.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            subdirectory.GetFilePath("Directory.Build.targets"),
            """
            <Project>
              <Target Name="FailBeforeCompile" BeforeTargets="CoreCompile">
                <Error Text="values $(SYNTHETIC_INHERITED_TOKEN) $(SyntheticApiKey)" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        var logger = new CollectingLogger();
        await using var factory = ProjectFactory.Create(directory: subdirectory, logger: logger);
        _ = factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net10))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        Environment.SetEnvironmentVariable("SYNTHETIC_INHERITED_TOKEN", "synthetic-inherited");
        try
        {
            var result = await factory.BuildAsync(["-p:SyntheticApiKey=synthetic-argument"], cancellationToken);

            var message = string.Join('\n', result.Results.Select(x => x.Message?.Text));
            var log = string.Join('\n', logger.Messages);
            using (Assert.Multiple())
            {
                _ = await Assert.That(message).Contains("values *** ***");
                _ = await Assert.That(log).Contains("values *** ***");
                _ = await Assert.That(message + log).DoesNotContain("synthetic-inherited");
                _ = await Assert.That(message + log).DoesNotContain("synthetic-argument");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("SYNTHETIC_INHERITED_TOKEN", null);
        }
    }

    private sealed class CollectingLogger : ILogger<ProjectFactory>
    {
        public ConcurrentQueue<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Enqueue(formatter(state, exception));
    }

    [Test]
    public async Task BuildAsync_SecondBuild_DoesNotReportWarningsOfFirstBuild(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_SecondBuild_DoesNotReportWarningsOfFirstBuild));
        await subdirectory.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            subdirectory.GetFilePath("Directory.Build.targets"),
            """
            <Project>
              <Target Name="PrintWarning" BeforeTargets="Build" Condition="'$(PrintWarning)' == 'true'">
                <Warning Code="NEP0002" Text="synthetic warning" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var first = await factory.BuildAsync(["-p:PrintWarning=true"], cancellationToken);
        var second = await factory.BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(first.HasWarning("NEP0002")).IsTrue();
            _ = await Assert.That(second.HasWarning("NEP0002")).IsFalse();
        }
    }

    [Test]
    public async Task BuildAsync_SecondBuildFailsBeforeCompile_DoesNotReportDiagnosticsOfFirstBuild(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_SecondBuildFailsBeforeCompile_DoesNotReportDiagnosticsOfFirstBuild)
        );
        await subdirectory.CreateAsync(cancellationToken);
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder
                    .WithTargetFramework(TargetFramework.Net8)
                    .AddCSharpFile("Sample.cs", "#warning synthetic\npublic class Sample { }")
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var first = await factory.BuildAsync(cancellationToken: cancellationToken);
        var second = await factory.BuildAsync(["-t:DoesNotExist"], cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(first.HasWarning("CS1030")).IsTrue();
            _ = await Assert.That(second.HasWarning("CS1030")).IsFalse();
            _ = await Assert.That(second.HasErrors()).IsTrue();
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task BuildAsync_SucceedsWithoutCompilation_ReturnsEmptyResult(
        bool multiTargeting,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            $"{nameof(BuildAsync_SucceedsWithoutCompilation_ReturnsEmptyResult)}_{multiTargeting}"
        );
        TargetFramework[] targetFrameworks = multiTargeting
            ? [TargetFramework.Net9, TargetFramework.Net10]
            : [TargetFramework.Net8];
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder
                    .WithTargetFrameworks(targetFrameworks)
                    .AddCSharpFile("Sample.cs", "#warning synthetic\npublic class Sample { }")
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var first = await factory.BuildAsync(["-t:Clean"], cancellationToken);
        var compiled = await factory.BuildAsync(cancellationToken: cancellationToken);
        var later = await factory.BuildAsync(["-t:Clean"], cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(first.Results).IsEmpty();
            _ = await Assert.That(compiled.HasWarning("CS1030")).IsTrue();
            _ = await Assert.That(later.Results).IsEmpty();
        }
    }

    [Test]
    public async Task BuildAsync_MultiTargeting_ReportsDiagnosticsOfAllTargetFrameworks(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_MultiTargeting_ReportsDiagnosticsOfAllTargetFrameworks)
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder
                    .WithTargetFrameworks(TargetFramework.Net9, TargetFramework.Net10)
                    .AddCSharpFile(
                        "Sample.cs",
                        """
                        #if NET9_0
                        #warning synthetic
                        #endif
                        public class Sample
                        {
                        #if NET10_0
                            public void Run() { int unused; }
                        #endif
                        }
                        """
                    )
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasWarning("CS1030")).IsTrue();
            _ = await Assert.That(result.HasWarning("CS0168")).IsTrue();
        }
    }

    [Test]
    public async Task BuildAsync_MultiTargetingOneFrameworkFailsBeforeCompile_ReportsError(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_MultiTargetingOneFrameworkFailsBeforeCompile_ReportsError)
        );
        await subdirectory.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            subdirectory.GetFilePath("Directory.Build.targets"),
            """
            <Project>
              <Target Name="FailBeforeCompile" BeforeTargets="CoreCompile" Condition="'$(TargetFramework)' == 'net10.0'">
                <Error Text="synthetic error" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder.WithTargetFrameworks(TargetFramework.Net9, TargetFramework.Net10)
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        _ = await Assert.That(result.HasErrors()).IsTrue();
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task BuildAsync_MultiTargetingSetOutsideProjectBuilder_ReportsDiagnosticsOfAllTargetFrameworks(
        bool useBuildProps,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            $"{nameof(BuildAsync_MultiTargetingSetOutsideProjectBuilder_ReportsDiagnosticsOfAllTargetFrameworks)}{useBuildProps}"
        );
        await subdirectory.CreateAsync(cancellationToken);
        if (useBuildProps)
        {
            await File.WriteAllTextAsync(
                subdirectory.GetFilePath("Directory.Build.props"),
                "<Project><PropertyGroup><TargetFrameworks>net9.0;net10.0</TargetFrameworks></PropertyGroup></Project>",
                cancellationToken
            );
        }

        // A file of the caller, which must neither be deleted nor be read.
        var callerFile = subdirectory.GetFilePath("result.net9.0.sarif");
        await File.WriteAllTextAsync(callerFile, "synthetic", cancellationToken);
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder.AddCSharpFile(
                    "Sample.cs",
                    """
                    #if NET9_0
                    #warning synthetic
                    #endif
                    public class Sample
                    {
                    #if NET10_0
                        public void Run() { int unused; }
                    #endif
                    }
                    """
                )
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );
        string[]? args = useBuildProps ? null : ["-p:TargetFrameworks=\"net9.0;net10.0\""];

        var result = await factory.BuildAsync(args, cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasWarning("CS1030")).IsTrue();
            _ = await Assert.That(result.HasWarning("CS0168")).IsTrue();
            _ = await Assert.That(await File.ReadAllTextAsync(callerFile, cancellationToken)).IsEqualTo("synthetic");
        }
    }

    [Test]
    public async Task BuildAsync_MultiTargetingOverriddenByArguments_DoesNotReportEarlierBuild(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_MultiTargetingOverriddenByArguments_DoesNotReportEarlierBuild)
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder
                    .WithTargetFrameworks(TargetFramework.Net8, TargetFramework.Net9)
                    .AddCSharpFile(
                        "Sample.cs",
                        """
                        #if NET8_0
                        #warning synthetic
                        #endif
                        public class Sample
                        {
                        #if NET10_0
                            public void Run() { int unused; }
                        #endif
                        }
                        """
                    )
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var first = await factory.BuildAsync(cancellationToken: cancellationToken);
        var second = await factory.BuildAsync(["-p:TargetFrameworks=\"net9.0;net10.0\""], cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(first.HasWarning("CS1030")).IsTrue();
            _ = await Assert.That(second.HasWarning("CS1030")).IsFalse();
            _ = await Assert.That(second.HasWarning("CS0168")).IsTrue();
        }
    }

    [Test]
    public async Task BuildAsync_MultiTargetingWithErrorLogArgument_UsesFileOfCaller(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_MultiTargetingWithErrorLogArgument_UsesFileOfCaller)
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder =>
                projectBuilder.WithTargetFrameworks(TargetFramework.Net9, TargetFramework.Net10)
            )
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var result = await factory.BuildAsync(["-p:ErrorLog=caller.sarif%2Cversion=2.1"], cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(result.HasErrors()).IsFalse();
            _ = await Assert.That(File.Exists(subdirectory.GetFilePath("caller.sarif"))).IsTrue();
            _ = await Assert.That(Directory.GetFiles(subdirectory.FullPath, "*.sarif").Length).IsEqualTo(1);
        }
    }

    [Test]
    public async Task BuildAsync_FailsAfterCompileWithoutDiagnostic_ReportsError(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_FailsAfterCompileWithoutDiagnostic_ReportsError)
        );
        await subdirectory.CreateAsync(cancellationToken);
        await File.WriteAllTextAsync(
            subdirectory.GetFilePath("Directory.Build.targets"),
            """
            <Project>
              <Target Name="FailAfterCompile" AfterTargets="CoreCompile">
                <Error Text="synthetic error" />
              </Target>
            </Project>
            """,
            cancellationToken
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        _ = factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net10))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var result = await factory.BuildAsync(cancellationToken: cancellationToken);

        _ = await Assert.That(result.HasErrors()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_SecondBuild_OverwritesOnlyGeneratedFiles(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_SecondBuild_OverwritesOnlyGeneratedFiles));
        await subdirectory.CreateAsync(cancellationToken);
        var callerFile = subdirectory.GetFilePath("Directory.Build.props");
        await File.WriteAllTextAsync(callerFile, "<Project />", cancellationToken);
        await using var factory = ProjectFactory.Create(directory: subdirectory);
        IProjectBuilder? project = null;
        _ = factory
            .AddCSharpProject(projectBuilder =>
            {
                project = projectBuilder.WithTargetFramework(TargetFramework.Net8);
                project.AddCSharpFile("Sample.cs", "public class Sample { }");
            })
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            );

        var first = await factory.BuildAsync(cancellationToken: cancellationToken);
        _ = project!.WithNullable(NullableOptions.Enable);
        var second = await factory.BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(first.HasErrors()).IsFalse();
            _ = await Assert.That(second.HasErrors()).IsFalse();
            _ = await Assert
                .That(await File.ReadAllTextAsync(subdirectory.GetFilePath("test.csproj"), cancellationToken))
                .Contains("<Nullable>");
            _ = await Assert.That(await File.ReadAllTextAsync(callerFile, cancellationToken)).IsEqualTo("<Project />");
            _ = await Assert
                .That(await File.ReadAllTextAsync(subdirectory.GetFilePath("Sample.cs"), cancellationToken))
                .IsEqualTo("public class Sample { }");
        }
    }

    [Test]
    public async Task BuildAsync_WithoutEnvironmentVariables_StillBuildsSuccessfully(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange - clears the environment variables the factory seeds by default (CI,
        // DOTNET_CLI_TELEMETRY_OPTOUT, ...), exercising the "nothing to forward to the dotnet
        // process" branch of ExecuteDotNetCommandAsync during a real build.
        var logger = TestContext.Current!.GetDefaultLogger();
        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_WithoutEnvironmentVariables_StillBuildsSuccessfully)
        );
        await using var factory = ProjectFactory.Create(
            directory: subdirectory,
            logger: logger.ConvertTo<ProjectFactory>()
        );
        ((ProjectFactory)factory).EnvironmentVariables.Clear();

        // Act
        var result = await factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        // Assert
        _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_VBProject_Expected(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = TestContext.Current!.GetDefaultLogger();
        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_VBProject_Expected));
        await using var factory = ProjectFactory.Create(
            directory: subdirectory,
            logger: logger.ConvertTo<ProjectFactory>()
        );

        var result = await factory
            .AddVBProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        _ = await Assert.That(result.HasNoErrorsOrWarnings()).IsTrue();
    }

    [Test]
    public async Task BuildAsync_DebugLogging_DoesNotLogEnvironmentVariableValues(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var logger = new ListLogger();
        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_DebugLogging_DoesNotLogEnvironmentVariableValues)
        );
        await using var factory = ProjectFactory.Create(directory: subdirectory, logger: logger);

        _ = await factory
            .AddEnvironmentVariable("SYNTHETIC_FEED_PASSWORD", "synthetic-secret-value")
            .AddCSharpProject(projectBuilder => projectBuilder.WithTargetFramework(TargetFramework.Net8))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert
                .That(logger.Messages)
                .Contains(x => x.Contains("SYNTHETIC_FEED_PASSWORD", StringComparison.Ordinal));
            _ = await Assert
                .That(logger.Messages)
                .DoesNotContain(x => x.Contains("synthetic-secret-value", StringComparison.Ordinal));
        }
    }

    [Test]
    public async Task BuildAsync_ProjectReference_PassesLookupPathsToTestPackageBuilder(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(
            nameof(BuildAsync_ProjectReference_PassesLookupPathsToTestPackageBuilder)
        );
        var referencedDirectory = directory.CreateDirectory("ReferencedProject");
        await referencedDirectory.CreateAsync(cancellationToken);
        var referencedProject = referencedDirectory.GetFilePath("Referenced.csproj");
        await File.WriteAllTextAsync(
            referencedProject,
            """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>""",
            cancellationToken
        );
        await using var testPackageBuilder = new RecordingTestPackageBuilder();
        await using var factory = ProjectFactory.Create(testPackageBuilder, subdirectory);

        _ = await factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithDefaults().AddProjectReference(referencedProject))
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(testPackageBuilder.PackagePaths).Contains(referencedProject);
            _ = await Assert.That(testPackageBuilder.CreateCalls).IsEqualTo(1);
        }
    }

    [Test]
    public async Task BuildAsync_WithoutReferences_DoesNotUseTestPackageBuilder(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var subdirectory = directory.CreateDirectory(nameof(BuildAsync_WithoutReferences_DoesNotUseTestPackageBuilder));
        await using var testPackageBuilder = new RecordingTestPackageBuilder();
        await using var factory = ProjectFactory.Create(testPackageBuilder, subdirectory);

        _ = await factory
            .AddCSharpProject(projectBuilder => projectBuilder.WithDefaults())
            .AddGlobalJson(Constants.RuntimeSdkDefault, jsonBuilder =>
                jsonBuilder.SetRollForward(RollForward.LatestMajor)
            )
            .BuildAsync(cancellationToken: cancellationToken);

        using (Assert.Multiple())
        {
            _ = await Assert.That(testPackageBuilder.SetPackagePathsCalls).IsEqualTo(0);
            _ = await Assert.That(testPackageBuilder.CreateCalls).IsEqualTo(0);
        }
    }

    private sealed class RecordingTestPackageBuilder : ITestPackageBuilder
    {
        public List<string> PackagePaths { get; } = [];

        public int SetPackagePathsCalls { get; private set; }

        public int CreateCalls { get; private set; }

        public string FullPath => string.Empty;

        public void SetPackagePaths(string[] packagePaths)
        {
            SetPackagePathsCalls++;
            PackagePaths.AddRange(packagePaths);
        }

        public ValueTask CreateAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            CreateCalls++;
            return ValueTask.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class ListLogger : ILogger<ProjectFactory>
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        ) => Messages.Enqueue(formatter(state, exception));
    }
}
