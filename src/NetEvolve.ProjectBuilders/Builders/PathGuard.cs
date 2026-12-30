namespace NetEvolve.ProjectBuilders.Builders;

using System;
using System.IO;
using NetEvolve.Arguments;

/// <summary>
/// Keeps caller-supplied file names inside their directory.
/// </summary>
internal static class PathGuard
{
    /// <summary>
    /// Resolves <paramref name="fileName"/> against <paramref name="directoryPath"/>.
    /// </summary>
    /// <returns>The full path of the file.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="fileName"/> is empty, rooted, or resolves outside of <paramref name="directoryPath"/>.
    /// </exception>
    internal static string GetContainedPath(string directoryPath, string fileName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var root = Path.TrimEndingDirectorySeparator(directoryPath) + Path.DirectorySeparatorChar;
        var fullPath = Path.GetFullPath(Path.Combine(root, fileName));

        if (Path.IsPathRooted(fileName) || !fullPath.StartsWith(root, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"File name `{fileName}` must be a relative path inside the directory.",
                nameof(fileName)
            );
        }

        return fullPath;
    }
}
