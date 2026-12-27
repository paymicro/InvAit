# Post-execution UI side effects

After a successful `edit_file` or `create_file` the UI may open the file in the editor. This is a
fire-and-forget side effect: the result is already committed to the session and sent back to the
model before the open starts, so a failure to reveal the tab (e.g. the file was deleted between the
write and the open) must not cancel the edit itself.

The gate is the tool's CATEGORY, not its name: `tool is { Category: ToolCategory.WriteFiles }`. A
tool that writes files but is filed under another category never opens anything, and a test fixture
that omits `Category` gets the `ReadFiles` default and silently exercises the category gate instead
of the behaviour it claims to test.

The setting `ToolSettings.OpenFileAfterEdit` (default `true`) controls this; the checkbox lives in
the Tools tab of `SettingsDialog`. A sub-agent handler (`AfSubAgentOrchestrator`) has no `IVsBridge`
and never opens files, regardless of the setting.

The open is fired from `ToolCallHandler.ProcessToolCallsAsync` (sequential batch), after
`toolCall.Result` is assigned but before `MarkExecutionFinished`. It is NOT fired for a failed tool
call (`result.Success == false`), and NOT for a `delegate_task` call — that branch runs in the
parallel loop, which has no open step.

Tests: `UIBlazor.Tests/Services/ToolCallHandlerOpenFileAfterEditTests.cs`.
