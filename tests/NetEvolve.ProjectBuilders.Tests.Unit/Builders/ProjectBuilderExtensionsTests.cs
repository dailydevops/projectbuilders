namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;
using NetEvolve.ProjectBuilders.Models;

public class ProjectBuilderExtensionsTests
{
    [Test]
    public async Task AddCSharpFile_WithValidParameters_CreatesFile(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string fileName = "Program";
        const string content = "public class Program { }";

        // Act
        builder.AddCSharpFile(fileName, content);

        // Assert
        var filePath = Path.Combine(directory.FullPath, "Program.cs");
        _ = await Assert.That(File.Exists(filePath)).IsTrue();
    }

    [Test]
    public async Task AddCSharpFile_WithFileExtension_RemovesAndReAddsIt(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string fileName = "Program.cs";
        const string content = "public class Program { }";

        // Act
        builder.AddCSharpFile(fileName, content);

        // Assert
        var filePath = Path.Combine(directory.FullPath, "Program.cs");
        _ = await Assert.That(File.Exists(filePath)).IsTrue();
    }

    [Test]
    public async Task AddCSharpFile_WithNullBuilder_ThrowsArgumentNullException()
    {
        // Arrange
        IProjectBuilder builder = null!;
        const string fileName = "Program";
        const string content = "public class Program { }";

        // Act
        void Act() => builder.AddCSharpFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddCSharpFile_WithNullFileName_ThrowsArgumentNullException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string? fileName = null;
        const string content = "public class Program { }";

        // Act
        void Act() => builder.AddCSharpFile(fileName!, content);

        // Assert
        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddCSharpFile_WithEmptyFileName_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        var fileName = string.Empty;
        const string content = "public class Program { }";

        // Act
        void Act() => builder.AddCSharpFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddCSharpFile_WithNullContent_ThrowsArgumentNullException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string fileName = "Program";
        const string? content = null;

        // Act
        void Act() => builder.AddCSharpFile(fileName, content!);

        // Assert
        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddCSharpFile_WithEmptyContent_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string fileName = "Program";
        var content = string.Empty;

        // Act
        void Act() => builder.AddCSharpFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddVBFile_WithValidParameters_CreatesFile(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string fileName = "Program";
        const string content = "Public Class Program\nEnd Class";

        // Act
        builder.AddVBFile(fileName, content);

        // Assert
        var filePath = Path.Combine(directory.FullPath, "Program.vb");
        _ = await Assert.That(File.Exists(filePath)).IsTrue();
    }

    [Test]
    public async Task AddVBFile_WithFileExtension_RemovesAndReAddsIt(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string fileName = "Program.vb";
        const string content = "Public Class Program\nEnd Class";

        // Act
        builder.AddVBFile(fileName, content);

        // Assert
        var filePath = Path.Combine(directory.FullPath, "Program.vb");
        _ = await Assert.That(File.Exists(filePath)).IsTrue();
    }

    [Test]
    public async Task AddVBFile_WithNullBuilder_ThrowsArgumentNullException()
    {
        // Arrange
        IProjectBuilder builder = null!;
        const string fileName = "Program";
        const string content = "Public Class Program\nEnd Class";

        // Act
        void Act() => builder.AddVBFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentNullException>(Act);
    }

    [Test]
    public async Task AddCSharpFile_WritesContentToFile(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        const string fileName = "Program";
        const string content = "namespace Test { public class Program { } }";

        // Act
        builder.AddCSharpFile(fileName, content);
        var filePath = Path.Combine(directory.FullPath, "Program.cs");
        var fileContent = await File.ReadAllTextAsync(filePath, cancellationToken: cancellationToken);

        // Assert
        _ = await Assert.That(fileContent).IsEqualTo(content);
    }

    [Test]
    public async Task AddVBFile_WritesContentToFile(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string fileName = "Program";
        const string content = "Namespace Test\nPublic Class Program\nEnd Class\nEnd Namespace";

        // Act
        builder.AddVBFile(fileName, content);
        var filePath = Path.Combine(directory.FullPath, "Program.vb");
        var fileContent = await File.ReadAllTextAsync(filePath, cancellationToken: cancellationToken);

        // Assert
        _ = await Assert.That(fileContent).IsEqualTo(content);
    }

    [Test]
    public async Task AddVBFile_WithEmptyFileName_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        var fileName = string.Empty;
        const string content = "Public Class Program End Class";

        // Act
        void Act() => builder.AddVBFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddVBFile_WithWhitespaceFileName_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string content = "Public Class Program End Class";

        // Act
        void Act() => builder.AddVBFile(" ", content);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddVBFile_WithEmptyContent_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string fileName = "Program";
        var content = string.Empty;

        // Act
        void Act() => builder.AddVBFile(fileName, content);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddVBFile_WithWhitespaceContent_ThrowsArgumentException()
    {
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.VBNetProjectFileName);
        const string fileName = "Program";

        // Act
        void Act() => builder.AddVBFile(fileName, " ");

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddPackageReference_Twice_EmitsBothReferences(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var xml = await CreateProjectXmlAsync(
            builder => builder.AddPackageReference("Package.One", "1.0.0").AddPackageReference("Package.Two", "2.0.0"),
            cancellationToken
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(xml).Contains("<PackageReference Include=\"Package.One\" Version=\"1.0.0\" />");
            _ = await Assert.That(xml).Contains("<PackageReference Include=\"Package.Two\" Version=\"2.0.0\" />");
        }
    }

    [Test]
    public async Task AddProjectReference_Twice_EmitsBothReferences(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var xml = await CreateProjectXmlAsync(
            builder => builder.AddProjectReference("../One/One.csproj").AddProjectReference("../Two/Two.csproj"),
            cancellationToken
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(xml).Contains("<ProjectReference Include=\"../One/One.csproj\" />");
            _ = await Assert.That(xml).Contains("<ProjectReference Include=\"../Two/Two.csproj\" />");
        }
    }

    [Test]
    public async Task AddPackageReference_SameNameTwice_UpdatesExistingReference(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var xml = await CreateProjectXmlAsync(
            builder => builder.AddPackageReference("Package.One", "1.0.0").AddPackageReference("package.one", "2.0.0"),
            cancellationToken
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(xml).Contains("<PackageReference Include=\"package.one\" Version=\"2.0.0\" />");
            _ = await Assert.That(xml).DoesNotContain("1.0.0");
        }
    }

    [Test]
    public async Task AddProjectReference_SamePathTwice_UpdatesExistingReference(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        var xml = await CreateProjectXmlAsync(
            builder =>
                builder
                    .AddProjectReference("../One/One.csproj")
                    .AddProjectReference("../One/One.csproj", aliases: "one"),
            cancellationToken
        );

        _ = await Assert.That(xml.Split("<ProjectReference ").Length).IsEqualTo(2);
        _ = await Assert.That(xml).Contains("one");
    }

    [Test]
    [Arguments("../One/One.csproj")]
    [Arguments(@"..\One\One.csproj")]
    public async Task AddProjectReference_RelativePath_LooksUpRelativeToProjectDirectory(
        string include,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var directory = new TemporaryDirectoryBuilder();
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);

        _ = builder.AddProjectReference(include);
        var paths = builder.ItemGroup.Items.OfType<IReference>().Single().LookUpPaths.ToArray();

        var expected = Path.GetFullPath(Path.Combine(directory.FullPath, "..", "One", "One"));
        using (Assert.Multiple())
        {
            _ = await Assert.That(paths[0]).IsEqualTo($"{expected}.nuspec");
            _ = await Assert.That(paths[1]).IsEqualTo($"{expected}.csproj");
        }
    }

