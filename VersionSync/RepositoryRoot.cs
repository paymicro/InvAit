namespace VersionSync;

/// <summary>
/// Finds the repository root by walking up from the binary until it meets Shared/Constants.cs.
///
/// Deliberately not the current directory: the two callers start in different places (MSBuild in
/// InvAit\, npm in VSCode\), and a path resolved against the caller's cwd is how a script ends up
/// editing the parent of the repository.
/// </summary>
public static class RepositoryRoot
{
    public static string Find()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Shared", "Constants.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new VersionSyncException(
            $"Could not find the repository root (no Shared/Constants.cs above {AppContext.BaseDirectory}). Pass --root <dir>.");
    }
}
