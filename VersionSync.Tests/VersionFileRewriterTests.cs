using VersionSync;

namespace VersionSync.Tests;

/// <summary>
/// The rewrite rules. Each test pins the failure the rule exists to prevent — a rule that is merely
/// "close enough" writes a plausible number into the wrong attribute, and nothing downstream
/// notices until a user installs a VSIX whose manifest disagrees with its assembly.
/// </summary>
public class VersionFileRewriterTests
{
    private const string New = "9.9.9";

    // ---------------------------------------------------------------------
    // vsixmanifest
    // ---------------------------------------------------------------------

    /// <summary>
    /// The manifest carries FOUR Version attributes and three of them are version RANGES. A bare
    /// <c>Version="..."</c> pattern rewrites whichever comes first — the Identity is the only one
    /// that is the product's version.
    /// </summary>
    [Fact]
    public void RewriteVsixManifest_ChangesOnlyIdentity_LeavesTheVersionRangesAlone()
    {
        const string text =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" +
            "<PackageManifest Version=\"2.0.0\" xmlns=\"http://schemas.microsoft.com/developer/vsx-schema/2011\">\r\n" +
            "  <Metadata>\r\n" +
            "    <Identity Id=\"InvAit.abc\" Version=\"0.1.8\" Language=\"en-US\" Publisher=\"Pavel Yakovlev\" />\r\n" +
            "  </Metadata>\r\n" +
            "  <Installation>\r\n" +
            "    <InstallationTarget Id=\"Microsoft.VisualStudio.Community\" Version=\"[17.14, 18.0)\" />\r\n" +
            "  </Installation>\r\n" +
            "  <Dependencies>\r\n" +
            "    <Dependency Id=\"Microsoft.Framework.NDP\" Version=\"[4.5,)\" />\r\n" +
            "  </Dependencies>\r\n" +
            "  <Prerequisites>\r\n" +
            "    <Prerequisite Id=\"Microsoft.VisualStudio.Component.CoreEditor\" Version=\"[17.0,)\" />\r\n" +
            "  </Prerequisites>\r\n" +
            "</PackageManifest>\r\n";

        var result = VersionFileRewriter.RewriteVsixManifest(text, New);

        Assert.Contains("<Identity Id=\"InvAit.abc\" Version=\"9.9.9\"", result);
        Assert.Contains("Version=\"[17.14, 18.0)\"", result);
        Assert.Contains("Version=\"[4.5,)\"", result);
        Assert.Contains("Version=\"[17.0,)\"", result);
        Assert.Contains("<PackageManifest Version=\"2.0.0\"", result);
    }

    /// <summary>
    /// The manifest is CRLF on disk. A rule that rewrote line endings would produce a 28-line diff
    /// for a one-character change.
    /// </summary>
    [Fact]
    public void RewriteVsixManifest_PreservesCrlf()
    {
        const string text =
            "<PackageManifest>\r\n" +
            "  <Metadata>\r\n" +
            "    <Identity Id=\"InvAit.abc\" Version=\"0.1.8\" />\r\n" +
            "  </Metadata>\r\n" +
            "</PackageManifest>\r\n";

        var result = VersionFileRewriter.RewriteVsixManifest(text, New);

        Assert.Equal(text.Replace("0.1.8", New), result);
        Assert.DoesNotContain("\n", result.Replace("\r\n", string.Empty));
    }

    [Fact]
    public void RewriteVsixManifest_WithoutIdentity_Throws()
    {
        const string text = "<PackageManifest><Metadata /></PackageManifest>";

        var ex = Assert.Throws<VersionSyncException>(() => VersionFileRewriter.RewriteVsixManifest(text, New));
        Assert.Contains("Identity", ex.Message);
    }

    // ---------------------------------------------------------------------
    // AssemblyInfo.cs
    // ---------------------------------------------------------------------

    /// <summary>
    /// The template ships a COMMENTED-OUT example, <c>// [assembly: AssemblyVersion("1.0.*")]</c>.
    /// An unanchored pattern matched it as a second occurrence and refused the file as ambiguous —
    /// which is the correct outcome, and the reason the rule is anchored to the start of a line.
    /// </summary>
    [Fact]
    public void RewriteAssemblyInfo_IgnoresTheCommentedOutExample()
    {
        const string text =
            "using System.Reflection;\r\n" +
            "// [assembly: AssemblyVersion(\"1.0.*\")]\r\n" +
            "[assembly: AssemblyVersion(\"1.0.0.0\")]\r\n" +
            "[assembly: AssemblyFileVersion(\"1.0.0.0\")]\r\n";

        var result = VersionFileRewriter.RewriteAssemblyInfo(text, New);

        Assert.Contains("// [assembly: AssemblyVersion(\"1.0.*\")]", result);
        Assert.Contains("[assembly: AssemblyVersion(\"9.9.9.0\")]", result);
        Assert.Contains("[assembly: AssemblyFileVersion(\"9.9.9.0\")]", result);
    }