    private static async Task<string> CreateProjectXmlAsync(
        Action<ProjectBuilder> configure,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);

        configure(builder);
        await builder.CreateAsync(cancellationToken);

        return await File.ReadAllTextAsync(builder.FullPath, cancellationToken);
    }

    [Test]
    [Arguments("single")]
    [Arguments("multiple")]
    [Arguments("defaults")]
    public async Task WithTargetFrameworks_AfterPreviousSetting_ReplacesExistingValue(
        string previous,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        _ = previous switch
        {
            "single" => builder.WithTargetFramework(TargetFramework.Net8),
            "multiple" => builder.WithTargetFrameworks(TargetFramework.Net8, TargetFramework.Net9),
            _ => builder.WithDefaults(),
        };

        // Act
        _ = builder.WithTargetFrameworks(TargetFramework.Net9, TargetFramework.Net10);
        await builder.CreateAsync(cancellationToken: cancellationToken);

        // Assert
        var xml = await File.ReadAllTextAsync(builder.FullPath, cancellationToken);
        using (Assert.Multiple())
        {
            _ = await Assert.That(xml).Contains("<TargetFrameworks>net9.0;net10.0</TargetFrameworks>");
            _ = await Assert.That(xml).DoesNotContain("<TargetFramework>");
        }
    }

    [Test]
    public async Task WithTargetFrameworks_WithSingleValueAfterMultiple_WritesTargetFramework(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        await using var directory = new TemporaryDirectoryBuilder();
        await directory.CreateAsync(cancellationToken: cancellationToken);
        await using var builder = new ProjectBuilder(directory, Constants.CSharpProjectFileName);
        _ = builder.WithTargetFrameworks(TargetFramework.Net8, TargetFramework.Net9);

        // Act
        _ = builder.WithTargetFrameworks(TargetFramework.Net10);
        await builder.CreateAsync(cancellationToken: cancellationToken);

        // Assert
        var xml = await File.ReadAllTextAsync(builder.FullPath, cancellationToken);
        using (Assert.Multiple())
        {
            _ = await Assert.That(xml).Contains("<TargetFramework>net10.0</TargetFramework>");
            _ = await Assert.That(xml).DoesNotContain("<TargetFrameworks>");
        }
    }
}
