namespace ToolCore.Tests;

/// <summary>
/// Resolves test asset executables inside their own project output directories so that
/// each asset runs against its own self-consistent .deps.json instead of the mixed
/// ToolCore.Tests bin folder.
/// </summary>
internal static class TestAssetLocator
{
    public static string GetAssetExePath(string assetProjectDirName, string exeName)
    {
        var binDir = Path.Combine(FindTestsRoot().FullName, "TestAssets", assetProjectDirName, "bin", GetConfiguration());
        var fileNames = ApphostFileNames(exeName, OperatingSystem.IsWindows());

        return FindNewestOutput(binDir, fileNames)
            ?? throw new FileNotFoundException(
                $"Test asset '{string.Join("' or '", fileNames)}' was not built under '{binDir}'. Build the asset project first.");
    }

    public static string GetHostDllPath()
    {
        var binDir = Path.GetFullPath(Path.Combine(FindTestsRoot().FullName, "..", "McpHost", "bin", GetConfiguration()));

        return FindNewestOutput(binDir, ["InvAit.McpHost.dll"])
            ?? throw new FileNotFoundException(
                $"McpHost was not built under '{binDir}'. Build McpHost/McpHost.csproj first.");
    }

    /// <summary>
    /// The file names an asset apphost may have inside ONE framework folder, in priority order.
    /// <para>
    /// On Unix the apphost is built WITHOUT the <c>.exe</c> suffix, so a lookup that filters on the
    /// literal Windows name finds nothing and reports the whole asset as "not built" - which is
    /// exactly how the ubuntu gate failed while the Windows dev box stayed green. The suffix is
    /// therefore resolved HERE, before any directory scan, instead of being repaired after one.
    /// </para>
    /// <para>
    /// The extensionless name wins on Unix even when a <c>.exe</c> lies next to it: in a shared
    /// folder (WSL /mnt, a mounted cache, a mixed Windows+Linux build) both exist, and picking the
    /// <c>.exe</c> makes WSL run a Windows binary through interop, failing with UtilAcceptVsock /
    /// exited early. Platform is a PARAMETER so the Unix half is exercised on Windows too - the
    /// same seam <see cref="MockPaths.For"/> uses, because a rule only CI can run is a rule nobody
    /// can check before pushing.
    /// </para>
    /// </summary>
    internal static IReadOnlyList<string> ApphostFileNames(string exeName, bool isWindows)
    {
        if (isWindows || string.IsNullOrEmpty(Path.GetExtension(exeName)))
            return [exeName];

        return [Path.ChangeExtension(exeName, null), exeName];
    }

    /// <summary>
    /// Finds one of <paramref name="fileNames"/> under <c>bin/{configuration}/{tfm}/</c> WITHOUT
    /// hardcoding the target framework, newest file first.
    /// <para>
    /// The hardcoding went stale twice: the asset projects moved from net10.0 to net11.0 and the old
    /// binary stayed behind, so the locator kept pointing at a stale server without noticing. The TFM
    /// folder is discovered instead - and the same search serves the host DLL, whose <c>net10.0</c> was
    /// hardcoded for the same reason and would rot the same way the day McpHost retargets.
    /// </para>
    /// </summary>
    internal static string? FindNewestOutput(string binDir, IReadOnlyList<string> fileNames)
    {
        if (!Directory.Exists(binDir))
            return null;

        return Directory.GetDirectories(binDir)
            .Select(dir => ResolveInDirectory(dir, fileNames))
            .Where(path => path != null)
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path!))
            .FirstOrDefault();
    }

    /// <summary>First existing name inside one framework folder - the priority order is the caller's.</summary>
    private static string? ResolveInDirectory(string tfmDir, IReadOnlyList<string> fileNames)
        => fileNames.Select(name => Path.Combine(tfmDir, name)).FirstOrDefault(File.Exists);

    private static string GetConfiguration()
    {
#if DEBUG
        return "Debug";
#else
        return "Release";
#endif
    }

    private static DirectoryInfo FindTestsRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current != null && current.Name != "ToolCore.Tests")
            current = current.Parent;

        if (current == null)
            throw new InvalidOperationException("Could not locate ToolCore.Tests directory from " + AppContext.BaseDirectory);

        return current;
    }
}
