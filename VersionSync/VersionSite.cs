namespace VersionSync;

/// <summary>One file the version is written into, plus the rule that rewrites it.</summary>
/// <param name="RelativePath">Path from the repository root, with forward slashes.</param>
/// <param name="What">How the site is named in an error message.</param>
/// <param name="Rewrite">Pure text → text; throws <see cref="VersionSyncException"/> when the rule no longer applies.</param>
public sealed record VersionSite(string RelativePath, string What, Func<string, string, string> Rewrite);
