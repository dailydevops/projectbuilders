namespace NetEvolve.ProjectBuilders.Tests.Unit;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

public class PackagingTests
{
    [Test]
    public async Task ConsumerRuntimeConfig_DoesNotRequireAspNetCoreSharedFramework(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var runtimeConfig = Path.Combine(
            AppContext.BaseDirectory,
            $"{typeof(PackagingTests).Assembly.GetName().Name}.runtimeconfig.json"
        );

        var json = await File.ReadAllTextAsync(runtimeConfig, cancellationToken);

        _ = await Assert.That(json).DoesNotContain("Microsoft.AspNetCore.App");
    }
}
