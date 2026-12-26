using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace VersionSync;

/// <summary>One file the version is written into, plus the rule that rewrites it.</summary>
/// <param name="RelativePath">Path from the repository root, with forward slashes.</param>
/// <param name="What">How the site is named in an error message.</param>
/// <param name="Rewrite">Pure text → text; throws <see cref="VersionSyncException"/> when the rule no longer applies.</param>
public sealed record VersionSite(string RelativePath, string What, Func<string, string, string> Rewrite);

/// <summary>
/// The rewrite rules, as pure text → text functions so they can be tested without touching disk.
///
/// Every rule is a SPLICE, never a re-serialisation: the value's source span is located and only
/// those characters are replaced. Writing a file back through a serialiser would reformat it —
/// indentation, key order, trailing newline — turning a one-character version bump into a
/// thousands-of-lines diff, and on package-lock.json npm rewrites the file back on the next
/// install so the churn would never settle.
///
/// Every rule also VERIFIES its own result by re-parsing, and throws when the pattern matches zero
/// or several times. A rule that goes dead must fail the build: the alternative is a green build
/// shipping a VSIX with the previous release's number, which is the failure this tool exists to
/// remove.
/// </summary>
public static class VersionFileRewriter
{
    /// <summary>
    /// The files that carry the version. Order is the order changes are reported in.
    /// </summary>
    public static readonly VersionSite[] Sites =
    {
        new("InvAit/source.extension.vsixmanifest", "source.extension.vsixmanifest: <Identity Version>", RewriteVsixManifest),
        new("InvAit/Properties/AssemblyInfo.cs", "AssemblyInfo.cs: AssemblyVersion/AssemblyFileVersion", RewriteAssemblyInfo),
        new("VSCode/package.json", "package.json: \"version\" and the installVsix script", RewritePackageJson),
        new("VSCode/package-lock.json", "package-lock.json: root and packages[\"\"] \"version\"", RewritePackageLock),
        new("VSCode/src/mcpClientRegistry.ts", "mcpClientRegistry.ts: MCP client implementation version", RewriteMcpClientRegistry),
    };

    // The manifest carries FOUR Version attributes: Identity, InstallationTarget, Dependency and
    // Prerequisite — the last three are version RANGES ("[17.14, 18.0)"). A bare Version="..." pattern
    // would rewrite whichever came first and leave the Identity stale.
    private static readonly Regex IdentityVersion = new(
        "(<Identity\\b[^>]*?\\bVersion=\")([^\"]*)(\")",
        RegexOptions.Compiled);

    // Anchored at the start of a line: the template's own comments carry a commented-out
    // `// [assembly: AssemblyVersion("1.0.*")]` example, which is not an attribute. A pattern
    // without the anchor matched it too and the rule refused the file as ambiguous.
    private static readonly Regex AssemblyVersionAttribute = new(
        "^(\\s*\\[assembly:\\s*AssemblyVersion\\(\")([^\"]*)(\"\\)\\])",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex AssemblyFileVersionAttribute = new(
        "^(\\s*\\[assembly:\\s*AssemblyFileVersion\\(\")([^\"]*)(\"\\)\\])",
        RegexOptions.Compiled | RegexOptions.Multiline);

    // Anchored on the ".vsix" tail on purpose: "invaitcode-" also prefixes the view id
    // "invaitcode-sidebar" and its contributes key, which are names, not versions.
    private static readonly Regex InstallVsixScript = new(
        "(invaitcode-)(\\d+(?:\\.\\d+)*)(\\.vsix)",
        RegexOptions.Compiled);

    private static readonly Regex McpClientInfo = new(
        "(name:\\s*'invaitcode',\\s*version:\\s*')([^']*)(')",
        RegexOptions.Compiled);

    public static string RewriteVsixManifest(string text, string version)
    {
        var result = ReplaceExactlyOne(
            text,
            IdentityVersion,
            m => m.Groups[1].Value + version + m.Groups[3].Value,
            "source.extension.vsixmanifest: <Identity Version>");

        VerifyManifest(result, version);
        return result;
    }

    public static string RewriteAssemblyInfo(string text, string version)
    {
        var fourPart = ToFourPart(version);

        var result = ReplaceExactlyOne(
            text,
            AssemblyVersionAttribute,
            m => m.Groups[1].Value + fourPart + m.Groups[3].Value,
            "AssemblyInfo.cs: AssemblyVersion");

        result = ReplaceExactlyOne(
            result,
            AssemblyFileVersionAttribute,
            m => m.Groups[1].Value + fourPart + m.Groups[3].Value,
            "AssemblyInfo.cs: AssemblyFileVersion");

        return result;
    }

    public static string RewritePackageJson(string text, string version)
    {
        var result = ReplaceJsonString(text, new[] { "version" }, version, "package.json: \"version\"");

        result = ReplaceExactlyOne(
            result,
            InstallVsixScript,
            m => m.Groups[1].Value + version + m.Groups[3].Value,
            "package.json: installVsix script");

        VerifyPackageJson(result, version);
        return result;
    }

    public static string RewritePackageLock(string text, string version)
    {
        var result = ReplaceJsonString(text, new[] { "version" }, version, "package-lock.json: root \"version\"");

        // npm records the project's own version twice: at the root and under packages[""]. A lock
        // file whose two copies disagree with package.json makes `npm ci` fail the CI job.
        result = ReplaceJsonString(
            result,
            new[] { "packages", "", "version" },
            version,
            "package-lock.json: packages[\"\"] \"version\"");

        return result;
    }

    public static string RewriteMcpClientRegistry(string text, string version)
    {
        return ReplaceExactlyOne(
            text,
            McpClientInfo,
            m => m.Groups[1].Value + version + m.Groups[3].Value,
            "mcpClientRegistry.ts: MCP client implementation version");
    }

    /// <summary>
    /// Replaces the string value at <paramref name="path"/> by splicing its source span. Returns the
    /// text unchanged when the value already matches, so a second run writes nothing.
    /// </summary>
    private static string ReplaceJsonString(string text, string[] path, string version, string what)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            throw new VersionSyncException($"{what}: the file is not valid JSON ({ex.Message}).");
        }

