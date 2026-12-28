namespace ToolCore.Tests;

/// <summary>
/// The two rules the locator applies: which file name an apphost has on a platform, and how the
/// framework folder holding it is discovered.
/// <para>
/// These run in the UNIT-ONLY gate step, which has no built test asset: the locator itself needs a
/// binary on disk, so the rules that would otherwise be verified only by the ubuntu integration step
/// - the one that failed with "EchoMcpServer.exe was not built" - are pinned here for both platforms.
/// </para>
/// </summary>
public class TestAssetLocatorTests
{
    [Fact]
    public void ApphostFileNames_OnUnix_PrefersTheExtensionlessApphost()
    {
        var names = TestAssetLocator.ApphostFileNames("EchoMcpServer.exe", isWindows: false);

        Assert.Equal(["EchoMcpServer", "EchoMcpServer.exe"], names);
    }

    [Fact]
    public void ApphostFileNames_OnWindows_KeepsOnlyTheExe()
    {
        Assert.Equal(["EchoMcpServer.exe"], TestAssetLocator.ApphostFileNames("EchoMcpServer.exe", isWindows: true));
    }

    [Fact]
    public void ApphostFileNames_NameWithoutExtension_IsLeftAloneOnBothPlatforms()
    {
        // Nothing to strip: inventing a candidate would make the locator hunt for a file that the
        // SDK never produces.
        Assert.Equal(["EchoMcpServer"], TestAssetLocator.ApphostFileNames("EchoMcpServer", isWindows: false));
        Assert.Equal(["EchoMcpServer"], TestAssetLocator.ApphostFileNames("EchoMcpServer", isWindows: true));
    }

    [Fact]
    public void ApphostFileNames_OnUnix_KeepsAMultiDotNameIntact()
    {
        Assert.Equal(
            ["InvAit.McpHost", "InvAit.McpHost.dll"],
            TestAssetLocator.ApphostFileNames("InvAit.McpHost.dll", isWindows: false));
    }

    /// <summary>
    /// The framework folder is DISCOVERED, never assumed. Both the asset projects and McpHost were
    /// pinned to net10.0 at some point and both outlived the pin (the assets now build net11.0, the
    /// host still builds net10.0) - so the search must answer for ANY tfm folder, and pick the
    /// freshest binary when several are left over from earlier builds.
    /// </summary>
    [Fact]
    public void FindNewestOutput_ResolvesAnyTargetFrameworkFolder()
    {
        using var bin = new TempBin();
        bin.Write("net11.0/InvAit.McpHost.dll", DateTime.UtcNow);

        Assert.Equal(
            Path.Combine(bin.Root, "net11.0", "InvAit.McpHost.dll"),
            TestAssetLocator.FindNewestOutput(bin.Root, ["InvAit.McpHost.dll"]));
    }

    [Fact]
    public void FindNewestOutput_PicksTheFreshestFrameworkFolder()
    {
        // The stale-binary trap: an old net10.0 folder left behind must not win over the build that
        // just happened, whatever order the filesystem enumerates the folders in.
        using var bin = new TempBin();
        bin.Write("net10.0/EchoMcpServer.exe", DateTime.UtcNow.AddDays(-30));
        bin.Write("net11.0/EchoMcpServer.exe", DateTime.UtcNow);

        Assert.Equal(
            Path.Combine(bin.Root, "net11.0", "EchoMcpServer.exe"),
            TestAssetLocator.FindNewestOutput(bin.Root, ["EchoMcpServer.exe"]));
    }

    [Fact]
    public void FindNewestOutput_TriesTheNamesInOrderInsideOneFolder()
    {
        // The Unix apphost has no .exe - the folder counts as built if ANY of the candidate names is
        // there, so the enumeration must not stop at the first name that happens to be missing.
        using var bin = new TempBin();
        bin.Write("net11.0/EchoMcpServer", DateTime.UtcNow);

        Assert.Equal(
            Path.Combine(bin.Root, "net11.0", "EchoMcpServer"),
            TestAssetLocator.FindNewestOutput(bin.Root, ["EchoMcpServer", "EchoMcpServer.exe"]));
    }

    [Fact]
    public void FindNewestOutput_NoFrameworkFolderWithTheFile_ReturnsNull()
    {
        using var bin = new TempBin();
        bin.Write("net11.0/something-else.dll", DateTime.UtcNow);

        Assert.Null(TestAssetLocator.FindNewestOutput(bin.Root, ["EchoMcpServer.exe"]));
        Assert.Null(TestAssetLocator.FindNewestOutput(Path.Combine(bin.Root, "missing"), ["EchoMcpServer.exe"]));
    }

    private sealed class TempBin : IDisposable
    {
        public TempBin()
        {
            Root = Path.Combine(Path.GetTempPath(), "invait-assetlocator-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public void Write(string relativePath, DateTime writtenUtc)
        {
            var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "placeholder");
            File.SetLastWriteTimeUtc(path, writtenUtc);
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
