namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="FirstTokenWaitBadge"/>.
/// <para>
/// The badge only represents the wait stamped on <see cref="VisualChatMessage"/> by
/// <c>CreateStreaming</c>: it is shown while the bubble is EMPTY and streaming, counts UP from
/// <see cref="VisualChatMessage.FirstTokenWaitStartedAtUtc"/> and disappears as soon as the first
/// payload lands (or the turn stops streaming).
/// </para>
/// </summary>
public class FirstTokenWaitBadgeTests : BunitContext
{
    public FirstTokenWaitBadgeTests()
    {
        Services.AddRadzenComponents();
    }

    /// <summary>An empty streaming bubble whose request went out <paramref name="agoMs"/> ms ago.</summary>
    private static VisualChatMessage CreateWaiting(double agoMs)
    {
        var message = VisualChatMessage.CreateStreaming();
        message.FirstTokenWaitStartedAtUtc = DateTime.UtcNow.AddMilliseconds(-agoMs);
        return message;
    }

    [Fact]
    public void EmptyStreamingBubble_ShowsElapsedWait()
    {
        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, CreateWaiting(7_000)));

        Assert.NotEmpty(cut.FindAll(".first-token-wait-badge"));
        Assert.Contains("0:07", cut.Markup);
    }

    [Fact]
    public void FirstPayloadArrived_BadgeHidden()
    {
        // The whole point of the badge: it ends with the wait. As soon as the bubble carries text
        // the streaming dots and the timings badges take over.
        var message = CreateWaiting(5_000);
        message.Content = "Hello";

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
        Assert.Equal(string.Empty, cut.Markup.Trim());
    }

    [Fact]
    public void ReasoningOnlyPayload_BadgeHidden()
    {
        // Reasoning counts as payload (the same rule the wire filter and HasPayload use): the model
        // is answering, the wait is over.
        var message = CreateWaiting(5_000);
        message.ReasoningContent = "thinking";

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
    }

    [Fact]
    public void ToolCallsPayload_BadgeHidden()
    {
        var message = CreateWaiting(5_000);
        message.ToolCalls = [new ToolCall { Id = "call-1", Function = new ToolCallFunction { Name = "bash" } }];

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
    }

    [Fact]
    public void NotStreaming_BadgeHidden()
    {
        // A closed turn (cancelled, failed, finished) has no wait to report.
        var message = CreateWaiting(5_000);
        message.IsStreaming = false;

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
    }

    [Fact]
    public void Retrying_BadgeHidden()
    {
        // The retry countdown is already on screen for the same wait; two clocks counting it would
        // contradict each other.
        var message = CreateWaiting(5_000);
        message.RetryCountdown = 3;
        message.RetryAttempt = 1;
        message.MaxRetryAttempts = 3;

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
    }

    [Fact]
    public void NoStamp_BadgeHidden()
    {
        // A message that was never created by CreateStreaming has nothing to measure from.
        var message = new VisualChatMessage { Role = ChatMessageRole.Assistant, IsStreaming = true };

        var cut = Render<FirstTokenWaitBadge>(parameters => parameters
            .Add(p => p.Message, message));

        Assert.Empty(cut.FindAll(".rz-badge"));
    }
}
