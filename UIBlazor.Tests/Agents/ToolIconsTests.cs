namespace UIBlazor.Tests.Agents;

/// <summary>
/// Tests for <see cref="ToolIcons"/>: the two-level icon lookup (tool override, else category).
/// </summary>
public class ToolIconsTests
{
    /// <summary>
    /// Every category MUST have an icon of its own. The loop over the enum is the point: a category
    /// added later fails here instead of rendering the gear fallback in every header that uses it.
    /// The uniqueness check is the second half — two categories sharing a glyph would make the
    /// header useless for telling them apart.
    /// </summary>
    [Fact]
    public void EveryCategory_HasItsOwnIcon()
    {
        var icons = new Dictionary<string, ToolCategory>();

        foreach (var category in Enum.GetValues<ToolCategory>())
        {
            var icon = ToolIcons.CategoryIcon(category);

            Assert.False(string.IsNullOrWhiteSpace(icon), $"{category} has no icon");
            Assert.Contains("fa-", icon);
            Assert.NotEqual(ToolIcons.Fallback, icon);
            Assert.False(icons.TryGetValue(icon, out var takenBy),
                $"{category} shares its icon with {takenBy}");
            icons[icon] = category;
        }
    }

    [Fact]
    public void ForTool_PrefersTheToolOwnIcon()
    {
        var tool = CreateTool(ToolCategory.ReadFiles, "fa-solid fa-hammer");

        Assert.Equal("fa-solid fa-hammer", ToolIcons.ForTool(tool));
    }

    [Fact]
    public void ForTool_FallsBackToTheCategoryIcon_WhenTheToolHasNoIcon()
    {
        var tool = CreateTool(ToolCategory.Execution, icon: string.Empty);

        Assert.Equal(ToolIcons.CategoryIcon(ToolCategory.Execution), ToolIcons.ForTool(tool));
    }

    [Fact]
    public void ForTool_WhitespaceIcon_IsTreatedAsNoIcon()
    {
        var tool = CreateTool(ToolCategory.Mcp, icon: "   ");

        Assert.Equal(ToolIcons.CategoryIcon(ToolCategory.Mcp), ToolIcons.ForTool(tool));
    }

    [Fact]
    public void ForTool_UnknownTool_RendersTheFallback()
    {
        Assert.Equal(ToolIcons.Fallback, ToolIcons.ForTool(null));
    }

    [Fact]
    public void ForName_ResolvesThroughTheToolManager()
    {
        var toolManager = new Mock<IToolManager>();
        toolManager.Setup(x => x.GetTool(BuiltInToolEnum.Bash))
            .Returns(CreateTool(ToolCategory.Execution, icon: string.Empty));

        Assert.Equal(ToolIcons.CategoryIcon(ToolCategory.Execution),
            ToolIcons.ForName(toolManager.Object, BuiltInToolEnum.Bash));
    }

    [Fact]
    public void ForName_UnregisteredName_RendersTheFallback()
    {
        var toolManager = new Mock<IToolManager>();

        Assert.Equal(ToolIcons.Fallback, ToolIcons.ForName(toolManager.Object, "some_unknown_tool"));
    }

    private static Tool CreateTool(ToolCategory category, string icon) => new()
    {
        Name = "test_tool",
        DisplayName = "Test Tool",
        Icon = icon,
        Category = category,
        NativeTool = new NativeToolDefinition
        {
            Function = new NativeToolFunction
            {
                Name = "test_tool",
                Description = "test",
                Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
            }
        },
        ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult())
    };
}
