namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.ProjectBuilders.Abstractions;
using NetEvolve.ProjectBuilders.Builders;

public class PathTraversalTests
{
    private static string[] EscapingNames()
    {
        var name = $"escape-{Guid.NewGuid():N}";
        return
        [
            Path.Combine("..", name),
            Path.Combine("sub", "..", "..", name),
            Path.Combine(Path.GetTempPath(), name),
            "..",
        ];
    }

    [Test]
    public async Task CreateFile_WithEscapingName_ThrowsArgumentException(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var root = new TemporaryDirectoryBuilder();
        await root.CreateAsync(cancellationToken);
        var directories = new ISubdirectoryBuilder[] { root, root.CreateDirectory("child") };

        foreach (var directory in directories)
        {
            foreach (var name in EscapingNames())
            {
                var escaped = Path.GetFullPath(Path.Combine(directory.FullPath, name));

                try
                {
                    _ = Assert.Throws<ArgumentException>(() => directory.CreateFile(name).Dispose());
                }
                finally
                {
                    if (File.Exists(escaped))
                    {
                        File.Delete(escaped);
                    }
                }
            }
        }
    }

    [Test]
    public async Task GetFilePath_WithEscapingName_ThrowsArgumentException()
    {
        await using var root = new TemporaryDirectoryBuilder();
        var directories = new ISubdirectoryBuilder[] { root, root.CreateDirectory("child") };

        foreach (var directory in directories)
        {
            foreach (var name in EscapingNames())
            {
                _ = Assert.Throws<ArgumentException>(() => directory.GetFilePath(name));
            }
        }
    }

    [Test]
    public async Task CreateDirectory_WithEscapingName_ThrowsArgumentException(
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var root = new TemporaryDirectoryBuilder();
        await root.CreateAsync(cancellationToken);
        var directories = new ISubdirectoryBuilder[] { root, root.CreateDirectory("child") };

        foreach (var directory in directories)
        {
            foreach (var name in EscapingNames())
            {
                _ = Assert.Throws<ArgumentException>(() => directory.CreateDirectory(name));
            }
        }
    }

    [Test]
    public async Task GetFilePath_WithSegmentsStayingInside_ReturnsResolvedPath()
    {
        await using var root = new TemporaryDirectoryBuilder();

        var path = root.GetFilePath(Path.Combine("sub", "..", "..file.txt"));

        _ = await Assert.That(path).IsEqualTo(Path.Combine(root.FullPath, "..file.txt"));
    }
}
