namespace NetEvolve.ProjectBuilders.Builders;

using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.Arguments;
using NetEvolve.ProjectBuilders.Abstractions;

/// <summary>
/// Creates and manages temporary directories with automatic cleanup.
/// </summary>
/// <remarks>
/// <para>
/// This internal class implements <see cref="ITemporaryDirectoryBuilder"/> to provide isolated,
/// auto-cleaning temporary directories for project building and testing. Each instance creates
/// a unique directory in the system's temporary folder.
/// </para>
/// <para>
/// The builder:
/// <list type="bullet">
/// <item><description>Creates a unique directory using <see cref="Guid"/> for isolation</description></item>
/// <item><description>Provides file and subdirectory creation capabilities</description></item>
/// <item><description>Automatically deletes the entire directory hierarchy when disposed</description></item>
/// <item><description>Handles exceptions during cleanup gracefully</description></item>
/// </list>
/// </para>
/// <para>
/// The automatic cleanup ensures that test artifacts don't pollute the file system, even if exceptions occur
/// during the build process. This is essential for maintaining clean test environments.
/// </para>
/// </remarks>
/// <seealso cref="ITemporaryDirectoryBuilder"/>
/// <seealso cref="SubdirectoryBuilder"/>
/// <inheritdoc cref="ITemporaryDirectoryBuilder" />
internal sealed class TemporaryDirectoryBuilder : ITemporaryDirectoryBuilder
{
    private readonly DirectoryInfo _directory;
    private bool _disposedValue;

    /// <inheritdoc cref="IObjectBuilder.FullPath" />
    public string FullPath => _directory.FullName;

    /// <inheritdoc cref="ISubdirectoryBuilder.CreateDirectory(string)" />
    public ISubdirectoryBuilder CreateDirectory(string directoryName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryName);

        return new SubdirectoryBuilder(_directory.CreateSubdirectory(directoryName));
    }

    /// <inheritdoc cref="ISubdirectoryBuilder.CreateFile(string)" />
    public Stream CreateFile(string fileName)
    {
        if (!_directory.Exists)
        {
            _directory.Create();
        }

        var fileInfo = new FileInfo(PathGuard.GetContainedPath(FullPath, fileName));

        if (fileInfo.Exists)
        {
            throw new ArgumentException($"File with name `{fileName}` already exists.", nameof(fileName));
        }

        return fileInfo.Create();
    }

    /// <inheritdoc cref="ISubdirectoryBuilder.GetFilePath(string)" />
    public string GetFilePath(string fileName) => PathGuard.GetContainedPath(FullPath, fileName);

    /// <summary>
    /// Initializes a new instance of the <see cref="TemporaryDirectoryBuilder"/> class.
    /// </summary>
    public TemporaryDirectoryBuilder()
    {
        var directoryPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        _directory = new DirectoryInfo(directoryPath);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TemporaryDirectoryBuilder"/> class for an existing directory,
    /// which is deleted when the instance is disposed.
    /// </summary>
    /// <param name="directory">The directory to own.</param>
    internal TemporaryDirectoryBuilder(DirectoryInfo directory) => _directory = directory;

    /// <inheritdoc cref="IAsyncDisposable.DisposeAsync"/>
    public ValueTask DisposeAsync()
    {
        if (!_disposedValue)
        {
            try
            {
                Delete();
            }
            catch (Exception ex)
            {
                // Do not throw, because we are using this while testing.
                Trace.TraceWarning($"Could not delete temporary directory `{FullPath}`: {ex.Message}");
            }

            _disposedValue = true;
        }

        return ValueTask.CompletedTask;
    }

    private void Delete()
    {
        // Directory.Delete removes symbolic links without following them. Do not enumerate and delete manually,
        // that would follow links and delete content outside of this directory.
        try
        {
            _directory.Delete(true);
        }
        catch (UnauthorizedAccessException)
        {
            ClearReadOnlyAttributes();
            _directory.Delete(true);
        }
    }

    private void ClearReadOnlyAttributes()
    {
        // Skipping reparse points also prevents the recursion into them, so nothing is changed through a link.
        var options = new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint,
            RecurseSubdirectories = true,
        };

        _directory.Refresh();
        if (_directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            return;
        }

        ClearReadOnlyAttribute(_directory);
        foreach (var entry in _directory.EnumerateFileSystemInfos("*", options))
        {
            ClearReadOnlyAttribute(entry);
        }
    }

    private static void ClearReadOnlyAttribute(FileSystemInfo entry)
    {
        if (entry.Attributes.HasFlag(FileAttributes.ReadOnly))
        {
            entry.Attributes &= ~FileAttributes.ReadOnly;
        }
    }

    /// <inheritdoc cref="IObjectBuilder.CreateAsync(CancellationToken)"/>
    public ValueTask CreateAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!_directory.Exists)
        {
            _directory.Create();
        }

        return ValueTask.CompletedTask;
    }
}
