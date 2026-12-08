namespace UIBlazor.Tests.Agents;

public partial class InternalExecutorTests
{
    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithValidMode_ReturnsSuccess()
    {
        // Arrange
        var args = "{ \"mode\": \"Agent\" }";

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        Assert.Contains("Agent", result.Result);
        Assert.Contains("successfully", result.Result);
        Assert.Equal(AppMode.Agent, _session.Mode);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithChatMode_ReturnsSuccess()
    {
        // Arrange
        _session.Mode = AppMode.Agent; // Start with different mode
        var args = JsonSerializer.Serialize(new { mode = "Chat" });

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        Assert.Contains("Chat", result.Result);
        Assert.Equal(AppMode.Chat, _session.Mode);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithPlanMode_ReturnsSuccess()
    {
        // Arrange
        var args = JsonSerializer.Serialize(new { mode = "Plan" });

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        Assert.Contains("Plan", result.Result);
        Assert.Equal(AppMode.Plan, _session.Mode);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithCaseInsensitiveMode_ReturnsSuccess()
    {
        // Arrange
        var args = JsonSerializer.Serialize(new { mode = "AGENT" });

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.True(result.Success);
        Assert.Equal(AppMode.Agent, _session.Mode);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithInvalidMode_ReturnsFailure()
    {
        // Arrange
        var args = JsonSerializer.Serialize(new { mode = "InvalidMode" });

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Not supported mode", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithNullArgs_ReturnsFailure()
    {
        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, null, CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Not supported mode", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithEmptyArgs_ReturnsFailure()
    {
        // Arrange
        var args = JsonSerializer.Serialize(new Dictionary<string, object>());

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Not supported mode", result.ErrorMessage);
    }

    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithWrongParamName_ReturnsFailure()
    {
        // Arrange
        var args = JsonSerializer.Serialize(new { wrongParam = "Agent" });

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Not supported mode", result.ErrorMessage);
    }

    /// <summary>
    /// `"mode": null` must be a REFUSAL, not a crash.
    /// <para>
    /// The dictionary used to hold `""` for a JSON null, so `.ToString()` happened to work. Now that
    /// null is preserved (a null must survive the history rebuild — see
    /// <c>JsonUtils.ConvertJsonElement</c>), an unguarded call throws a <c>NullReferenceException</c>
    /// out of a tool body, which surfaces as a broken turn instead of a sentence the model can act on.
    /// </para>
    /// <para>
    /// What this guards is the GUARD, not the fold: with the old `""` the same refusal came out, and
    /// with the fixed fold but no `?.` it throws. Both halves are needed for it to be green.
    /// </para>
    /// </summary>
    [Fact]
    public async Task ExecuteToolAsync_SwitchMode_WithNullMode_RefusesInsteadOfThrowing()
    {
        // Arrange
        var args = """{ "mode": null }""";

        // Act
        var result = await _executor.ExecuteToolAsync(BasicEnum.SwitchMode, args, CancellationToken.None);

        // Assert
        Assert.False(result.Success);
        Assert.Equal("Not supported mode", result.ErrorMessage);
    }
}
