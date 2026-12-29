namespace UIBlazor.Agents;

/// <summary>
/// The icon of a tool call, resolved in TWO levels: the tool's own <see cref="Tool.Icon"/> when it
/// has one, otherwise the icon of its <see cref="ToolCategory"/>.
/// <para>
/// The category icon is MANDATORY — every category has one, so a tool that says nothing about
/// itself still renders a meaningful glyph. A tool overrides it only when it is meaningfully
/// different from its siblings (<c>read_files</c> vs <c>build</c> are both
/// <see cref="ToolCategory.ReadFiles"/>), which keeps the override the exception it is meant to be
/// instead of a per-tool table that has to be kept in step with the enum.
/// </para>
/// <para>
/// FontAwesome classes, not emoji: the whole UI is themed through <c>fa-*</c> and the glyph has to
/// inherit the header colour.
/// </para>
/// </summary>
public static class ToolIcons
{
    /// <summary>Icon of a tool that is not registered (unknown name, removed MCP server).</summary>
    public const string Fallback = "fa-solid fa-gear";

    /// <summary>
    /// Icon of a category. Total by construction: the <c>_</c> arm means a category added to the
    /// enum renders the fallback instead of a blank header, and
    /// <c>ToolIconsTests.EveryCategory_HasItsOwnIcon</c> fails until it gets a real one.
    /// </summary>
    public static string CategoryIcon(ToolCategory category) => category switch
    {
        ToolCategory.ReadFiles => "fa-solid fa-magnifying-glass",
        ToolCategory.WriteFiles => "fa-solid fa-pen-to-square",
        ToolCategory.DeleteFiles => "fa-solid fa-trash",
        ToolCategory.Execution => "fa-solid fa-terminal",
        ToolCategory.ModeSwitch => "fa-solid fa-shuffle",
        ToolCategory.SubAgent => "fa-solid fa-robot",
        ToolCategory.Mcp => "fa-solid fa-plug",
        _ => Fallback
    };

    /// <summary>
    /// Icon of a tool: its own override when it has one, the category icon otherwise.
    /// A <c>null</c> tool (the name is not registered) has no category to fall back to.
    /// </summary>
    public static string ForTool(Tool? tool)
    {
        if (tool is null)
            return Fallback;

        return string.IsNullOrWhiteSpace(tool.Icon) ? CategoryIcon(tool.Category) : tool.Icon;
    }

    /// <summary>Icon of a tool by name — the one call the views make.</summary>
    public static string ForName(IToolManager toolManager, string toolName)
        => ForTool(toolManager.GetTool(toolName));
}
