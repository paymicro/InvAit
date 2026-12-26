namespace VersionSync;

/// <summary>
/// A file no longer has the shape the rewrite rule was written for, or the rewrite did not land.
///
/// This is deliberately an exception and not a warning: the tool exists so that a version bump is
/// ONE edit. If a rule goes dead and the tool shrugs, the build stays green while the VSIX carries
/// the previous release's number — the exact failure the tool was written to remove.
/// </summary>
public sealed class VersionSyncException : Exception
{
    public VersionSyncException(string message) : base(message)
    {
    }
}
