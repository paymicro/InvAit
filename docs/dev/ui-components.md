# Shared UI components

The one multi-line input of the UI, the keydown contract it hands its consumers, and how a consumer's
scoped sheet reaches it.

Owner of this topic: any change to `UIBlazor/Components/AutoGrowTextArea.razor`, its scoped sheet,
`UIBlazor/Components/KeyDownContext.cs`, or a `::deep` rule aimed at the component belongs here in the
SAME change.

## One multi-line input

`UIBlazor/Components/AutoGrowTextArea.razor` is THE multi-line input of the UI: a real
`<textarea rows="1">` that grows with its content (`field-sizing: content` in
`AutoGrowTextArea.razor.css`), submits on Enter and inserts a newline on Shift+Enter. Only a BARE Enter
submits — `IsSubmitKey` requires `Key == "Enter"` with Shift, Ctrl, Alt and Meta false; with no
`OnSubmit` delegate Enter is a plain newline.

| Consumer | What it hangs on the field |
|----------|---------------------------|
| `AiChatInput.razor` | `Id` (the image-paste JS hook), `OnKeyDown` (hint navigation, Escape), `OnSubmit`, `OnBlur` |
| `ToolViews/SubAgentView.razor` | the interject input: `Class="subagent-interject-input"`, `OnKeyDown` (Escape), `OnSubmit` |
| `ToolViews/ToolAskOptions.razor` | the free-form answer in its `RadzenTemplateForm` |

A consumer that owns a key gets a `KeyDownContext` and **must set `Handled` BEFORE its first await**:
`OnKeyDownAsync` reads `context.Handled` synchronously to decide the browser default, awaits the
callback, and only then decides the submit — so a `Handled` set after an await suppresses the submit
but NOT the default. Pinned by
`AutoGrowTextAreaTests.HandledKey_SetBeforeAnAwait_StillSuppressesTheSubmit`.

## Why a real textarea

The VS host intercepts Home and End before WebView2 sees them: a competing `TabControl` swallows those
keys. `ChatControl.OnPreviewKeyDown` (`InvAit/ToolWindows/ChatControl.xaml.cs`) marks the WPF event
handled and calls `window.handleNavigationKey` through `ExecuteScriptAsync`; that script
(`UIBlazor/wwwroot/js/app.js`) reads `document.activeElement.value` and `selectionStart`. A div-based
editor would silently lose Home/End in the VS host. Tests: `ShouldRenderRealTextarea_WithSingleRow`,
`HomeAndEnd_AreNotSwallowed`.

## The preventDefault flag is recomputed on every keydown

`internal bool _preventDefault` is what Blazor applies as `@onkeydown:preventDefault`. It exists
because Enter's DEFAULT action inserts a newline the re-render after a submit does not take back (the
newline fires its own input event). The runtime reads the flag AFTER the handler returns — handler
first, `preventDefault` second — so a flag set before the first await governs THIS keydown. It is
assigned unconditionally on every keydown (`_preventDefault = context.Handled || submitKey`): a flag
left `true` would swallow the NEXT keystroke.

```mermaid
flowchart LR
    A[keydown] --> B[callback to first await]
    B --> C[flag from context Handled]
    C --> D[await callback]
    D --> E{Handled or no submit key}
    E -->|yes| F[no submit]
    E -->|no| G[OnSubmit]
```

The field is `internal` for the tests — bUnit does not render it. Tests:
`SubmittingEnter_PreventsTheDefaultNewline`, `ShiftEnter_DoesNotPreventDefault_SoTheNewlineIsInserted`,
`HandledKey_PreventsDefault_AndTheFlagDoesNotLeakToTheNextKey`.

## Scoped CSS reaches a child through deep

`.text-input` lives in `AutoGrowTextArea.razor.css`. It used to sit in `AiChatInput.razor.css`, which
is scoped — the rule reached only `AiChatInput`'s own markup, so the class a second consumer put on
its field was dead weight. Scoping still applies here, so a consumer reaches the element through
`::deep` (the scope attribute lands on the ancestor, not the descendant):
`.subagent-interject ::deep .subagent-interject-input` in `SubAgentView.razor.css`.

The ONE exception is the unscoped global sheet `UIBlazor/wwwroot/css/app.css`, where a plain class
selector outranks the scoped attribute selector: `.tool-ask-custom textarea.text-input` overrides the
shared `width: 100%`, which would push the send button out of the row.

## What is not this component

No component hand-writes a `<textarea>`. Four other multi-line fields are `RadzenTextArea`, outside
this convention — settings and dialogs, no Enter-to-submit flow: `ChatMessageView.razor` (message
edit), `Settings/BashPatternTestRun.razor`, `Settings/SettingsDialog.razor` (extra payload),
`Settings/SystemPromptSettings.razor`.

## Links

- What a render costs: [cost-model.md](render-performance/cost-model.md)
- Index: [README.md](README.md)
