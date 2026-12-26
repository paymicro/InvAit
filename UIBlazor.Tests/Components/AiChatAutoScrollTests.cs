using Microsoft.JSInterop.Infrastructure;

namespace UIBlazor.Tests.Components;

/// <summary>
/// The one-shot "pin to the bottom when the transcript becomes scrollable" watcher.
/// <para>
/// The observation lives in <c>app.js</c> and is not reachable from bUnit; what these tests pin
/// down is the contract: arm once the transcript is on screen, re-arm on a setting toggle, ignore
/// other settings, detach on dispose - and never attach while the recent-sessions picker fills the
/// container (it shares <c>.rz-chat-messages</c>, so an armed watcher would scroll the SESSIONS
/// LIST and record <c>hasScroll = true</c> for it, spending the transcript's one hop).
/// </para>
/// </summary>
public class AiChatAutoScrollTests : AiChatTestsBase
{
    /// <summary>
    /// Records every <c>watchChatOverflow</c> call. The list is LIVE, so project it with
    /// <see cref="EnabledFlags"/> at assertion time - copying it up front freezes it at zero.
    /// </summary>
    private List<object?[]> CaptureAutoScrollWatchCalls() => CaptureJsVoidCalls("watchChatOverflow");

    /// <summary>The <c>enabled</c> argument of each captured <c>watchChatOverflow</c> call.</summary>
    private static List<bool> EnabledFlags(List<object?[]> calls)
        => [.. calls.Select(args => (bool)args[0]!)];

    /// <summary>
    /// Puts the transcript on screen: the fixture's session starts empty, and an empty session
    /// shows the picker, where the watcher is deliberately NOT armed.
    /// </summary>
    private void ShowTranscript() => Session.AddMessage(new VisualChatMessage
    {
        Role = ChatMessageRole.User,
        Content = "hello"
    });

    /// <summary>
    /// Raises the event a session switch raises. A first message reaches the same render through
    /// <c>InvokeAsync(StateHasChanged)</c> instead; either way the render is what is under test.
    /// </summary>
    private Task RaiseSessionChangedAsync(IRenderedComponent<AiChat> cut) =>
        cut.InvokeAsync(() => MockChatService.Raise(
            x => x.SessionChanged += null,
            new PropertyChangedEventArgs(nameof(ConversationSession))));

    /// <summary>
    /// Records the <c>setChatHandler</c> call. It is invoked WITHOUT a token, so it binds to the
    /// two-argument <c>InvokeAsync&lt;IJSVoidResult&gt;(string, object?[])</c> overload, which
    /// <see cref="CaptureJsVoidCalls"/> (the CancellationToken one) never sees.
    /// </summary>
    private List<object?[]> CaptureSetChatHandlerCalls()
    {
        var calls = new List<object?[]>();
        MockJsRuntime
            .Setup(js => js.InvokeAsync<IJSVoidResult>("setChatHandler", It.IsAny<object?[]>()))
            .Callback<string, object?[]>((_, args) => calls.Add(args))
            .Returns(ValueTask.FromResult<IJSVoidResult>(null!));
        return calls;
    }

    /// <summary>
    /// Waits until the first render's pipeline has run: <c>setChatHandler</c> is its FIRST JS call,
    /// so its arrival means everything after it was reached - which is what makes a NEGATIVE
    /// assertion mean something instead of passing before that render.
    /// </summary>
    private async Task WaitForFirstRenderPipelineAsync(List<object?[]> handlerCalls)
    {
        await WaitUntilAsync(() => handlerCalls.Count == 1);

        // The arm decision follows in the same continuation; a settle keeps the negative assertion
        // from racing it.
        await Task.Delay(50);
    }

    /// <summary>
    /// A negative assertion is only worth something if the pipeline that WOULD have armed the
    /// watcher really ran: drive that render and wait for the positive signal.
    /// </summary>
    private async Task AssertPipelineIsLiveAsync(IRenderedComponent<AiChat> cut, List<object?[]> calls)
    {
        ShowTranscript();
        cut.Render();
        await WaitUntilAsync(() => calls.Count == 1);
    }

