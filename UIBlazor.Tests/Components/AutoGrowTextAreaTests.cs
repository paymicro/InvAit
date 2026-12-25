namespace UIBlazor.Tests.Components;

using Microsoft.AspNetCore.Components.Web;

/// <summary>
/// Tests for <see cref="AutoGrowTextArea"/> — the shared multi-line input of the UI.
/// </summary>
public class AutoGrowTextAreaTests : BunitContext
{
    #region Rendering Tests

    [Fact]
    public void ShouldRenderRealTextarea_WithSingleRow()
    {
        // Act
        var cut = Render<AutoGrowTextArea>();

        // Assert - a REAL textarea: window.handleNavigationKey reads activeElement.value and
        // selectionStart, so a div-based editor would lose Home/End in the VS host.
        var textarea = cut.Find("textarea.text-input");
        Assert.Equal("1", textarea.GetAttribute("rows"));
    }

    [Fact]
    public void ShouldRenderPlaceholder_Disabled_AndValue()
    {
        // Act
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.Placeholder, "Type here")
            .Add(p => p.Disabled, true)
            .Add(p => p.Value, "existing text"));

        // Assert
        var textarea = cut.Find("textarea.text-input");
        Assert.Equal("Type here", textarea.GetAttribute("placeholder"));
        Assert.NotNull(textarea.GetAttribute("disabled"));
        Assert.Equal("existing text", textarea.GetAttribute("value"));
    }

    [Fact]
    public void ShouldUseProvidedId_AndGenerateOneWhenOmitted()
    {
        // Arrange & Act
        var withId = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.Id, "chat-input-abc"));
        var withoutId = Render<AutoGrowTextArea>();

        // Assert - the id is what the chat input's image-paste hook hangs on
        Assert.Equal("chat-input-abc", withId.Find("textarea").GetAttribute("id"));

        // A generated id must be unique per instance: two fields sharing one would make the
        // paste hook (and any label) address the wrong element.
        var first = withoutId.Find("textarea").GetAttribute("id");
        var second = Render<AutoGrowTextArea>().Find("textarea").GetAttribute("id");
        Assert.False(string.IsNullOrEmpty(first));
        Assert.NotEqual(first, second);
    }

    [Fact]
    public void ShouldAppendExtraClass_ToTextInput()
    {
        // Act
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.Class, "subagent-interject-input"));

        // Assert
        var textarea = cut.Find("textarea");
        Assert.Contains("text-input", textarea.ClassList);
        Assert.Contains("subagent-interject-input", textarea.ClassList);
    }

    #endregion

    #region Input Tests

    [Fact]
    public async Task Typing_InvokesValueChanged_WithTheTypedText()
    {
        // Arrange
        string? received = null;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.ValueChanged, EventCallback.Factory.Create<string>(this, v => received = v)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").Input("hello"));

        // Assert
        Assert.Equal("hello", received);
    }

    [Fact]
    public async Task TypingMultiLineText_KeepsLineBreaks()
    {
        // Arrange
        string? received = null;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.ValueChanged, EventCallback.Factory.Create<string>(this, v => received = v)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").Input("line1\nline2"));

        // Assert
        Assert.Equal("line1\nline2", received);
    }

    #endregion

    #region Keyboard Tests

    [Fact]
    public async Task Enter_InvokesOnSubmit()
    {
        // Arrange
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.Equal(1, submitted);
    }

    [Fact]
    public async Task ShiftEnter_DoesNotSubmit_AndDoesNotPreventTheNewline()
    {
        // Arrange - Shift+Enter is the ONLY way to type a newline in the chat input. bUnit has no
        // browser default action, so the inserted newline itself is unobservable; what IS
        // observable is that the component neither submits nor suppresses the default.
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown(new KeyboardEventArgs { Key = "Enter", ShiftKey = true }));

        // Assert
        Assert.Equal(0, submitted);
        Assert.False(PreventDefaultOf(cut));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public async Task ModifiedEnter_DoesNotSubmit(bool ctrl, bool alt, bool meta)
    {
        // Arrange - only a BARE Enter submits; every modifier keeps the newline
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown(
            new KeyboardEventArgs { Key = "Enter", CtrlKey = ctrl, AltKey = alt, MetaKey = meta }));

        // Assert
        Assert.Equal(0, submitted);
        Assert.False(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task Enter_WithoutOnSubmit_LeavesTheNewlineAlone()
    {
        // Arrange - no submit handler: Enter is a plain newline (the default of a textarea), so
        // the component must NOT suppress the default.
        var cut = Render<AutoGrowTextArea>();

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.False(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task HandledKey_IsNotSubmitted()
    {
        // Arrange - a consumer that owns the key (autocomplete navigation) consumes it
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++))
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyDownContext>(this, ctx => ctx.Handled = true)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.Equal(0, submitted);
        Assert.True(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task HandledKey_SetBeforeAnAwait_StillSuppressesTheSubmit()
    {
        // Arrange - the documented invariant: a consumer MUST set Handled before its first
        // await, because the component decides _preventDefault as soon as the callback yields.
        // This pins that the synchronous part of the callback is enough.
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++))
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyDownContext>(this, async ctx =>
            {
                ctx.Handled = true;
                await Task.Yield();
            })));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.Equal(0, submitted);
        Assert.True(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task OnKeyDown_SeesTheEventArgs_AndCanLeaveTheKeyAlone()
    {
        // Arrange
        string? seenKey = null;
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++))
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyDownContext>(this, ctx => seenKey = ctx.Args.Key)));

        // Act - the callback does NOT set Handled, so the Enter rule still runs
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.Equal("Enter", seenKey);
        Assert.Equal(1, submitted);
    }

    [Fact]
    public async Task DisabledField_DoesNotSubmit()
    {
        // Arrange
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.Disabled, true)
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.Equal(0, submitted);
    }

    [Fact]
    public async Task HomeAndEnd_AreNotSwallowed()
    {
        // Arrange - Home/End are delivered by the VS host through window.handleNavigationKey
        // (ChatControl.OnPreviewKeyDown); the component must not claim them. A consumer callback
        // cannot prove that (it only reads Handled), so the assertion is on the flag the
        // component itself decides: Home/End must not suppress the browser default.
        var submitted = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => submitted++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Home"));
        var afterHome = PreventDefaultOf(cut);
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("End"));

        // Assert
        Assert.False(afterHome);
        Assert.False(PreventDefaultOf(cut));
        Assert.Equal(0, submitted);
    }

    #endregion

    #region PreventDefault Tests

    [Fact]
    public async Task SubmittingEnter_PreventsTheDefaultNewline()
    {
        // Arrange - Enter's default action inserts a newline the re-render does NOT take back
        // (the newline fires its own input event), so the field would hold "\n" after a send.
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => { })));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("Enter"));

        // Assert
        Assert.True(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task PlainKey_DoesNotPreventDefault()
    {
        // Arrange
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => { })));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("a"));

        // Assert
        Assert.False(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task ShiftEnter_DoesNotPreventDefault_SoTheNewlineIsInserted()
    {
        // Arrange - Shift+Enter is the ONLY way to type a newline in the chat input
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnSubmit, EventCallback.Factory.Create(this, () => { })));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea")
            .KeyDown(new KeyboardEventArgs { Key = "Enter", ShiftKey = true }));

        // Assert
        Assert.False(PreventDefaultOf(cut));
    }

    [Fact]
    public async Task HandledKey_PreventsDefault_AndTheFlagDoesNotLeakToTheNextKey()
    {
        // Arrange - a consumer that owns the key (autocomplete navigation) consumes it; the
        // flag is recomputed per keydown, so a consumed key must not swallow the next one.
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnKeyDown, EventCallback.Factory.Create<KeyDownContext>(this,
                ctx => ctx.Handled = ctx.Args.Key == "ArrowDown")));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("ArrowDown"));
        var afterHandledKey = PreventDefaultOf(cut);
        await cut.InvokeAsync(() => cut.Find("textarea").KeyDown("a"));

        // Assert
        Assert.True(afterHandledKey);
        Assert.False(PreventDefaultOf(cut));
    }

    /// <summary>
    /// The flag Blazor applies as <c>@onkeydown:preventDefault</c>. bUnit does not render it into
    /// the markup, so the field is the only observable — the runtime reads the flag after the
    /// handler call returns, which is what makes a flag set inside the handler work.
    /// </summary>
    private static bool PreventDefaultOf(IRenderedComponent<AutoGrowTextArea> cut)
        => cut.Instance._preventDefault;

    #endregion

    #region Blur Tests

    [Fact]
    public async Task Blur_InvokesOnBlur()
    {
        // Arrange
        var blurred = 0;
        var cut = Render<AutoGrowTextArea>(parameters => parameters
            .Add(p => p.OnBlur, EventCallback.Factory.Create(this, () => blurred++)));

        // Act
        await cut.InvokeAsync(() => cut.Find("textarea").Blur());

        // Assert
        Assert.Equal(1, blurred);
    }

    #endregion

    #region Focus Tests

    [Fact]
    public async Task FocusAsync_FocusesTheTextarea()
    {
        // Arrange - the chat input puts the caret back after a chip is added or removed
        var cut = Render<AutoGrowTextArea>();

        // Act
        await cut.InvokeAsync(() => cut.Instance.FocusAsync());

        // Assert - ElementReference.FocusAsync goes through the domWrapper interop
        Assert.Single(JSInterop.Invocations["Blazor._internal.domWrapper.focus"]);
    }

    #endregion
}
