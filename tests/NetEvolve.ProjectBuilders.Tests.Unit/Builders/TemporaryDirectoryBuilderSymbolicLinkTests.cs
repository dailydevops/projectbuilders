namespace NetEvolve.ProjectBuilders.Tests.Unit.Builders;

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.ProjectBuilders.Builders;

public class TemporaryDirectoryBuilderSymbolicLinkTests
{
    [Test]
    public async Task DisposeAsync_WithSymbolicLinks_KeepsLinkTargets(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Arrange
        var target = Directory.CreateTempSubdirectory("symlink-target-");
        try
        {
            var rootFile = Path.Combine(target.FullName, "root.txt");
            var childFile = Path.Combine(target.CreateSubdirectory("child").FullName, "child.txt");
            await File.WriteAllTextAsync(rootFile, "root", cancellationToken);
            await File.WriteAllTextAsync(childFile, "child", cancellationToken);
            // Read-only targets must stay read-only, the read-only entry below forces the attribute cleanup.
            File.SetAttributes(rootFile, File.GetAttributes(rootFile) | FileAttributes.ReadOnly);
            File.SetAttributes(childFile, File.GetAttributes(childFile) | FileAttributes.ReadOnly);

            var directory = new TemporaryDirectoryBuilder();
            var nested = directory.CreateDirectory("nested");
            await using (nested.CreateFile("read-only.txt")) { }
            File.SetAttributes(nested.GetFilePath("read-only.txt"), FileAttributes.ReadOnly);
            try
            {
                _ = Directory.CreateSymbolicLink(Path.Combine(directory.FullPath, "directory-link"), target.FullName);
                _ = Directory.CreateSymbolicLink(
                    Path.Combine(directory.FullPath, "nested", "directory-link"),
                    target.FullName
                );
                _ = File.CreateSymbolicLink(Path.Combine(directory.FullPath, "file-link"), rootFile);
            }
            catch (IOException ex) when (OperatingSystem.IsWindows())
            {
                await directory.DisposeAsync();
                Skip.Test($"Creating symbolic links requires a privilege on Windows: {ex.Message}");
            }

            File.SetAttributes(nested.FullPath, File.GetAttributes(nested.FullPath) | FileAttributes.ReadOnly);

            // Act
            await directory.DisposeAsync();

            // Assert
            using (Assert.Multiple())
            {
                _ = await Assert.That(Directory.Exists(directory.FullPath)).IsFalse();
                _ = await Assert.That(File.Exists(rootFile)).IsTrue();
                _ = await Assert.That(File.Exists(childFile)).IsTrue();
                _ = await Assert.That(File.GetAttributes(rootFile).HasFlag(FileAttributes.ReadOnly)).IsTrue();
                _ = await Assert.That(File.GetAttributes(childFile).HasFlag(FileAttributes.ReadOnly)).IsTrue();
            }
        }
        finally
        {
            foreach (var file in target.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.IsReadOnly = false;
            }

            target.Delete(true);
        }
    }
}