    [Fact]
    public async Task AutoScrollWatch_ArmedOnFirstRender_WithCurrentSetting()
    {
        // Arrange
        ShowTranscript();
        var calls = CaptureAutoScrollWatchCalls();

        // Act
        Render<AiChat>();
        await WaitUntilAsync(() => calls.Count > 0);

        // Assert - armed exactly once, with the setting's value (enabled by default).
        Assert.Equal([true], EnabledFlags(calls));
    }

    [Fact]
    public async Task AutoScrollWatch_NotArmed_WhileRecentSessionsPickerIsShown()
    {
        // Arrange - the session is empty, so the picker fills the container the watcher targets.
        var calls = CaptureAutoScrollWatchCalls();
        var handlerCalls = CaptureSetChatHandlerCalls();

        // Act
        var cut = Render<AiChat>();
        await cut.WaitForAssertionAsync(() => Assert.NotNull(cut.Find(".recent-sessions-picker-stub")));
        await WaitForFirstRenderPipelineAsync(handlerCalls);

        // Assert - not armed at all: a watcher here would scroll the sessions list.
        Assert.Empty(calls);
        await AssertPipelineIsLiveAsync(cut, calls);
    }

    [Fact]
    public async Task AutoScrollWatch_Armed_WhenFirstMessageAppears()
    {
        // Arrange - the chat opens on the picker, so the watcher starts detached.
        var calls = CaptureAutoScrollWatchCalls();
        var cut = Render<AiChat>();
        await cut.WaitForAssertionAsync(() => Assert.NotNull(cut.Find(".recent-sessions-picker-stub")));
        Assert.Empty(calls);

        // Act - the user sends the first message: the transcript replaces the picker.
        ShowTranscript();
        await RaiseSessionChangedAsync(cut);

        // Assert - armed fresh and ONCE: an arm during the picker phase would show as a second call.
        await WaitUntilAsync(() => calls.Count == 1);
        Assert.Equal([true], EnabledFlags(calls));
    }

    [Fact]
    public async Task AutoScrollWatch_Detached_WhenSessionBecomesEmpty()
    {
        // Arrange - a transcript is on screen and the watcher is armed.
        ShowTranscript();
        var watchCalls = CaptureAutoScrollWatchCalls();
        var stopCalls = CaptureJsVoidCalls("stopChatOverflowWatch");
        var cut = Render<AiChat>();
        await WaitUntilAsync(() => watchCalls.Count == 1);
        Assert.Empty(stopCalls);

        // Act - the session is emptied (new session / deleted messages): the picker comes back.
        Session.RemoveMessage(Session.GetMessagesSnapshot()[0].Id);
        await RaiseSessionChangedAsync(cut);

        // Assert - DETACHED, not merely disabled: the recorded hasScroll must be dropped, or the next
        // session inherits the picker's measurement and loses its hop.
        await WaitUntilAsync(() => stopCalls.Count == 1);
    }

    [Fact]
    public async Task AutoScrollWatch_Rearmed_WhenSettingIsToggled()
    {
        // Arrange
        ShowTranscript();
        var calls = CaptureAutoScrollWatchCalls();
        var cut = Render<AiChat>();
        await WaitUntilAsync(() => calls.Count == 1);

        // Act - the user unchecks the option in Settings.
        await cut.InvokeAsync(() =>
        {
            CommonOptions.AutoScrollOnOverflow = false;
            return Task.CompletedTask;
        });

        // Assert - the SAME watcher is re-armed with the new value; the chat is not restarted.
        await WaitUntilAsync(() => calls.Count == 2);
        Assert.Equal([true, false], EnabledFlags(calls));
    }

