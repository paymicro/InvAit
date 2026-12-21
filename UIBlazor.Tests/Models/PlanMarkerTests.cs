namespace UIBlazor.Tests.Models;

/// <summary>
/// Tests for <see cref="PlanMarker"/> - the ONE place that knows the shape of the plan marker.
/// </summary>
public class PlanMarkerTests
{
    [Fact]
    public void IsPresent_TrueForCanonicalMarker()
    {
        Assert.True(PlanMarker.IsPresent("1. Step one\n\n<implementPlan />"));
    }

    [Fact]
    public void IsPresent_IsCaseInsensitive()
    {
        // The model is not a compiler: a differently cased marker is the same signal.
        Assert.True(PlanMarker.IsPresent("<IMPLEMENTPLAN />"));
        Assert.True(PlanMarker.IsPresent("1. Step\n\n<implementplan/>"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1. Step one\n2. Step two")]
    [InlineData("<plan>1. Step one</plan>")]
    public void IsPresent_FalseWithoutMarker(string? content)
    {
        Assert.False(PlanMarker.IsPresent(content));
    }

    [Fact]
    public void Strip_RemovesMarkerAndTrailingWhitespace()
    {
        Assert.Equal("1. Step one\n2. Step two", PlanMarker.Strip("1. Step one\n2. Step two\n\n<implementPlan />"));
    }

    [Fact]
    public void Strip_RemovesMarkerInTheMiddle()
    {
        Assert.Equal("before\nafter", PlanMarker.Strip("before\n<implementPlan />\nafter"));
    }

    [Fact]
    public void Strip_RemovesEveryMarker()
    {
        Assert.Equal("text", PlanMarker.Strip("<implementPlan />text<implementPlan />"));
    }

    [Fact]
    public void Strip_ReturnsSameInstanceWithoutMarker()
    {
        // The common case must not allocate on every render pass.
        const string content = "plain answer";

        Assert.Same(content, PlanMarker.Strip(content));
    }

    [Fact]
    public void Strip_KeepsIncompleteMarkerOnceTheStreamIsOver()
    {
        // After the stream the half-written text IS what the model sent, so it is shown.
        Assert.Equal("1. Step\n\n<implement", PlanMarker.Strip("1. Step\n\n<implement"));
    }

    [Fact]
    public void Strip_DropsIncompleteMarkerWhileStreaming()
    {
        // While streaming the marker may be cut by the chunk boundary: it must not flash as text.
        Assert.Equal("1. Step", PlanMarker.Strip("1. Step\n\n<implement", dropIncompleteTail: true));
    }

    [Fact]
    public void Strip_DropsIncompleteTailEvenAfterACompleteMarkerWasRemoved()
    {
        // The partial marker is at the very END, after a complete one: both must go.
        Assert.Equal("text", PlanMarker.Strip("text\n<implementPlan />\n<impl", dropIncompleteTail: true));
    }

    [Fact]
    public void Strip_DoesNotEatALoneAngleBracketWhileStreaming()
    {
        // A trailing '<' is real text ("1. if a <") far more often than a marker cut at 1 char.
        Assert.Equal("1. if a <", PlanMarker.Strip("1. if a <", dropIncompleteTail: true));
    }

    [Fact]
    public void Strip_RemovesTheIndentationOfAMarkerOwnLine()
    {
        // The marker's line goes away entirely - leaving its indentation glued onto the next line
        // would be a visible artifact of a UI signal.
        Assert.Equal("a\nb", PlanMarker.Strip("a\n    <implementPlan />\nb"));
    }

    [Fact]
    public void Strip_HandlesCrLfLineEndings()
    {
        Assert.Equal("text", PlanMarker.Strip("text\r\n<implementPlan />\r\n"));
    }

    [Fact]
    public void Strip_KeepsProseThatMerelyStartsWithThePrefix()
    {
        // "<implementPlan is written and > done" is prose, not a marker: eating up to the next '>'
        // would silently delete a sentence.
        Assert.Equal("the tag <implementPlan is written and > done",
            PlanMarker.Strip("the tag <implementPlan is written and > done"));
    }

    [Fact]
    public void Strip_KeepsThePrefixWhenItIsNotAMarker()
    {
        Assert.Equal("<implementPlan is not a tag", PlanMarker.Strip("<implementPlan is not a tag"));
    }

    [Fact]
    public void Strip_AcceptsMarkerWithoutSpaceOrSlash()
    {
        // The model is not a compiler: <implementPlan> and <implementPlan/> are the same signal.
        Assert.Equal("text", PlanMarker.Strip("text\n<implementPlan>"));
        Assert.Equal("text", PlanMarker.Strip("text\n<implementPlan/>"));
    }

    [Fact]
    public void Strip_HandlesNullAndEmpty()
    {
        Assert.Equal(string.Empty, PlanMarker.Strip(null));
        Assert.Equal(string.Empty, PlanMarker.Strip(string.Empty));
    }
}
