namespace UIBlazor.Tests.Components.ToolViews;

/// <summary>
/// Tests for <see cref="ToolCallSummary"/> — the one-line description a collapsed tool call shows
/// in its header. Every case is driven through the RAW arguments string, because that is what the
/// view has: the payload may be partial (mid-stream) or malformed, and neither may throw.
/// </summary>
public class ToolCallSummaryTests
{
    #region read_files

    [Fact]
    public void ReadFiles_ListsPathsAndRanges()
    {
        var args = """
            {"files":[{"path":"file1.cs","startLine":null,"lineCount":null},
                      {"path":"file2.cs","startLine":1,"lineCount":5}]}
            """;

        Assert.Equal("file1.cs, file2.cs:1-5", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void ReadFiles_StartOnly_PrintsAnOpenRange()
    {
        var args = """{"files":[{"path":"a.cs","startLine":10,"lineCount":null}]}""";

        Assert.Equal("a.cs:10-", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    /// <summary>
    /// The shape a real ranged read produces: BOTH bounds present, start above 1. It is the only
    /// case that reaches the <c>start + count - 1</c> arm — the other three range tests each leave
    /// one bound out.
    /// </summary>
    [Fact]
    public void ReadFiles_StartAndCount_PrintsTheClosedRange()
    {
        var args = """{"files":[{"path":"a.cs","startLine":10,"lineCount":5}]}""";

        Assert.Equal("a.cs:10-14", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void ReadFiles_CountOnly_StartsAtOne()
    {
        var args = """{"files":[{"path":"a.cs","startLine":null,"lineCount":5}]}""";

        Assert.Equal("a.cs:1-5", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    /// <summary>
    /// null, -1, 0 and 1 all mean "from the top" — the same normalisation the host applies in
    /// ReadFilesPayload.TryParse. Printing a range for them would claim a slice that was not asked
    /// for.
    /// </summary>
    [Theory]
    [InlineData("null")]
    [InlineData("-1")]
    [InlineData("0")]
    [InlineData("1")]
    public void ReadFiles_StartThatMeansTheTop_PrintsNoRange(string startLine)
    {
        var args = $$"""{"files":[{"path":"a.cs","startLine":{{startLine}},"lineCount":null}]}""";

        Assert.Equal("a.cs", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void ReadFiles_MoreThanThreeEntries_CountsTheRest()
    {
        var args = """
            {"files":[{"path":"a.cs"},{"path":"b.cs"},{"path":"c.cs"},{"path":"d.cs"},{"path":"e.cs"}]}
            """;

        Assert.Equal("a.cs, b.cs, c.cs +2", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void ReadFiles_EntriesWithoutAPath_AreSkipped()
    {
        var args = """{"files":[{"path":""},{"path":"b.cs"}]}""";

        Assert.Equal("b.cs", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    #endregion

    #region File tools

    [Fact]
    public void EditFile_ShowsThePathAndTheEditCount()
    {
        var args = """
            {"filePath":"src/App.cs","edits":[{"oldStr":"a","newStr":"b"},{"oldStr":"c","newStr":"d"}]}
            """;

        Assert.Equal("src/App.cs (2 edits)", ToolCallSummary.Build(BuiltInToolEnum.EditFile, args));
    }

    [Fact]
    public void EditFile_SingleEdit_UsesTheSingular()
    {
        var args = """{"filePath":"src/App.cs","edits":[{"oldStr":"a","newStr":"b"}]}""";

        Assert.Equal("src/App.cs (1 edit)", ToolCallSummary.Build(BuiltInToolEnum.EditFile, args));
    }

    [Fact]
    public void EditFile_WithoutEdits_ShowsThePathAlone()
    {
        var args = """{"filePath":"src/App.cs"}""";

        Assert.Equal("src/App.cs", ToolCallSummary.Build(BuiltInToolEnum.EditFile, args));
    }

    [Fact]
    public void CreateFile_ShowsThePathAndTheMode()
    {
        var args = """{"filePath":"a.txt","content":"x","mode":"append"}""";

        Assert.Equal("a.txt (append)", ToolCallSummary.Build(BuiltInToolEnum.CreateFile, args));
    }

    [Fact]
    public void CreateFile_WithoutMode_ShowsThePathAlone()
    {
        var args = """{"filePath":"a.txt","content":"x"}""";

        Assert.Equal("a.txt", ToolCallSummary.Build(BuiltInToolEnum.CreateFile, args));
    }

    [Fact]
    public void DeleteFile_ShowsThePath()
    {
        Assert.Equal("old.cs", ToolCallSummary.Build(BuiltInToolEnum.DeleteFile, """{"path":"old.cs"}"""));
    }

    [Fact]
    public void Dir_MarksARecursiveListing()
    {
        Assert.Equal("src (recursive)",
            ToolCallSummary.Build(BuiltInToolEnum.Dir, """{"path":"src","recursive":true}"""));
        Assert.Equal("src", ToolCallSummary.Build(BuiltInToolEnum.Dir, """{"path":"src","recursive":false}"""));
    }

    #endregion

    #region Bash

    [Fact]
    public void Bash_PrefersTheModelDescription()
    {
        var args = """{"command":"git status","description":"Показать состояние"}""";

        Assert.Equal("Показать состояние", ToolCallSummary.Build(BuiltInToolEnum.Bash, args));
    }

    /// <summary>
    /// Old sessions and providers without strict mode carry no description. The command's FIRST
    /// line is the fallback — a multi-line script has no place in a single-line header.
    /// </summary>
    [Fact]
    public void Bash_WithoutDescription_FallsBackToTheFirstCommandLine()
    {
        var args = """{"command":"echo one\necho two"}""";

        Assert.Equal("echo one", ToolCallSummary.Build(BuiltInToolEnum.Bash, args));
    }

    #endregion

    #region Search and navigation

    [Fact]
    public void Grep_ShowsTheRegex()
    {
        Assert.Equal("TODO", ToolCallSummary.Build(BuiltInToolEnum.Grep, """{"regex":"TODO","maxMatches":50}"""));
    }

    [Fact]
    public void SearchFiles_ShowsTheRegex()
    {
        Assert.Equal(".*\\.cs$", ToolCallSummary.Build(BuiltInToolEnum.SearchFiles, """{"regex":".*\\.cs$"}"""));
    }

    [Theory]
    [InlineData(BuiltInToolEnum.FindDeclarations)]
    [InlineData(BuiltInToolEnum.FindReferences)]
    public void SymbolTools_ShowTheSymbol(string toolName)
    {
        Assert.Equal("ToolCallBlock", ToolCallSummary.Build(toolName, """{"symbol":"ToolCallBlock"}"""));
    }

    #endregion

    #region Other built-ins

    [Fact]
    public void AskUser_ShowsTheQuestion()
    {
        var args = """{"question":"Which file?","options":["a","b"]}""";

        Assert.Equal("Which file?", ToolCallSummary.Build(BasicEnum.AskUser, args));
    }

    [Fact]
    public void SwitchMode_ShowsTheTargetMode()
    {
        Assert.Equal("Agent", ToolCallSummary.Build(BasicEnum.SwitchMode, """{"mode":"Agent"}"""));
    }

    [Fact]
    public void ReadSkillContent_ShowsSkillAndFile()
    {
        Assert.Equal("my-skill/references/api.md",
            ToolCallSummary.Build(BasicEnum.ReadSkillContent,
                """{"skillName":"my-skill","fileName":"references/api.md"}"""));
    }

    [Fact]
    public void ReadSkillContent_WithoutFile_ShowsTheSkillAlone()
    {
        Assert.Equal("my-skill",
            ToolCallSummary.Build(BasicEnum.ReadSkillContent, """{"skillName":"my-skill","fileName":""}"""));
    }

    [Fact]
    public void DelegateTask_ListsTheTasks()
    {
        var args = """{"tasks":[{"task":"first task"},{"task":"second task"}]}""";

        Assert.Equal("first task, second task", ToolCallSummary.Build(BuiltInToolEnum.DelegateTask, args));
    }

    [Fact]
    public void DelegateTask_LegacySingleTaskShape()
    {
        Assert.Equal("only task", ToolCallSummary.Build(BuiltInToolEnum.DelegateTask, """{"task":"only task"}"""));
    }

    [Fact]
    public void GitLog_ShowsTheCommitCount()
    {
        Assert.Equal("10", ToolCallSummary.Build(BuiltInToolEnum.GitLog, """{"number":10}"""));
    }

    #endregion

    #region MCP and unknown tools

    /// <summary>
    /// An MCP tool's arguments are the MCP tool's OWN schema, so the first string argument is the
    /// first string field the model sent — not the <c>mcp_call_tool</c> envelope (that one is built
    /// inside <c>ToolManager</c> and never reaches the view).
    /// </summary>
    [Fact]
    public void McpTool_ShowsTheFirstStringArgument()
    {
        Assert.Equal("a.cs", ToolCallSummary.Build("mcp__fs__read", """{"path":"a.cs"}"""));
    }

    [Fact]
    public void McpTool_SkipsNonStringArguments()
    {
        var args = """{"count":3,"flag":true,"path":"a.cs"}""";

        Assert.Equal("a.cs", ToolCallSummary.Build("mcp__fs__read", args));
    }

    /// <summary>
    /// An MCP argument can be a whole document. It goes through the same bound as every other
    /// value — the CSS ellipsis hides a long header visually, but the string and the title
    /// attribute would still carry the whole payload.
    /// </summary>
    [Fact]
    public void McpTool_LongValueIsBounded()
    {
        var args = $$"""{"content":"{{new string('a', 500)}}"}""";

        Assert.Equal(81, ToolCallSummary.Build("mcp__fs__write", args).Length);
    }

    [Fact]
    public void UnknownTool_WithoutStringArguments_ShowsNothing()
    {
        Assert.Equal(string.Empty, ToolCallSummary.Build("some_unknown_tool", """{"count":3}"""));
    }

    #endregion

    #region Degenerate input

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{}")]
    [InlineData("not json at all")]
    public void DegenerateArguments_YieldAnEmptySummary(string args)
    {
        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    /// <summary>
    /// Mid-stream the payload is a PARTIAL JSON object. The repair path must already yield a
    /// readable prefix — the header is what the user watches while the call is being written.
    /// </summary>
    [Fact]
    public void PartialArguments_StillYieldAPrefix()
    {
        var args = """{"files":[{"path":"file1.cs","startLine":1,"lineCount":5},{"path":"file2.cs" """;

        Assert.Equal("file1.cs:1-5, file2.cs", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void WrongArgumentTypes_DoNotThrow()
    {
        // `files` is an object, `startLine` a string: the host would refuse this call, and the
        // header must still render instead of taking the block (and its approval buttons) down.
        var args = """{"files":{"path":"a.cs"},"startLine":"nope"}""";

        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void LongValue_IsCutToASingleLine()
    {
        var longPath = new string('a', 200);
        var args = $$"""{"path":"{{longPath}}"}""";

        var summary = ToolCallSummary.Build(BuiltInToolEnum.DeleteFile, args);

        Assert.Equal(81, summary.Length);
        Assert.EndsWith("…", summary);
    }

    /// <summary>
    /// The newline half of the rule. <c>Bash</c> splits its own command, so only a tool that reads
    /// a plain value guards the cut in <c>Bound</c>.
    /// </summary>
    [Fact]
    public void ValueWithANewline_IsCutToItsFirstLine()
    {
        var args = """{"path":"first.cs\nsecond.cs"}""";

        Assert.Equal("first.cs", ToolCallSummary.Build(BuiltInToolEnum.DeleteFile, args));
    }

    /// <summary>
    /// The cut must not split a surrogate pair: a lone high surrogate is not valid UTF-16 and the
    /// browser renders it as a replacement character — an emoji in a path would come out as
    /// garbage instead of an ellipsis.
    /// <para>
    /// The input is chosen so the cut lands ON a high surrogate: <c>"a"</c> + 40 emoji is 81
    /// UTF-16 units, so unit 79 (the 80th, where the cut falls) is the HIGH half of the 40th emoji.
    /// 41 emoji would put a LOW surrogate there and the guard would never fire — the test would
    /// pass with the guard deleted.
    /// </para>
    /// </summary>
    [Fact]
    public void Cut_NeverSplitsASurrogatePair()
    {
        var path = "a" + string.Concat(Enumerable.Repeat("😀", 40));
        var args = $$"""{"path":"{{path}}"}""";

        var summary = ToolCallSummary.Build(BuiltInToolEnum.DeleteFile, args);

        Assert.EndsWith("…", summary);
        // The guard backs the cut off by one, so the emoji before the ellipsis is whole.
        Assert.Equal(80, summary.Length);
        Assert.False(char.IsHighSurrogate(summary[^2]), "the cut left a lone high surrogate");
    }

    [Theory]
    [InlineData(80, 80)]
    [InlineData(81, 81)]
    public void ValueAtTheBoundary_IsCutOnlyWhenItExceedsTheLimit(int length, int expectedLength)
    {
        var args = $$"""{"path":"{{new string('a', length)}}"}""";

        Assert.Equal(expectedLength, ToolCallSummary.Build(BuiltInToolEnum.DeleteFile, args).Length);
    }

    [Theory]
    [InlineData(3, "a.cs, b.cs, c.cs")]
    [InlineData(4, "a.cs, b.cs, c.cs +1")]
    public void ReadFiles_AtTheEntryBoundary_CountsOnlyWhatIsLeftOut(int count, string expected)
    {
        var files = string.Join(",", Enumerable.Range(0, count).Select(i => $"{{\"path\":\"{(char)('a' + i)}.cs\"}}"));
        var args = $$"""{"files":[{{files}}]}""";

        Assert.Equal(expected, ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    /// <summary>
    /// A suffix is only appended to a value that exists — otherwise the header reads
    /// <c>" (append)"</c>, a separator over nothing.
    /// </summary>
    [Fact]
    public void Suffixes_AreNotAppendedToAnEmptyValue()
    {
        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.CreateFile, """{"mode":"append"}"""));
        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.Dir, """{"recursive":true}"""));
        Assert.Equal(string.Empty,
            ToolCallSummary.Build(BasicEnum.ReadSkillContent, """{"fileName":"a.md"}"""));
    }

    /// <summary>
    /// The arguments are re-serialised from the model's OWN spelling, so <c>FilePath</c> must read
    /// the same as <c>filePath</c> — the diff view already reads them case-insensitively, and two
    /// readers of one payload must not disagree.
    /// </summary>
    [Fact]
    public void ArgumentNames_AreMatchedCaseInsensitively()
    {
        var args = """{"FilePath":"src/App.cs","Edits":[{"OldStr":"a","NewStr":"b"}]}""";

        Assert.Equal("src/App.cs (1 edit)", ToolCallSummary.Build(BuiltInToolEnum.EditFile, args));
    }

    [Fact]
    public void ReadFiles_EntriesThatAreNotObjects_AreSkipped()
    {
        var args = """{"files":["a.cs",null,{"path":"b.cs"}]}""";

        Assert.Equal("b.cs", ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, args));
    }

    [Fact]
    public void ReadFiles_NonArrayFiles_YieldAnEmptySummary()
    {
        Assert.Equal(string.Empty,
            ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, """{"files":{"path":"a.cs"}}"""));
    }

    /// <summary>
    /// The host ACCEPTS <c>"recursive":"yes"</c> and performs the call, so a header that read it
    /// strictly would describe a different call than the one that ran.
    /// </summary>
    [Fact]
    public void Dir_ReadsTheHostsOwnBooleanTolerance()
    {
        Assert.Equal("src (recursive)",
            ToolCallSummary.Build(BuiltInToolEnum.Dir, """{"path":"src","recursive":"yes"}"""));
    }

    [Fact]
    public void NonObjectRoot_YieldsAnEmptySummary()
    {
        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, "[]"));
        Assert.Equal(string.Empty, ToolCallSummary.Build(BuiltInToolEnum.ReadFiles, "null"));
    }

    #endregion
}
