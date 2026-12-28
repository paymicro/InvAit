using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Radzen;
using UIBlazor.Components.Chat;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    private bool IsLoading { get; set; }

    /// <summary>Windowed transcript of the main session (head / archive plaque / tail).</summary>
    private MessageListView? _messageList;

    private DotNetObjectReference<AiChat>? _dotNetRef;

    private CancellationTokenSource _cts = new();

    private bool _callSettings;

    /// <summary>
    /// True while the agent loop is running (its whole turn loop, the mid-run compression gate
    /// included), false outside it (idle, a manual <c>/compress</c>, the tail of a run). Gates
    /// interjects: a user message sent while it is true is answered by the loop at the next turn
    /// boundary; when it is false nothing is left to pick the message up, so it is queued.
    /// </summary>
    private bool _acceptInterjects;

    /// <summary>
    /// True while ANY compression runs, including the invisible ones (mid-run gate): the summary
    /// stream is swallowed by the loop, so without this flag the UI shows a silently frozen run.
    /// </summary>
    private bool _isCompressing;

    /// <summary>
    /// A manual /compress typed while a run was streaming. Draining it at the end of the run
    /// (instead of cancelling the run or dropping the command) is why the command survives a
    /// stream at all - the old dispatcher returned on IsLoading and swallowed it silently.
    /// </summary>
    private bool _compressQueued;

    /// <summary>
    /// A user message sent while nothing could answer it (a manual compression in flight, or
    /// the tail of a run). The message itself is already in the session history: this flag only
    /// remembers that a run must be started to answer it once the busy operation ends.
    /// </summary>
    private bool _messageQueued;

    /// <summary>True while <see cref="DrainQueuedWorkAsync"/> owns the queue.</summary>
    private bool _draining;

    [Inject] private NotificationService NotificationService { get; set; } = null!;
    [Inject] private DialogService DialogService { get; set; } = null!;
    [Inject] private IChatService ChatService { get; set; } = null!;
    [Inject] private IToolManager ToolManager { get; set; } = null!;
    [Inject] private IProfileManager ProfileManager { get; set; } = null!;
    [Inject] private ICommonSettingsProvider CommonSettingsProvider { get; set; } = null!;
    [Inject] private IVsBridge VsBridge { get; set; } = null!;
    [Inject] private IJSRuntime JsRuntime { get; set; } = null!;
    [Inject] private ILogger<AiChat> Logger { get; set; } = null!;
    [Inject] private IRetryHandler RetryHandler { get; set; } = null!;
    [Inject] private IToolCallHandler ToolCallHandler { get; set; } = null!;
    [Inject] private ISubAgentExecutor SubAgentExecutor { get; set; } = null!;
    [Inject] private ISkillService SkillService { get; set; } = null!;
    [Inject] private UiErrorLogger UiErrorLogger { get; set; } = null!;

    public async Task NewSessionAsync()
    {
        // A run in flight pins its session; swapping mid-run would scatter turns across two
        // sessions. Autosave keeps the current one safe, so blocking here loses nothing.
        if (IsLoading)
            return;

        await ChatService.NewSessionAsync();
        await InvokeAsync(StateHasChanged);
    }
}
