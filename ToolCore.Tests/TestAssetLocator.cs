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
        var path = FindAssetOutput(assetProjectDirName, exeName);

        // На Unix apphost собирается без расширения .exe. Проверяем его ПЕРВЫМ и независимо от
        // наличия .exe: в общей папке (WSL /mnt, примонтированный кэш, смешанная сборка под
        // Windows и Linux) рядом могут лежать оба файла. Если выбрать .exe, WSL запустит
        // Windows-бинарник через interop и упадёт с UtilAcceptVsock / exited early.
        if (!OperatingSystem.IsWindows())
        {
            var nativeApphost = Path.ChangeExtension(path, null);
            if (File.Exists(nativeApphost))
            {
                return nativeApphost;
            }
        }

        return path;
    }

    public static string GetHostDllPath()
        => GetProjectOutputPath(Path.Combine("..", "McpHost", "bin", GetConfiguration(), "net10.0", "InvAit.McpHost.dll"));

    /// <summary>
    /// Finds the asset executable under <c>bin/{configuration}/{tfm}/</c> WITHOUT hardcoding the
    /// target framework. That hardcoding went stale once the asset projects moved from net10.0 to
    /// net11.0: the old binary stayed in the net10.0 folder, the locator kept pointing at it, and
    /// the integration suite tested a stale server without noticing. The TFM folder is discovered
    /// instead, newest first.
    /// </summary>
    private static string FindAssetOutput(string assetProjectDirName, string exeName)
    {
        var binDir = Path.Combine(FindTestsRoot().FullName, "TestAssets", assetProjectDirName, "bin", GetConfiguration());

        if (Directory.Exists(binDir))
        {
            var candidates = Directory.GetDirectories(binDir)
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .Select(dir => Path.Combine(dir, exeName))
                .Where(File.Exists)
                .ToList();

            if (candidates.Count > 0)
                return candidates[0];
        }

        throw new FileNotFoundException(
            $"Test asset '{exeName}' was not built under '{binDir}'. Build the asset project first.");
    }

    private static string GetProjectOutputPath(string relativePath)
    {
        return Path.GetFullPath(Path.Combine(FindTestsRoot().FullName, relativePath));
    }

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