        using (doc)
        {
            var current = ReadJsonString(doc, path);
            if (current is null)
            {
                throw new VersionSyncException(
                    $"{what}: no string value at {FormatPath(path)}. The file changed shape — fix the rule in VersionSync/VersionFileRewriter.cs rather than the version by hand.");
            }

            if (current == version)
            {
                return text;
            }
        }

        if (!JsonValueSpan.TryFind(text, path, out var start, out var length))
        {
            throw new VersionSyncException($"{what}: the value was read but its source span could not be located.");
        }

        return string.Concat(text.AsSpan(0, start), version, text.AsSpan(start + length));
    }

    private static string? ReadJsonString(JsonDocument doc, string[] path)
    {
        var element = doc.RootElement;
        foreach (var key in path)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(key, out var next))
            {
                return null;
            }
            element = next;
        }

        return element.ValueKind == JsonValueKind.String ? element.GetString() : null;
    }

    private static string FormatPath(string[] path)
    {
        return string.Join(".", path.Select(p => p.Length == 0 ? "\"\"" : p));
    }

    private static string ReplaceExactlyOne(string text, Regex pattern, Func<Match, string> replacement, string what)
    {
        var matches = pattern.Matches(text);
        if (matches.Count == 0)
        {
            throw new VersionSyncException(
                $"{what}: the pattern no longer matches. The file changed shape — fix the rule in VersionSync/VersionFileRewriter.cs rather than the version by hand.");
        }

        if (matches.Count > 1)
        {
            throw new VersionSyncException(
                $"{what}: the pattern matched {matches.Count} times, expected exactly one. Refusing to guess which one is the version.");
        }

        return pattern.Replace(text, m => replacement(m), 1);
    }

    private static void VerifyManifest(string text, string version)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Parse(text);
        }
        catch (XmlException ex)
        {
            throw new VersionSyncException($"source.extension.vsixmanifest: the rewritten file is not valid XML ({ex.Message}).");
        }

        var identity = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Identity");
        if (identity is null)
        {
            throw new VersionSyncException("source.extension.vsixmanifest: no <Identity> element after the rewrite.");
        }

        var actual = (string?)identity.Attribute("Version");
        if (actual != version)
        {
            throw new VersionSyncException(
                $"source.extension.vsixmanifest: after the rewrite <Identity Version> is \"{actual}\", expected \"{version}\".");
        }
    }

    private static void VerifyPackageJson(string text, string version)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var actual = ReadJsonString(doc, new[] { "version" });
            if (actual != version)
            {
                throw new VersionSyncException(
                    $"package.json: after the rewrite \"version\" is \"{actual}\", expected \"{version}\".");
            }
        }
        catch (JsonException ex)
        {
            throw new VersionSyncException($"package.json: the rewritten file is not valid JSON ({ex.Message}).");
        }
    }

    /// <summary>
    /// AssemblyVersion is always four parts, so a three-part <c>Constants.Version</c> gains a
    /// trailing <c>.0</c>.
    /// </summary>
    private static string ToFourPart(string version)
    {
        return version.Split('.').Length switch
        {
            2 => version + ".0.0",
            3 => version + ".0",
            4 => version,
            _ => throw new VersionSyncException(
                $"Constants.Version \"{version}\" is not a 2-, 3- or 4-part version, so it cannot become an assembly version."),
        };
    }
}
