using UIBlazor.Services.Settings;

namespace UIBlazor.Components.Chat;

/// <summary>
/// Lazy presentation preparation of a message: tool display names and the initial "show more"
/// state.
/// <para>
/// All of it used to run over the WHOLE history when a session was loaded. With 500 messages the
/// preparation was a measurable part of the freeze that made WebView2 report
/// <c>RenderProcessUnresponsive</c>. It is now done for the messages the window actually
/// materialises (see <see cref="MessageWindowPolicy"/>) and is idempotent, so a message revealed
/// later is prepared on its first render.
/// </para>
/// </summary>
public static class MessagePresentation
{
    /// <summary>
    /// Prepares a message for rendering. Every step is guarded, so calling it on an
    /// already-prepared message costs a field read.
    /// </summary>
    /// <param name="message">Message about to enter the DOM.</param>
    /// <param name="toolManager">Used to resolve a persisted tool result back to its display name.</param>
    public static void Prepare(VisualChatMessage message, IToolManager? toolManager = null)
    {
        if (message.IsTechnical)
            return;

        // A collapsed/expanded bubble: long messages open collapsed ("Show more"). A plan always
        // opens expanded - the whole point of the message is that the user reads it, and the
        // action that starts the implementation sits right under it.
        message.IsExpanded = message.IsPlan || IsShortMessage(message.Content);

        if (message.ToolCalls is not { Count: > 0 } toolCalls || toolManager is null)
            return;

        // ToolResult.DisplayName is [JsonIgnore]: after a reload it is empty and the result header
        // would render blank. Resolved here instead of over the whole history at load time.
        foreach (var toolCall in toolCalls)
        {
            var result = toolCall.Result;
            if (result is null || !string.IsNullOrEmpty(result.DisplayName))
                continue;

            result.DisplayName = ToolResult.GetDisplayName(
                result.Success, toolManager.GetTool(result.Name)?.DisplayName ?? result.Name);
        }
    }

    /// <summary>
    /// A short message opens expanded; a long one starts collapsed behind "Show more".
    /// </summary>
    public static bool IsShortMessage(string? content)
        => string.IsNullOrEmpty(content) || (content.Length < 1000 && content.Count(c => c == '\n') < 15);
}