    /// <summary>AssemblyVersion is always four parts, so a three-part version gains a trailing .0.</summary>
    [Theory]
    [InlineData("0.1.9", "0.1.9.0")]
    [InlineData("0.1", "0.1.0.0")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    public void RewriteAssemblyInfo_PadsToFourParts(string version, string expected)
    {
        const string text =
            "[assembly: AssemblyVersion(\"1.0.0.0\")]\r\n" +
            "[assembly: AssemblyFileVersion(\"1.0.0.0\")]\r\n";

        var result = VersionFileRewriter.RewriteAssemblyInfo(text, version);

        Assert.Contains($"[assembly: AssemblyVersion(\"{expected}\")]", result);
        Assert.Contains($"[assembly: AssemblyFileVersion(\"{expected}\")]", result);
    }

    [Fact]
    public void RewriteAssemblyInfo_WithFivePartVersion_Throws()
    {
        const string text = "[assembly: AssemblyVersion(\"1.0.0.0\")]\r\n[assembly: AssemblyFileVersion(\"1.0.0.0\")]\r\n";

        var ex = Assert.Throws<VersionSyncException>(() => VersionFileRewriter.RewriteAssemblyInfo(text, "1.2.3.4.5"));
        Assert.Contains("1.2.3.4.5", ex.Message);
    }

    // ---------------------------------------------------------------------
    // package.json
    // ---------------------------------------------------------------------

    /// <summary>
    /// <c>"version"</c> appears in <c>engines</c> and in every contributes entry. Only the
    /// top-level one is the extension's version, and only the <c>.vsix</c>-suffixed script carries
    /// it — <c>invaitcode-</c> also prefixes the view id <c>invaitcode-sidebar</c>.
    /// </summary>
    [Fact]
    public void RewritePackageJson_ChangesTopLevelVersionAndTheInstallScript_Only()
    {
        const string text =
            "{\n" +
            "  \"name\": \"invaitcode\",\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"engines\": { \"vscode\": \"^1.101.0\" },\n" +
            "  \"contributes\": {\n" +
            "    \"views\": { \"invaitcode-sidebar\": [{ \"id\": \"invaitcode-sidebar\", \"name\": \"Chat\" }] },\n" +
            "    \"dependencies\": { \"version\": \"1.2.3\" }\n" +
            "  },\n" +
            "  \"scripts\": {\n" +
            "    \"installVsix\": \"code --install-extension invaitcode-0.1.5.vsix\",\n" +
            "    \"compile\": \"tsc -p ./ --noEmit\"\n" +
            "  }\n" +
            "}\n";

        var result = VersionFileRewriter.RewritePackageJson(text, New);

        Assert.Contains("  \"version\": \"9.9.9\",", result);
        Assert.Contains("invaitcode-9.9.9.vsix", result);
        Assert.Contains("\"version\": \"1.2.3\"", result);
        Assert.Contains("\"invaitcode-sidebar\"", result);
        Assert.Contains("\"id\": \"invaitcode-sidebar\"", result);
    }

    [Fact]
    public void RewritePackageJson_PreservesFormatting()
    {
        const string text =
            "{\n" +
            "  \"name\": \"invaitcode\",\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"scripts\": { \"installVsix\": \"code --install-extension invaitcode-0.1.5.vsix\" }\n" +
            "}\n";

        var result = VersionFileRewriter.RewritePackageJson(text, New);

        Assert.Equal(text.Replace("0.1.7", New).Replace("0.1.5", New), result);
    }

    /// <summary>
    /// The installVsix script carries the version too. A rule that quietly skipped it when the
    /// script was renamed would leave a stale .vsix name in the one command a user runs by hand.
    /// </summary>
    [Fact]
    public void RewritePackageJson_WithoutTheInstallScript_Throws()
    {
        const string text = "{ \"name\": \"invaitcode\", \"version\": \"0.1.7\" }";

        var ex = Assert.Throws<VersionSyncException>(() => VersionFileRewriter.RewritePackageJson(text, New));
        Assert.Contains("installVsix", ex.Message);
    }

    [Fact]
    public void RewritePackageJson_WithoutVersion_Throws()
    {
        const string text = "{ \"name\": \"invaitcode\" }";

        var ex = Assert.Throws<VersionSyncException>(() => VersionFileRewriter.RewritePackageJson(text, New));
        Assert.Contains("version", ex.Message);
    }

    // ---------------------------------------------------------------------
    // package-lock.json
    // ---------------------------------------------------------------------

    /// <summary>
    /// npm records the project's version twice — at the root and under <c>packages[""]</c> — and
    /// every dependency has its own <c>"version"</c>. A lock file whose two copies disagree with
    /// package.json makes <c>npm ci</c> fail the CI job.
    /// </summary>
    [Fact]
    public void RewritePackageLock_ChangesBothProjectCopies_LeavesDependencyVersionsAlone()
    {
        const string text =
            "{\n" +
            "  \"name\": \"invaitcode\",\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"lockfileVersion\": 3,\n" +
            "  \"packages\": {\n" +
            "    \"\": {\n" +
            "      \"name\": \"invaitcode\",\n" +
            "      \"version\": \"0.1.7\",\n" +
            "      \"license\": \"MIT\"\n" +
            "    },\n" +
            "    \"node_modules/chai\": {\n" +
            "      \"version\": \"4.5.0\"\n" +
            "    }\n" +
            "  }\n" +
            "}\n";

        var result = VersionFileRewriter.RewritePackageLock(text, New);

        Assert.Equal(2, CountOf(result, "\"version\": \"9.9.9\""));
        Assert.Contains("\"version\": \"4.5.0\"", result);
        Assert.Contains("\"lockfileVersion\": 3", result);
    }

    [Fact]
    public void RewritePackageLock_PreservesFormatting()
    {
        const string text =
            "{\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"packages\": {\n" +
            "    \"\": { \"version\": \"0.1.7\" }\n" +
            "  }\n" +
            "}\n";

        var result = VersionFileRewriter.RewritePackageLock(text, New);

        Assert.Equal(text.Replace("0.1.7", New), result);
    }

    // ---------------------------------------------------------------------
    // mcpClientRegistry.ts
    // ---------------------------------------------------------------------

    [Fact]
    public void RewriteMcpClientRegistry_ChangesTheClientImplementationVersion()
    {
        const string text =
            "        const client = new Client(\n" +
            "            { name: 'invaitcode', version: '0.1.4' },\n" +
            "            { capabilities: {} },\n" +
            "        );\n";

        var result = VersionFileRewriter.RewriteMcpClientRegistry(text, New);

        Assert.Contains("{ name: 'invaitcode', version: '9.9.9' },", result);
        Assert.DoesNotContain("0.1.4", result);
    }

    [Fact]
    public void RewriteMcpClientRegistry_WithoutTheClientInfo_Throws()
    {
        const string text = "const client = new Client({ name: 'invaitcode' }, {});";

        Assert.Throws<VersionSyncException>(() => VersionFileRewriter.RewriteMcpClientRegistry(text, New));
    }

    // ---------------------------------------------------------------------
    // Idempotency
    // ---------------------------------------------------------------------

    /// <summary>
    /// A second run must produce the same text. Otherwise every build rewrites the files, moving
    /// their timestamps and leaving a diff that says nothing.
    /// </summary>
    [Fact]
    public void EverySite_IsIdempotent()
    {
        var samples = new Dictionary<string, string>
        {
            ["InvAit/source.extension.vsixmanifest"] =
                "<PackageManifest>\r\n  <Metadata>\r\n    <Identity Id=\"InvAit.abc\" Version=\"0.1.8\" />\r\n  </Metadata>\r\n</PackageManifest>\r\n",
            ["InvAit/Properties/AssemblyInfo.cs"] =
                "[assembly: AssemblyVersion(\"1.0.0.0\")]\r\n[assembly: AssemblyFileVersion(\"1.0.0.0\")]\r\n",
            ["VSCode/package.json"] =
                "{\n  \"version\": \"0.1.7\",\n  \"scripts\": { \"installVsix\": \"code --install-extension invaitcode-0.1.5.vsix\" }\n}\n",
            ["VSCode/package-lock.json"] =
                "{\n  \"version\": \"0.1.7\",\n  \"packages\": { \"\": { \"version\": \"0.1.7\" } }\n}\n",
            ["VSCode/src/mcpClientRegistry.ts"] =
                "const client = new Client({ name: 'invaitcode', version: '0.1.4' }, {});\n",
        };

        foreach (var site in VersionFileRewriter.Sites)
        {
            var sample = samples[site.RelativePath];
            var once = site.Rewrite(sample, New);
            var twice = site.Rewrite(once, New);

            Assert.Equal(once, twice);
            Assert.NotEqual(sample, once);
        }
    }

    /// <summary>
    /// Every file the tool claims to own must actually exist in the repository — a site whose path
    /// drifted would fail the build with "file not found" only when someone bumped the version.
    /// </summary>
    [Fact]
    public void EverySite_ExistsInTheRepository()
    {
        var root = RepositoryRoot.Find();

        foreach (var site in VersionFileRewriter.Sites)
        {
            var path = Path.Combine(root, site.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(path), $"Site file not found: {site.RelativePath}");
        }
    }

    private static int CountOf(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