    [Fact]
    public async Task AutoScrollWatch_IgnoresUnrelatedSettings()
    {
        // Arrange
        ShowTranscript();
        var calls = CaptureAutoScrollWatchCalls();
        var cut = Render<AiChat>();
        await WaitUntilAsync(() => calls.Count == 1);

        // Act - a different Misc setting changes.
        await cut.InvokeAsync(() =>
        {
            CommonOptions.ShowMessageTimings = false;
            return Task.CompletedTask;
        });

        // Assert - no re-arm: the JS hop would be pure noise.
        Assert.Single(calls);
    }

    [Fact]
    public async Task AutoScrollWatch_SettingToggleIgnored_WhilePickerIsShown()
    {
        // Arrange - the picker is on screen, so nothing is armed.
        var calls = CaptureAutoScrollWatchCalls();
        var handlerCalls = CaptureSetChatHandlerCalls();
        var cut = Render<AiChat>();
        await cut.WaitForAssertionAsync(() => Assert.NotNull(cut.Find(".recent-sessions-picker-stub")));
        await WaitForFirstRenderPipelineAsync(handlerCalls);

        // Act - the user toggles the option before sending anything.
        await cut.InvokeAsync(() =>
        {
            CommonOptions.AutoScrollOnOverflow = false;
            return Task.CompletedTask;
        });
        await Task.Delay(50, TestContext.Current.CancellationToken);

        // Assert - no arm: the value is read at the next arm, and arming here would attach the
        // watcher to the sessions list.
        Assert.Empty(calls);
        await AssertPipelineIsLiveAsync(cut, calls);
    }

    [Fact]
    public async Task AutoScrollWatch_SettingToggledWhilePickerIsShown_IsUsedAtTheNextArm()
    {
        // Arrange - the picker is on screen and the user turns the option OFF.
        var calls = CaptureAutoScrollWatchCalls();
        var cut = Render<AiChat>();
        await cut.WaitForAssertionAsync(() => Assert.NotNull(cut.Find(".recent-sessions-picker-stub")));
        await cut.InvokeAsync(() =>
        {
            CommonOptions.AutoScrollOnOverflow = false;
            return Task.CompletedTask;
        });

        // Act - the transcript appears.
        ShowTranscript();
        await RaiseSessionChangedAsync(cut);

        // Assert - the ignored toggle was not DROPPED: the arm reads the value at call time.
        await WaitUntilAsync(() => calls.Count == 1);
        Assert.Equal([false], EnabledFlags(calls));
    }

    [Fact]
    public async Task AutoScrollWatch_RetriedOnNextRender_WhenTheBridgeRefusedTheArm()
    {
        // Arrange - the JS bridge throws on the first watchChatOverflow call.
        var attempts = 0;
        MockJsRuntime
            .Setup(js => js.InvokeAsync<IJSVoidResult>("watchChatOverflow", It.IsAny<CancellationToken>(), It.IsAny<object?[]>()))
            .Returns((string _, CancellationToken _, object?[] _) =>
            {
                attempts++;
                return attempts == 1
                    ? ValueTask.FromException<IJSVoidResult>(new JSException("bridge is not ready"))
                    : ValueTask.FromResult<IJSVoidResult>(null!);
            });

        ShowTranscript();
        var cut = Render<AiChat>();
        await WaitUntilAsync(() => attempts == 1);

        // Act - the next render.
        cut.Render();

        // Assert - the mirror was NOT flipped by the failed call, so the next render retries.
        await WaitUntilAsync(() => attempts == 2);
    }

    [Fact]
    public async Task AutoScrollWatch_StoppedOnDispose()
    {
        // Arrange - the observers leak on every WebView reload if left attached. DisposeComponentsAsync
        // disposes the context's components; Dispose() on the fragment releases only the fragment.
        ShowTranscript();
        var stopCalls = CaptureJsVoidCalls("stopChatOverflowWatch");

        Render<AiChat>();

        // Act
        await DisposeComponentsAsync();

        // Assert
        await WaitUntilAsync(() => stopCalls.Count == 1);
    }
}
