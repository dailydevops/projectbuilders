namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.Threading.Tasks;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;

public class ProjectFactoryExtensionsTests
{
    [Test]
    [Arguments("")]
    [Arguments(" ")]
    public async Task AddGlobalJson_WithEmptyOrWhitespaceRuntimeVersion_ThrowsArgumentException(string runtimeVersion)
    {
        // Arrange
        await using var factory = ProjectFactory.Create();

        // Act
        void Act() => factory.AddGlobalJson(runtimeVersion);

        // Assert
        _ = Assert.Throws<ArgumentException>(Act);
    }

    [Test]
    public async Task AddGlobalJson_WithConfigure_InvokesCallbackWithGlobalJsonBuilder()
    {
        // Arrange
        await using var factory = ProjectFactory.Create();
        IGlobalJsonBuilder? received = null;
        var calls = 0;

        // Act
        _ = factory.AddGlobalJson(configure: gb =>
        {
            calls++;
            received = gb;
        });

        // Assert
        _ = await Assert.That(calls).IsEqualTo(1);
        _ = await Assert.That(received).IsNotNull().And.IsTypeOf<GlobalJsonBuilder>();
    }

    [Test]
    [Arguments(false, false)]
    [Arguments(false, true)]
    [Arguments(true, false)]
    [Arguments(true, true)]
    public async Task AddProject_SecondProject_ThrowsArgumentExceptionAtRegistration(bool firstIsVB, bool secondIsVB)
    {
        await using var factory = ProjectFactory.Create();
        _ = Add(firstIsVB);

        void Act() => Add(secondIsVB);

        var ex = Assert.Throws<ArgumentException>(Act);
        using (Assert.Multiple())
        {
            _ = await Assert.That(ex.Message).Contains("only one project");
            _ = await Assert.That(((ProjectFactory)factory).ObjectBuilders.Count).IsEqualTo(1);
        }

        IProjectFactory Add(bool isVB) => isVB ? factory.AddVBProject() : factory.AddCSharpProject();
    }

    [Test]
    public async Task AddGlobalJson_SecondGlobalJson_ThrowsArgumentExceptionAtRegistration()
    {
        await using var factory = ProjectFactory.Create();
        _ = factory.AddCSharpProject().AddGlobalJson();

        void Act() => factory.AddGlobalJson("10.0.100");

        var ex = Assert.Throws<ArgumentException>(Act);
        using (Assert.Multiple())
        {
            _ = await Assert.That(ex.Message).Contains("only one global.json");
            _ = await Assert.That(((ProjectFactory)factory).ObjectBuilders.Count).IsEqualTo(2);
        }
    }
}
