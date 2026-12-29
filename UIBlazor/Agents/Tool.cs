namespace UIBlazor.Agents;

public class Tool
{
    /// <summary>
    /// Name of tool
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Display name for UI
    /// </summary>
    public string DisplayName { get; init; } = string.Empty;

    /// <summary>
    /// Icon of this tool, as a FontAwesome class list. An OVERRIDE of the category icon, not a
    /// requirement: empty means "use <see cref="ToolIcons.CategoryIcon"/> of
    /// <see cref="Category"/>". Set it only where the tool is meaningfully different from its
    /// siblings — <c>read_files</c> and <c>build</c> share a category but not a glyph.
    /// </summary>
    public string Icon { get; init; } = string.Empty;

    /// <summary>
    /// Used for native tools_calling
    /// </summary>
    public required NativeToolDefinition NativeTool { get; init; } = null!;

    /// <summary>
    /// Enabled for use
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Имя MCP сервера
    /// </summary>
    public string Server { get; set; } = string.Empty;

    /// <summary>
    /// Category for grouping tools in UI
    /// </summary>
    public ToolCategory Category { get; init; } = ToolCategory.ReadFiles;

    /// <summary>
    /// IDE types where this tool is available (e.g. "vs", "vscode").
    /// If null or empty — tool is available in all IDEs (no filtering).
    /// </summary>
    public HashSet<string>? IdeAvailable { get; init; }

    /// <summary>
    /// Function to execute the tool
    /// </summary>
    [JsonIgnore]
    public required Func<string?, CancellationToken, Task<VsToolResult>> ExecuteAsync { get; init; } = null!;

    /// <summary>
    /// Optional function to execute the tool with tool call context.
    /// Used by delegate_task to attach sub-agent data to the specific tool call.
    /// If null, <see cref="ExecuteAsync"/> is used instead.
    /// </summary>
    [JsonIgnore]
    public Func<string?, ToolCall, CancellationToken, Task<VsToolResult>>? ExecuteWithContextAsync { get; init; }
}
