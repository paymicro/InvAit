namespace UIBlazor.Tests.Components.ToolViews;

/// <summary>
/// Tests for <see cref="ToolCallDetails"/> — the compact header (icon, name, summary, badges) over
/// the full body. The collapse mechanics belong to <see cref="Details"/> and are covered by
/// <c>DetailsTests</c>; what is asserted here is the header SHAPE and the CONTROLLED expansion
/// contract (Expanded is applied on every render, a click is reported to OnToggle).
/// </summary>
public class ToolCallDetailsTests : BunitContext
{
    public ToolCallDetailsTests()
    {
        Services.AddRadzenComponents();
    }

    [Fact]
    public void Header_ShowsIconNameAndSummary()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Icon, "fa-solid fa-file-lines")
            .Add(p => p.Summary, "file1.cs, file2.cs:1-5")
            .AddChildContent("<div class=\"body-marker\">body</div>"));

        var header = cut.Find(".header");

        var icon = cut.Find(".tool-call-icon");
        Assert.Contains("fa-file-lines", icon.ClassList);
        Assert.Contains("Read files", header.TextContent);
        Assert.Contains("file1.cs, file2.cs:1-5", header.TextContent);
    }

    [Fact]
    public void Header_WithoutSummary_ShowsTheNameAlone()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Build")
            .AddChildContent("body"));

        Assert.Throws<ElementNotFoundException>(() => cut.Find(".tool-call-summary"));
        Assert.Contains("Build", cut.Find(".header").TextContent);
    }

    [Fact]
    public void Header_SummaryIsAlsoTheTooltip()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Summary, "a.cs, b.cs")
            .AddChildContent("body"));

        Assert.Equal("a.cs, b.cs", cut.Find(".tool-call-summary").GetAttribute("title"));
    }

    [Fact]
    public void Icon_DefaultsToTheFallback()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .AddChildContent("body"));

        Assert.Contains("fa-gear", cut.Find(".tool-call-icon").ClassList);
    }

    [Fact]
    public void StatusClass_IsAppliedToTheContainer()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.StatusClass, "pending")
            .AddChildContent("body"));

        Assert.Contains("pending", cut.Find(".tool-call-details").ClassList);
    }

    [Fact]
    public void Expanded_OpensTheBlock()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, true)
            .AddChildContent("body"));

        Assert.Contains("is-expanded", cut.Find(".tool-call-details").ClassList);
    }

    [Fact]
    public void CollapsedByDefault_WhenExpandedIsNotSet()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .AddChildContent("body"));

        Assert.DoesNotContain("is-expanded", cut.Find(".tool-call-details").ClassList);
    }

    /// <summary>
    /// The body must survive a toggle: it holds the diff, the highlight caches and the
    /// ToolTimeoutBadge subscription. Compactness here is visual, not a DOM saving.
    /// <para>
    /// The wait is what makes this bite. <c>Details</c> pins the body for
    /// <c>CollapseAnimationMs</c> (320 ms) after a collapse, so an immediate assertion passes on
    /// the pin even with <c>RenderContentWhenCollapsed="false"</c> — the lazy-body mutation would
    /// slip through. Past the window the body is either still there (this component) or gone.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Body_SurvivesACollapseExpandCycle()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, true)
            .AddChildContent("<div class=\"body-marker\">body</div>"));

        await cut.InvokeAsync(() => cut.Find(".header").Click()); // collapse

        await Task.Delay(600, TestContext.Current.CancellationToken);
        Assert.NotNull(cut.Find(".body-marker"));

        await cut.InvokeAsync(() => cut.Find(".header").Click()); // expand again
        Assert.NotNull(cut.Find(".body-marker"));
    }

    [Fact]
    public async Task ClickHeader_TogglesTheBlock()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .AddChildContent("body"));

        await cut.InvokeAsync(() => cut.Find(".header").Click());

        Assert.Contains("is-expanded", cut.Find(".tool-call-details").ClassList);
    }

    /// <summary>
    /// The expansion is CONTROLLED: a click reports the wanted state and changes nothing by itself
    /// — the caller owns the state. Without this the block would keep a second, hidden copy of the
    /// truth next to the one ToolCallBlock derives from the call.
    /// </summary>
    [Fact]
    public async Task OnToggle_ReportsTheNewState_AndTheCallerDrivesTheBlock()
    {
        bool? reported = null;
        var expanded = false;

        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, expanded)
            .Add(p => p.OnToggle, (Action<bool>)(value => reported = value))
            .AddChildContent("body"));

        await cut.InvokeAsync(() => cut.Find(".header").Click());

        Assert.True(reported);
        // nothing moved: the caller did not re-render with the new state
        Assert.DoesNotContain("is-expanded", cut.Find(".tool-call-details").ClassList);

        cut.Render(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, true)
            .Add(p => p.OnToggle, (Action<bool>)(value => reported = value)));

        Assert.Contains("is-expanded", cut.Find(".tool-call-details").ClassList);
    }

    /// <summary>
    /// Expanded is re-applied on EVERY render (unlike a Details.IsExpanded initial value), which is
    /// what lets the call's state drive the block: a pending call opens when the approval gate
    /// appears and collapses once it is answered.
    /// </summary>
    [Fact]
    public void Expanded_IsReappliedOnReRender()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, true)
            .Add(p => p.OnToggle, (Action<bool>)(_ => { }))
            .AddChildContent("body"));

        Assert.Contains("is-expanded", cut.Find(".tool-call-details").ClassList);

        cut.Render(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.Expanded, false)
            .Add(p => p.OnToggle, (Action<bool>)(_ => { })));

        Assert.DoesNotContain("is-expanded", cut.Find(".tool-call-details").ClassList);
    }

    /// <summary>
    /// Status badges live in the HEADER, not in the body: the block is collapsed while the call
    /// runs, so a badge inside the body would be invisible exactly when it matters.
    /// </summary>
    [Fact]
    public void HeaderBadges_AreRenderedInTheHeader()
    {
        var cut = Render<ToolCallDetails>(parameters => parameters
            .Add(p => p.DisplayName, "Read files")
            .Add(p => p.HeaderBadges, builder =>
            {
                builder.OpenElement(0, "span");
                builder.AddAttribute(1, "class", "badge-marker");
                builder.AddContent(2, "0:12");
                builder.CloseElement();
            })
            .AddChildContent("body"));

        var header = cut.Find(".header");
        Assert.NotNull(header.QuerySelector(".badge-marker"));
        Assert.Contains("0:12", header.TextContent);
    }
}
