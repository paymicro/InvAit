using McpHost;

namespace ToolCore.Tests;

/// <summary>
/// The registry's two channels are the HOST's output: the default writes to <c>Console</c>,
/// so every spawned server of an integration test printed a <c>[registry] …</c> line into the
/// test run. Tests pass no-op delegates instead; the production default stays <c>Console</c>.
/// </summary>
internal static class QuietMcpClientRegistry
{
    public static McpClientRegistry Create(Action<string>? log = null, Action<string>? logError = null)
        => new(log ?? (static _ => { }), logError ?? (static _ => { }));
}
