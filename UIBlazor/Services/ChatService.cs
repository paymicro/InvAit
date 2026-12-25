using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;

namespace UIBlazor.Services;

public class ChatService(
    HttpClient httpClient,
    IProfileManager profileManager,
    ISystemPromptBuilder systemPromptBuilder,
    ILocalStorageService localStorage,
    ISessionStore sessionStore,
    ILogger<IChatService> logger,
    IToolManager toolManager,
    IContentFilter contentFilter,
    ICommonSettingsProvider commonSettingsProvider,
    IContextService contextService
    ) : IChatService
{
    /// <summary>Tool results longer than this are stubbed out of history during compression
    /// ( "~4000 chars ≈ 1K tokens"); the full result no longer fits the compressed context.</summary>
    private const int CompressedToolResultThreshold = 4000;

    // LLM gateway: a SINGLE-SHOT IChatClient call with no automatic tool execution and no
    // hidden turn loop. The turn cycle lives in the caller (AiChat / AfSubAgentOrchestrator),
    // which calls this gateway once per turn and executes the tools in between.
    private readonly AfCompletionsAdapter _afAdapter =
        new(() => profileManager.ActiveProfile, httpClient, () => commonSettingsProvider.Current.HttpTimeoutSec);

    private ICompletionsGateway? _compressionGatewayOverride;
    private ICompletionsGateway? _chatGatewayOverride;

    /// <summary>
    /// Gateway used by context compression (single-shot, no tools). Defaults to
    /// <see cref="_afAdapter"/>; tests substitute a deterministic summary stream.
    /// </summary>
    internal ICompletionsGateway CompressionGateway
    {
        get => _compressionGatewayOverride ?? _afAdapter;
        set => _compressionGatewayOverride = value;
    }

    /// <summary>
    /// Gateway used by the per-turn chat seam (<see cref="GetTurnCompletionsAsync"/>). Defaults
    /// to <see cref="_afAdapter"/>; tests substitute a scripted stream to observe the request
    /// the seam builds without a transport.
    /// </summary>
    internal ICompletionsGateway ChatGateway
    {
        get => _chatGatewayOverride ?? _afAdapter;
        set => _chatGatewayOverride = value;
    }

    public ConnectionProfile Options => profileManager.ActiveProfile;

    /// <summary>
    /// Подписка на события после создания экземпляра
    /// </summary>
    public void Initialize() => EnsureWired();

    private bool _wired;

    /// <summary>
    /// Idempotent one-time wiring of the invariants that must never depend on app startup order:
    /// the autosave of the current session. Called from <see cref="Initialize"/> and lazily from
    /// the <see cref="Session"/> getter, so a host that skips Initialize cannot silently lose
    /// persistence.
    /// </summary>
    private void EnsureWired()
    {
        if (_wired)
            return;
        _wired = true;

        Session.PropertyChanged -= SessionPropertyChanged;
        Session.PropertyChanged += SessionPropertyChanged;
        AttachAutosave(Session);

        // Воркспейс: контекст IDE приходит ПОСЛЕ ui_ready, поэтому штамповать его в момент
        // создания сессии нельзя — только по приходу контекста (и один раз, пока сессия пуста).
        contextService.OnContextChanged -= OnIdeContextChanged;
        contextService.OnContextChanged += OnIdeContextChanged;
        _lastWorkspaceKey = WorkspacePath.ComparisonKey(CurrentWorkspace);
        StampWorkspace(Session);
    }

    public ConversationSession Session
    {
        get
        {
            // Lazy guarantee: the persistence and mode-refresh invariants are wired even if the
            // host never called Initialize (idempotent, single bool check on a hot path).
            EnsureWired();
            return field;
        }
        private set
        {
            if (field == value)
                return;
            field?.PropertyChanged -= SessionPropertyChanged;
            field = value;
            field?.PropertyChanged += SessionPropertyChanged;
            AttachAutosave(field);
            StampWorkspace(field);
            SessionChanged?.Invoke(field, new PropertyChangedEventArgs(nameof(ConversationSession)));
        }
    } = CreateNewSession();

    public event PropertyChangedEventHandler? SessionChanged;

    private void SessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => SessionChanged?.Invoke(sender, e);

    // ── Workspace ──────────────────────────────────────────────────────────
    // Папка, в которой идёт работа. Источник — VsContext.SolutionPath (папка решения в VS,
    // workspaceRoot в VS Code), а НЕ поле текущей сессии: иначе подсветка в списке врала бы
    // после смены решения.

    /// <inheritdoc />
    public string CurrentWorkspace => WorkspacePath.Normalize(contextService.CurrentContext?.SolutionPath);

    /// <inheritdoc />
    public event Action? WorkspaceChanged;

    /// <summary>
    /// Ключ сравнения последнего значения <see cref="CurrentWorkspace"/>, о котором уже
    /// оповестили. Именно КЛЮЧ, а не сам путь: тот же каталог приходит с разными
    /// разделителями (<c>C:\Repo</c> и <c>C:/Repo</c>), и сравнение по написанию поднимало бы
    /// событие на каждый такой пуш.
    /// </summary>
    private string _lastWorkspaceKey = string.Empty;

    /// <summary>
    /// Штампует воркспейс в ПУСТУЮ сессию. Три гейта, и все три — часть правила:
    /// (1) поле уже заполнено — заморожено; (2) в сессии есть сообщения — работа началась без
    /// папки, переписывать историю задним числом нельзя; (3) контекста ещё нет (VS без
    /// открытого решения) — штамповать нечем.
    /// <para>
    /// <c>Changed</c> намеренно НЕ поднимается: контекст пушится на каждое переключение
    /// документа, а пустая сессия в файл всё равно не пишется — значение уезжает вместе с первым
    /// сообщением и его автозейвом.
    /// </para>
    /// </summary>
    private void StampWorkspace(ConversationSession? session)
    {
        if (session is null)
            return;
        if (!string.IsNullOrEmpty(session.Workspace))
            return;
        if (session.GetMessageCount() > 0)
            return;

        var workspace = CurrentWorkspace;
        if (workspace.Length == 0)
            return;

        session.Workspace = workspace;
    }

    private void OnIdeContextChanged()
    {
        StampWorkspace(Session);

        var workspaceKey = WorkspacePath.ComparisonKey(CurrentWorkspace);
        if (string.Equals(workspaceKey, _lastWorkspaceKey, StringComparison.Ordinal))
            return;

        _lastWorkspaceKey = workspaceKey;
        WorkspaceChanged?.Invoke();
    }

    // ── Autosave ───────────────────────────────────────────────────────────
    // Saving is an invariant of the session model, not a duty of every caller:
    // ConversationSession raises Changed on structural mutations and this pump persists them.
    // Callers never *have* to remember SaveSessionAsync — forgetting it can no longer lose work.
    //
    // Guarantees:
    //  - burst coalescing: many mutations within AutosaveDelay produce ONE write;
    //  - writes are serialized (host interop must not interleave);
    //  - a failed write is logged and retried by the next mutation/explicit flush;
    //  - SaveSessionAsync() flushes immediately (explicit "persist now" hook).

    private readonly object _autosaveSync = new();
    private readonly HashSet<ConversationSession> _dirtySessions = [];
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private CancellationTokenSource? _autosaveDebounce;
    private ConversationSession? _autosaveAttached;

    /// <summary>Debounce window before a scheduled autosave write. Tests set it to zero.</summary>
    internal TimeSpan AutosaveDelay { get; set; } = TimeSpan.FromMilliseconds(750);

    /// <summary>
    /// Subscribes the autosave pump to <paramref name="session"/>. Only the current session is
    /// attached: callers persist the previous one explicitly before swapping, and a swap is
    /// blocked while an agent run is in flight (the run pins its session).
    /// </summary>
    private void AttachAutosave(ConversationSession? session)
    {
        if (session is null || ReferenceEquals(_autosaveAttached, session))
            return;

        if (_autosaveAttached is not null)
            _autosaveAttached.Changed -= OnSessionChanged;

        _autosaveAttached = session;
        session.Changed += OnSessionChanged;
    }

    private void DetachAutosave(ConversationSession session)
    {
        session.Changed -= OnSessionChanged;
        if (ReferenceEquals(_autosaveAttached, session))
            _autosaveAttached = null;

        lock (_autosaveSync)
            _dirtySessions.Remove(session);
    }

    private void OnSessionChanged(ConversationSession session)
    {
        // A real mutation starts a fresh retry budget: the user's action is a new attempt.
        lock (_autosaveSync)
            _saveFailureStreak = 0;

        ScheduleAutosaveAfter(session, AutosaveDelay);
    }

    private async Task AutosaveAfterDelayAsync(CancellationToken cancellationToken, TimeSpan? delay = null)
    {
        var wait = delay ?? AutosaveDelay;
        try
        {
            if (wait > TimeSpan.Zero)
                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // a newer mutation re-scheduled the write
        }

        try
        {
            await SaveSessionAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Never let a background save take the app down.
            logger.LogError("Autosave failed: {Message}", ex.Message);
        }
    }

    public async Task<AiModelList> GetModelsAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(Options.Endpoint))
        {
            throw new InvalidOperationException("Endpoint must be specified.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, $"{ConnectionProfile.NormalizeApiBase(Options.Endpoint)}/models");

        LlmAuthHeader.Apply(request, Options);

        var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Getting models failed: {await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)}");
        }

        return await response.Content.ReadFromJsonAsync<AiModelList>(cancellationToken)
               ?? throw new JsonException("Models deserialization exception");
    }

    /// <inheritdoc />
    public bool NeedsCompression(ConversationSession targetSession)
        => Options.TokensToCompress > 0 && targetSession.TotalTokens > Options.TokensToCompress;

    /// <inheritdoc />
    public event Action<CompressionReport>? CompressionCompleted;

    /// <inheritdoc />
    public event Action<ConversationSession>? CompressionStarted;

    /// <summary>
    /// Pumps exactly ONE LLM turn into the given message: every delta is applied monotonically
    /// (content/reasoning appended, tool calls mirrored) and the message is ALWAYS closed
    /// (<c>IsStreaming = false</c> + final timings) - cancellation and failure included.
    /// <para>
    /// The stream is ONE turn: the turn cycle belongs to the caller (<c>AIChat</c> /
    /// <c>AfSubAgentOrchestrator</c>), which calls the gateway once per turn and owns the
    /// per-turn message.
    /// </para>
    /// </summary>
    public async Task ProcessStreamAsync(
        VisualChatMessage message,
        IAsyncEnumerable<ChatDelta> deltas,
        Action<List<ToolCall>>? onToolCallsUpdate,
        Action? onStateChange,
        CompletionsResult resultCapture,
        CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        var reasoning = new StringBuilder();
        var response = new StringBuilder();
        double firstTokenMs = 0;
        double firstContentTokenMs = 0;

        message.Timings ??= new MessageTimings { Tokens = 0 };

        try
        {
            await foreach (var delta in deltas.WithCancellation(cancellationToken))
            {
                var hasPayload = !string.IsNullOrEmpty(delta.Content)
                                 || !string.IsNullOrEmpty(delta.ReasoningContent)
                                 || delta.ToolCalls is { Count: > 0 };

                if (!hasPayload)
                {
                    // Empty update (usage-only chunk, legacy turn marker): nothing to render.
                    onStateChange?.Invoke();
                    continue;
                }

                if (firstTokenMs == 0)
                    firstTokenMs = sw.ElapsedMilliseconds;

                if (!string.IsNullOrEmpty(delta.ReasoningContent))
                {
                    reasoning.Append(delta.ReasoningContent);
                    message.ReasoningContent = reasoning.ToString();
                }

                // Первый ВИДИМЫЙ payload (content или tool_calls — reasoning не в счёт) —
                // начало сегмента "Reasoning" таймингов. Дублирующиеся проверки в обеих
                // ветках payload слиты в одну.
                var hasVisibleContent = !string.IsNullOrEmpty(delta.Content)
                                        || (delta.ToolCalls is { Count: > 0 } && resultCapture.AccumulatedToolCalls is not null);
                if (firstContentTokenMs == 0 && hasVisibleContent)
                {
                    firstContentTokenMs = sw.ElapsedMilliseconds;
                    message.Timings.Reasoning = TimeSpan.FromMilliseconds(firstContentTokenMs - firstTokenMs);
                }

                if (!string.IsNullOrEmpty(delta.Content))
                {
                    response.Append(delta.Content);
                    message.Content = response.ToString();
                }

                if (delta.ToolCalls is { Count: > 0 } && resultCapture.AccumulatedToolCalls is not null)
                {
                    onToolCallsUpdate?.Invoke(resultCapture.AccumulatedToolCalls);
                }

                if (firstContentTokenMs > 0)
                {
                    message.Timings.Content = TimeSpan.FromMilliseconds(sw.ElapsedMilliseconds - firstContentTokenMs);
                }

                // Динамический подсчет таймингов для UI
                CalcTimings(message, sw, firstTokenMs, resultCapture);

                onStateChange?.Invoke();
            }
        }
        finally
        {
            // Финальный подсчет таймингов. Нужен т.к. токен с Usage не запускает цикл выше (он без дельты).
            // Выполняется ВСЕГДА, включая отмену/исключение: незакрытое сообщение навсегда
            // выпадает из wire-истории (фильтр IsStreaming) и висит замороженным пузырём.
            // IsStreaming сбрасывается ДО расчета: завершенный бейдж должен показать видимые токены.
            message.IsStreaming = false;
            CalcTimings(message, sw, firstTokenMs, resultCapture);
        }
    }

    private static void CalcTimings(VisualChatMessage message, Stopwatch sw, double firstTokenMs, CompletionsResult completionsResult)
        => MessageTimingsCalculator.Apply(
            // ??= — не только для CS8604: свойство nullable, и без него Apply мог бы получить null.
            message.Timings ??= new MessageTimings { Tokens = 0 },
            completionsResult, sw.ElapsedMilliseconds, firstTokenMs);


    /// <summary>
    /// Сжатие контекста указанной сессии (например, ветки субагента): голова и хвост истории
    /// остаются дословно, середина заменяется сводкой от LLM НА МЕСТЕ (CollapseMessages) —
    /// живые сообщения запуска не теряют идентичность (resultCapture — состояние LLM-вызова).
    /// </summary>
    private async IAsyncEnumerable<ChatDelta> CompressSessionCoreAsync(
        ConversationSession targetSession,
        CompletionsResult resultCapture,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Snapshot BEFORE the LLM call: the plan and the summarizer prompt must describe the
        // SAME history even if the user appends a message (interject) while the summary is built.
        var snapshot = targetSession.GetMessagesSnapshot();
        var collapse = PlanCompression(snapshot);

        // Nothing worth summarizing: do not call the LLM at all. The old code created a summary
        // unconditionally, so a short history degenerated into [head][tail][summary] noise while
        // the token threshold stayed armed (the next message compressed again).
        if (collapse.Count == 0)
            yield break;

        CompressionStarted?.Invoke(targetSession);

        var (Messages, _) = targetSession.GetFormattedMessagesForCompress(contentFilter);

        // Получаем сжатый текст от LLM (compression runs WITHOUT tools - single-shot adapter)
        var contentSb = new StringBuilder();
        resultCapture.Reset();

        // Квота — свойство ОТВЕТА чата, а кэш — накопитель по сессии; служебный запрос
        // суммаризации не должен портить ни то, ни другое: он стримит в ту же сессию (иначе
        // некуда писать TotalTokens), а FinalizeLimits в конце его хода обнулил бы квоту,
        // если суммаризатор о ней не сообщил. Без этого индикаторы квоты исчезали бы после
        // каждого сжатия.
        //
        // Кэш — НАКОПИТЕЛЬ по сессии, и суммаризация не должна его увеличивать: её промпт —
        // служебный, а не тот, о котором спрашивает пользователь. Возврат сохранённого значения
        // откатывает и приращение, которое FinalizePromptCache успел сделать по её ходу.
        var savedLimits = targetSession.UsageLimits;
        var savedCache = targetSession.PromptCache;
        try
        {
            await foreach (var chatDelta in CompressionGateway.GetCompletionsAsync(Messages, null, targetSession, resultCapture, cancellationToken))
            {
                if (chatDelta.Content is not null)
                {
                    contentSb.Append(chatDelta.Content);
                }
                yield return chatDelta;
            }
        }
        finally
        {
            targetSession.UsageLimits = savedLimits;
            targetSession.PromptCache = savedCache;
        }

        if (cancellationToken.IsCancellationRequested)
            yield break;

        var summaryContent = contentSb.ToString();

        // An empty summary must never destroy the history: keep the compressed part verbatim.
        if (string.IsNullOrWhiteSpace(summaryContent))
            yield break;

        // Создаем новый объект сообщения со сжатым контекстом
        var compressedMessage = new VisualChatMessage
        {
            Content = summaryContent,
            Role = ChatMessageRole.Assistant,
            IsExpanded = true,
            IsCompressedSummary = true
        };

        // Stub the oversized tool results of the KEPT messages: the collapsed part is gone, but
        // the verbatim head/tail still carries payloads that no longer fit the compressed context.
        var collapsed = new HashSet<VisualChatMessage>(collapse, ReferenceEqualityComparer.Instance);
        StubLongToolResults(snapshot.Where(m => !collapsed.Contains(m)));

        // Collapse IN PLACE: only the planned middle is replaced by the summary. Every other
        // message keeps its identity — the live streaming message of the running turn included,
        // which the agent loop keeps writing into (a whole-list replacement orphaned it: the UI
        // stopped updating and the generation looked frozen).
        if (!targetSession.CollapseMessages(collapse, compressedMessage))
            yield break;

        CompressionCompleted?.Invoke(new CompressionReport(targetSession, compressedMessage, collapse.Count));

        // Re-arm the compression threshold: the context just shrank, so TotalTokens must follow
        // the kept history. Without this the mid-run gate (checked before every LLM call) sees
        // "still over the limit" and re-summarizes the already compressed history at every turn
        // boundary — an extra LLM call per turn plus a destructive history rewrite on live turns.
        // The tool schemas ride along with every request, so they belong to the re-armed value.
        targetSession.TotalTokens = EstimateContextTokens(
            targetSession.GetMessagesSnapshot(),
            toolManager.GetEnabledTools(targetSession.Mode));
    }

    /// <summary>
    /// Plans the in-place compression: which messages the LLM summary replaces.
    /// Layout: [head window][summary][tail window]. Only VISIBLE messages are considered —
    /// an assistant turn without payload can never occupy a window slot (legacy empty-turn
    /// bubbles used to fill the head/tail windows, so the visible history looked broken).
    /// The tail keeps the newest messages verbatim and NEVER the live streaming message of the
    /// running turn is collapsed; the head keeps the oldest messages verbatim.
    /// <para>
    /// The newest user message is not forced into the tail: a long tool-heavy run has its task
    /// message far behind the last turns, and extending the tail back to it would make the
    /// collapsed slice empty — the gate would then never compress the very run it was built for.
    /// The task itself is not lost: it is part of the summarizer input (only the last one-two
    /// messages are excluded from the prompt) and lands in the summary.
    /// </para>
    /// </summary>
    /// <returns>Messages to collapse; empty when there is nothing a summary could replace.</returns>
    internal static List<VisualChatMessage> PlanCompression(IReadOnlyList<VisualChatMessage> snapshot)
    {
        // Technical notes are not context (BuildWire drops them), so they must not occupy window
        // slots either: collapsing one into the summary would edit a line the model never saw.
        var visible = snapshot
            .Where(m => !m.IsTechnical && !ConversationSession.IsEmptyAssistant(m))
            .ToList();
        var total = visible.Count;

        // Head + tail already cover the whole history: a summary would collapse nothing.
        if (total < 4)
            return [];

        var windowSize = total < 6 ? 2 : 3;
        var tailStart = Math.Max(windowSize, total - windowSize);

        // Live messages of the run that triggered the compression are never collapsed: the agent
        // loop keeps streaming into these exact objects, so removing them from the history would
        // orphan the stream (the UI froze and the generation looked stopped).
        var firstLive = visible.FindIndex(m => m.IsStreaming);
        if (firstLive >= 0)
            tailStart = Math.Max(windowSize, Math.Min(tailStart, firstLive));

        // A single collapsed message is not worth an LLM call and would only add noise.
        if (tailStart - windowSize < 2)
            return [];

        return visible.GetRange(windowSize, tailStart - windowSize);
    }

    /// <summary>
    /// Replaces oversized tool results with a stub: the full text no longer fits the compressed
    /// context (the tool call itself stays, so the model still sees what was executed).
    /// </summary>
    private static void StubLongToolResults(IEnumerable<VisualChatMessage> messages)
    {
        foreach (var message in messages)
        {
            if (message.ToolCalls is not { Count: > 0 })
                continue;

            foreach (var toolCall in message.ToolCalls)
            {
                if (toolCall.Result is { Content.Length: > CompressedToolResultThreshold })
                {
                    toolCall.Result = new ToolResult
                    {
                        Content = $"The long result ({toolCall.Result.Content.Length} chars) was removed after compression.",
                        Name = toolCall.Function.Name,
                        DisplayName = toolCall.Result.DisplayName,
                        Success = toolCall.Result.Success,
                    };
                }
            }
        }
    }

    /// <summary>Плоская оценка одной приложенной картинки в символах (~1000 токенов): тайлы vision у провайдеров без предсказуемой формулы.</summary>
    private const int ImageEstimateChars = 4_000;

    /// <summary>
    /// Rough context size of a request (~4 chars per token — the same heuristic the streaming
    /// estimate uses). Used to re-arm the compression threshold after a successful compression,
    /// where no provider usage number is available.
    /// <para>
    /// Tool schemas are part of every request, so they are counted too: a strict-mode toolset
    /// (JSON schema per tool, descriptions included) is several thousand tokens of constant
    /// overhead. Leaving it out made the re-armed value systematically lower than the
    /// provider-reported usage it replaces, so the next gate check diverged from reality.
    /// </para>
    /// </summary>
    private static int EstimateContextTokens(
        IEnumerable<VisualChatMessage> messages, IEnumerable<Tool>? tools = null)
    {
        var chars = 0;
        foreach (var message in messages)
        {
            // Same rule as BuildWire: a message the request does not carry is not context.
            if (message.IsTechnical)
                continue;

            chars += message.Content?.Length ?? 0;

            // Картинки идут в запрос как base64 — провайдер считает их токенами (тайлы vision);
            // плоская оценка за штуку, чтобы гейт компрессии их не игнорировал.
            chars += message.Images is { Count: > 0 } images ? images.Count * ImageEstimateChars : 0;
            if (message.ToolCalls is not { Count: > 0 })
                continue;
            foreach (var toolCall in message.ToolCalls)
            {
                chars += toolCall.Function.Arguments?.Length ?? 0;
                chars += toolCall.Result?.Content?.Length ?? 0;
            }
        }

        if (tools is not null)
        {
            foreach (var tool in tools)
            {
                // Serialised the same way the request serialises it, so the estimate tracks the
                // real payload instead of a hand-maintained guess at the schema size.
                chars += JsonUtils.SerializeCompact(tool.NativeTool).Length;
            }
        }

        return chars / 4;
    }

    /// <summary>
    /// Сжатие контекста указанной сессии (например, ветки субагента).
    /// Состояние LLM-вызова записывается в <paramref name="resultCapture"/>.
    /// </summary>
    public IAsyncEnumerable<ChatDelta> CompressSessionAsync(
        ConversationSession targetSession,
        CompletionsResult resultCapture,
        CancellationToken cancellationToken)
        => CompressSessionCoreAsync(targetSession, resultCapture, cancellationToken);

    /// <summary>
    /// Сжатие контекста основной сессии: последние сообщения остаются дословно,
    /// история текст заменяется сводкой от LLM (resultCapture — состояние LLM-вызова).
    /// </summary>
    public IAsyncEnumerable<ChatDelta> CompressSessionAsync(
        CompletionsResult resultCapture,
        CancellationToken cancellationToken)
        => CompressSessionCoreAsync(Session, resultCapture, cancellationToken);

    /// <summary>
    /// Persists the current session and everything that changed since the last write.
    /// Callable at any time: it is a "persist now" flush on top of the autosave invariant,
    /// and it never throws (a failed write is logged and retried on the next flush).
    /// </summary>
    public async Task SaveSessionAsync()
    {
        ConversationSession[] pending;
        lock (_autosaveSync)
        {
            pending = [.. _dirtySessions, Session];
            _dirtySessions.Clear();
            _autosaveDebounce?.Cancel();
            _autosaveDebounce?.Dispose();
            _autosaveDebounce = null;
        }

        foreach (var session in pending.Distinct())
            await SaveSessionCoreAsync(session).ConfigureAwait(false);
    }

    private async Task SaveSessionCoreAsync(ConversationSession session)
    {
        await _saveGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (string.IsNullOrEmpty(session.Id))
                return;

            // Удалённая сессия не воскресает: SaveSessionAsync мог снять её в локальный
            // pending ДО удаления, и запись прошла бы ПОСЛЕ него. Проверка — ПОД гейтом,
            // то есть после того, как удаление уже отработало.
            lock (_autosaveSync)
            {
                if (_deletedIds.Contains(session.Id))
                    return;
            }

            // Сериализация — здесь и только здесь: хранилище кладёт в файл ГОТОВУЮ строку и не
            // знает про ConversationSession, поэтому формат файла и формат сессии не разойдутся.
            var json = JsonSerializer.Serialize(session, _sessionJsonOptions);
            if (!await sessionStore.SaveAsync(session.Id, json).ConfigureAwait(false))
            {
                // Keep the session dirty AND re-arm the pump: the debounce was already cancelled
                // by the flush that led here, so without a new timer a transient failure (disk
                // busy, file locked by the other host) would wait for the next user action.
                ScheduleRetry(session);
                return;
            }

            lock (_autosaveSync)
                _saveFailureStreak = 0;

            UpdateSessionCache(session);
        }
        catch (Exception ex)
        {
            // Keep the session dirty and re-arm the pump — see the refusal branch above.
            ScheduleRetry(session);
            logger.LogError("Failed to save session {id}: {message}", session.Id, ex.Message);
        }
        finally
        {
            _saveGate.Release();
        }
    }

    /// <summary>
    /// Marks the session dirty and schedules another write through the one autosave pump.
    /// Used when a write FAILED: the debounce that led to it is already cancelled, so the retry
    /// needs a new timer rather than only a dirty flag.
    /// <para>
    /// Bounded and backed off: a permanently broken storage (read-only disk, host gone) must not
    /// turn the pump into a 750 ms busy loop. After <see cref="MaxSaveRetries"/> consecutive
    /// failures the session simply stays dirty and waits for the next mutation or explicit flush.
    /// </para>
    /// </summary>
    private void ScheduleRetry(ConversationSession session)
    {
        int streak;
        lock (_autosaveSync)
            streak = ++_saveFailureStreak;

        if (streak > MaxSaveRetries)
        {
            // Сессия ОСТАЁТСЯ dirty: иначе отложенная запись потерялась бы молча (например,
            // сессия без сообщений, где сменили только режим — HasPendingWork смотрит на dirty).
            lock (_autosaveSync)
                _dirtySessions.Add(session);

            logger.LogError("Giving up on the automatic retry after {count} failed writes for session {id}; it stays dirty.", streak, session.Id);
            return;
        }

        // 750 ms, 1.5 s, 3 s, 6 s, 12 s — a transient lock clears long before the cap.
        // База — фиксированная константа, а не AutosaveDelay: в тестах он Zero, и бэкофф
        // выродился бы в пять ретраев подряд без задержки.
        var delay = TimeSpan.FromMilliseconds(RetryBaseDelayMs * Math.Pow(2, streak - 1));
        ScheduleAutosaveAfter(session, delay);
    }

    /// <summary>How many consecutive failed writes are retried automatically before waiting for a mutation.</summary>
    private const int MaxSaveRetries = 5;

    /// <summary>База экспоненциального бэкоффа ретраев записи, мс (750 → 1.5 с → 3 с → 6 с → 12 с).</summary>
    private const double RetryBaseDelayMs = 750;

    /// <summary>Consecutive failed writes; reset by a successful one.</summary>
    private int _saveFailureStreak;

    /// <summary>
    /// Идентификаторы удалённых сессий. Запись в файл для такого id — no-op: иначе сессия,
    /// снятая в pending до удаления, воскресла бы после него. Живёт на жизнь сервиса: id
    /// уникален (в нём guid), так что повторное использование того же id невозможно.
    /// </summary>
    private readonly HashSet<string> _deletedIds = [];

    /// <summary>Marks the session dirty and schedules one write after <paramref name="delay"/>.</summary>
    private void ScheduleAutosaveAfter(ConversationSession session, TimeSpan delay)
    {
        CancellationToken token;
        lock (_autosaveSync)
        {
            _dirtySessions.Add(session);
            _autosaveDebounce?.Cancel();
            _autosaveDebounce?.Dispose();
            _autosaveDebounce = new CancellationTokenSource();
            token = _autosaveDebounce.Token;
        }

        _ = AutosaveAfterDelayAsync(token, delay);
    }

    private void UpdateSessionCache(ConversationSession session)
    {
        if (_recentSessionsCache == null) return;

        // Пустую сессию листинг удаляет — в кэш её тоже не добавляем, иначе пикер покажет
        // строку, которой через мгновение не будет.
        if (session.GetMessageCount() == 0) return;

        var existing = _recentSessionsCache.FirstOrDefault(s => s.Id == session.Id);
        var preview = BuildPreview(session);

        if (existing != null)
        {
            existing.FirstUserMessage = preview;
            // CreatedAt МУТАБЕЛЕН с тех пор, как стал датой первого сообщения: сессию могли
            // открыть пустой (дата = момент открытия), потом удалить всё и написать заново.
            // Кэш обязан следовать за сессией, иначе пикер покажет старую дату и
            // отсортирует по ней.
            existing.CreatedAt = session.CreatedAt;
            existing.Workspace = session.Workspace;
        }
        else
        {
            _recentSessionsCache.Add(new SessionSummary
            {
                Id = session.Id,
                CreatedAt = session.CreatedAt,
                FirstUserMessage = preview,
                Workspace = session.Workspace
            });
        }

        // Пересортировка — для ОБЕИХ веток: обновлённая дата меняет порядок.
        _recentSessionsCache = [.. _recentSessionsCache.OrderByDescending(s => s.CreatedAt)];
    }

    /// <summary>
    /// Превью сессии для списка и для кэша — ОДИН расчёт на оба пути: иначе сохранение
    /// перетирало бы превью, которое только что дал листинг.
    /// <para>
    /// Первое user-сообщение с текстом, иначе первое сообщение любой роли с текстом
    /// (сессия после компрессии начинается с assistant-сводки, а своё первое сообщение
    /// пользователь мог удалить). Technical-заметки пропускаются: они не часть переписки.
    /// Пустая строка — только если текста нет нигде (например, сообщение из одних картинок).
    /// </para>
    /// </summary>
    private static string BuildPreview(ConversationSession session)
    {
        var messages = session.GetMessagesSnapshot();
        if (messages.Count == 0)
            return string.Empty;

        var user = messages.FirstOrDefault(m => m.Role == ChatMessageRole.User && !m.IsTechnical && !string.IsNullOrWhiteSpace(m.Content));
        var any = messages.FirstOrDefault(m => !m.IsTechnical && !string.IsNullOrWhiteSpace(m.Content));
        var text = user?.Content ?? any?.Content;

        return TruncatePreview(text ?? string.Empty);
    }

    /// <summary>Truncates a session preview to 40 chars.</summary>
    private static string TruncatePreview(string content)
        => content.Length > 40 ? content[..40] + "..." : content;

    /// <summary>
    /// Streams exactly ONE LLM turn for the pinned session.
    /// <para>
    /// The request history is rebuilt from the session AT CALL TIME and validated by
    /// <see cref="ConversationSession.BuildWire"/> (orphan tool calls stubbed, empty assistant turns
    /// dropped, streaming messages excluded). This is the single invariant that makes every
    /// between-turn mutation reach the model: compression (CollapseMessages), message edit,
    /// message deletion, interject, mode switch — instead of only after the whole run ends.
    /// </para>
    /// <para>
    /// Tool execution does NOT happen here: the returned deltas carry tool calls outward
    /// (capture.AccumulatedToolCalls) and the caller runs the approval + execution path.
    /// </para>
    /// </summary>
    /// <param name="targetSession">Pinned run session.</param>
    /// <param name="live">Message the caller is about to write into; excluded from the request by reference.</param>
    /// <param name="tools">Explicit tool list (sub-agent branch); null resolves the enabled tools of the session's CURRENT mode.</param>
    /// <param name="resultCapture">Per-turn state accumulator (reset at entry).</param>
    public async IAsyncEnumerable<ChatDelta> GetTurnCompletionsAsync(
        ConversationSession targetSession,
        VisualChatMessage? live,
        IReadOnlyList<Tool>? tools,
        CompletionsResult resultCapture,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        resultCapture.Reset();

        var systemPrompt = await systemPromptBuilder
            .PrepareSystemPromptAsync(targetSession.Mode, cancellationToken)
            .ConfigureAwait(false);

        var (messages, _) = targetSession.BuildWire(systemPrompt, contentFilter, live);

        // tools == null: resolve from the session's CURRENT mode, so a switch_mode executed by a
        // tool of the previous turn changes the tool set of THIS turn without extra plumbing.
        var resolved = tools ?? toolManager.GetEnabledTools(targetSession.Mode).ToList();

        // ONE LLM call per turn: the tool loop is deliberately OUT of this path. The caller owns
        // the turn cycle and executes tools between calls; running the loop here would perform
        // several hidden LLM rounds per "turn" and re-freeze the history we just rebuilt.
        await foreach (var delta in ChatGateway.GetCompletionsAsync(messages, resolved, targetSession, resultCapture, cancellationToken))
        {
            yield return delta;
        }
    }

    /// <summary>
    /// Streams ONE LLM turn for the CURRENT session (no live message, tools resolved from the
    /// session's mode). Thin convenience wrapper over
    /// <see cref="GetTurnCompletionsAsync"/>: the turn cycle still belongs to the caller.
    /// </summary>
    public async IAsyncEnumerable<ChatDelta> GetCompletionsAsync(
        CompletionsResult resultCapture, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Pin the session: system prompt, history and tools belong to the session the run
        // started in (a run never spans two sessions - NewSession is blocked while it runs).
        await foreach (var chatDelta in GetTurnCompletionsAsync(
            Session, live: null, tools: null, resultCapture, cancellationToken))
        {
            yield return chatDelta;
        }
    }

    private const int _maxSessions = 15;
    private List<SessionSummary>? _recentSessionsCache;

    /// <summary>
    /// Опции сериализации файла сессии. Формат остаётся дефолтным (PascalCase), меняется только
    /// экранирование: <see cref="JavaScriptEncoder.UnsafeRelaxedJsonEscaping"/> пишет кириллицу
    /// как есть, а не <c>\uXXXX</c>. Дефолтный энкодер экранирует весь non-ASCII, и русский текст
    /// в файле сессии становился нечитаемым — ни глазами, ни в diff.
    /// <para>
    /// Relaxed-энкодер не экранирует HTML-чувствительные символы (<c>&lt;</c>, <c>&gt;</c>, <c>&amp;</c>).
    /// Здесь это безопасно: файл читает JSON-парсер, а не браузер, и в HTML он не встраивается.
    /// </para>
    /// </summary>
    private static readonly JsonSerializerOptions _sessionJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task<List<SessionSummary>> GetRecentSessionsAsync(int count)
    {
        if (_recentSessionsCache != null)
            return [.. _recentSessionsCache.Take(count)];

        await MigrateLegacySessionsAsync().ConfigureAwait(false);

        var sessionIds = await GetAllSessionIdsAsync();
        var summaries = new List<SessionSummary>();

        foreach (var id in sessionIds)
        {
            var read = await TryLoadSessionAsync(id);
            var session = read.Session;

            if (session == null)
            {
                // Удаляем только то, чего действительно нет (или что не разбирается):
                // файл, который не прочитался, ещё жив и его нельзя терять.
                if (!read.ReadFailed)
                {
                    await sessionStore.DeleteAsync(id);

                    if (read.NotFound)
                        logger.LogInformation("Session {id} is gone; removed from the list", id);
                    else
                        logger.LogError("Invalid session {id} is removed", id);
                }
                else
                {
                    logger.LogWarning("Session {id} could not be read; kept in storage", id);
                }

                continue;
            }

            // Пустая сессия (ни одного сообщения) — мусор: её создали и не использовали.
            // Условие именно «нет сообщений», а НЕ «нет user-сообщения»: второе снесло
            // пользователю историю — компрессия сворачивает начало переписки в сводку
            // (assistant), а своё первое сообщение можно удалить, и сессия при этом жива
            // и содержит работу.
            if (session.GetMessageCount() == 0)
            {
                await sessionStore.DeleteAsync(id);
                logger.LogInformation("Empty session {id} is removed", id);
                continue;
            }

            summaries.Add(new SessionSummary
            {
                Id = id,
                CreatedAt = session.CreatedAt,
                // Тот же расчёт, что и в UpdateSessionCache: иначе сохранение перетирало бы
                // превью, которое только что дал листинг.
                FirstUserMessage = BuildPreview(session),
                Workspace = session.Workspace
            });
        }

        _recentSessionsCache = [.. summaries.OrderByDescending(s => s.CreatedAt)];

        return [.. _recentSessionsCache.Take(count)];
    }

    public async Task NewSessionAsync()
    {
        // Flush the session being left (completed turns, tool results, mode) before the swap:
        // a swapped-out session must never lose work that autosave has not written yet.
        // A pending write counts as work even when the session has no messages (e.g. only the
        // mode changed) — the message count alone would silently drop that write.
        if (HasPendingWork(Session))
        {
            await SaveSessionAsync();
        }

        Session = CreateNewSession();

        await CleanupOldSessionsAsync();
    }

    private async Task CleanupOldSessionsAsync()
    {
        var recent = await GetRecentSessionsAsync(int.MaxValue);
        if (recent.Count > _maxSessions)
        {
            var sessionsToDelete = recent.Skip(_maxSessions).ToList();
            foreach (var sessionToDelete in sessionsToDelete)
            {
                await DeleteSessionAsync(sessionToDelete.Id);
            }
        }
    }

    /// <summary>
    /// Loads a session from storage and assigns its stored id, or null when it cannot be loaded.
    /// <para>
    /// <see cref="SessionRead.ReadFailed"/> distinguishes «the file is not there» from «it could not
    /// be read»: the caller deletes a session ONLY in the first case. A file held by the other
    /// host (VS and VS Code write the same folder) or an IO failure must not cost the user their
    /// history.
    /// </para>
    /// </summary>
    private async Task<SessionRead> TryLoadSessionAsync(string id)
    {
        var loaded = await sessionStore.LoadAsync(id);

        // Единственный случай, когда файл НЕЛЬЗЯ трогать: прочитать не удалось. Файл может быть
        // занят другим хостом (VS и VS Code пишут одну папку) или временно нечитаем — удалять
        // его за это значило бы стоить пользователю истории. Отсутствующий ответ хранилища —
        // тоже «не знаем», а не «сессии нет».
        if (loaded is null || loaded.Status == SessionLoadStatus.Error)
            return new SessionRead(null, ReadFailed: true);

        // Файла нет — штатный исход (другой хост удалил, пользователь почистил папку),
        // а не поломка: логируется уровнем Information, а не Error.
        if (loaded.Status == SessionLoadStatus.NotFound)
            return new SessionRead(null, ReadFailed: false, NotFound: true);

        if (string.IsNullOrEmpty(loaded.Json))
            return new SessionRead(null, ReadFailed: false);

        ConversationSession? session;
        try
        {
            session = JsonSerializer.Deserialize<ConversationSession>(loaded.Json!);
        }
        catch (JsonException ex)
        {
            // Битый файл — это не повод падать: сессия просто не загрузится, а остальные живы.
            // Чинить его нечем, а в списке он только мешает — считаем отсутствующей.
            logger.LogError("Failed to parse session {id}: {message}", id, ex.Message);
            return new SessionRead(null, ReadFailed: false);
        }

        if (session == null)
            return new SessionRead(null, ReadFailed: false);

        session.Id = id;
        return new SessionRead(session, ReadFailed: false);
    }

    /// <summary>
    /// Результат <see cref="TryLoadSessionAsync"/>.
    /// <para>
    /// <see cref="ReadFailed"/> — единственная причина НЕ удалять запись: файл существует, но
    /// прочитать его не удалось. Отсутствующая, неразбираемая и пустая сессия удаляются.
    /// </para>
    /// <para>
    /// <see cref="NotFound"/> отделяет «файла нет» от «файл есть, но не разобрался» — только
    /// для уровня лога: первое — штатный исход, второе — поломка.
    /// </para>
    /// </summary>
    private readonly record struct SessionRead(ConversationSession? Session, bool ReadFailed, bool NotFound = false);

    /// <summary>
    /// Makes the session with the given id the current one.
    /// <para>
    /// The load path stays free of heavy writes: the only thing this method may persist is the
    /// session being left. The legacy empty-turn cleanup is applied in memory only - the purged
    /// session is handed to the autosave pump AFTER <see cref="Session"/> was assigned (which is
    /// what attaches the pump), so the full re-serialisation of a multi-megabyte session never
    /// blocks the single WASM thread inside the load itself.
    /// </para>
    /// </summary>
    public async Task LoadSessionAsync(string id)
    {
        // Идемпотентно и после первого прохода — один дешёвый вызов: без этого сессия, которую
        // открывают из списка до первого GetRecentSessionsAsync, не нашлась бы в файлах.
        await MigrateLegacySessionsAsync().ConfigureAwait(false);

        var loaded = (await TryLoadSessionAsync(id)).Session;
        if (loaded is null)
            return;

        if (HasPendingWork(Session))
            await SaveSessionAsync();

        // Legacy cleanup at the load boundary: sessions written before the turn loop owned the
        // turn messages carry "empty turn" bubbles (eager onNewTurn placeholders). They must not
        // render and must not reach the model - both loops remove a turn that ends without payload,
        // so nothing recreates them.
        var purged = loaded.PurgeLegacyEmptyTurns();
        if (purged > 0)
            logger.LogInformation("Removed {Count} legacy empty-turn message(s) from session {Id}.", purged, id);

        Session = loaded;

        // Persist the cleanup OFF the load path. A synchronous SaveSessionCoreAsync here means a
        // full re-serialisation plus a file write of the whole session on the single WASM thread
        // while the UI is still painting the freshly loaded history - that stall is part of what
        // made the renderer unresponsive and get killed. The autosave pump coalesces the write
        // with any follow-up mutation and performs it after the debounce instead.
        if (purged > 0)
            ScheduleAutosave(loaded);
    }

    /// <summary>
    /// Marks <paramref name="session"/> dirty and schedules its write through the existing
    /// autosave debounce pump. Used where a persistence is required but must not be synchronous
    /// (the load path); it delegates to <see cref="OnSessionChanged"/> so there is exactly one
    /// scheduling mechanism.
    /// </summary>
    private void ScheduleAutosave(ConversationSession session) => OnSessionChanged(session);

    /// <summary>
    /// True when the session has content worth flushing: messages or a change that autosave has
    /// not written yet (mode switch, compression rewrite, message removal).
    /// </summary>
    private bool HasPendingWork(ConversationSession? session)
    {
        if (session is null)
            return false;
        if (session.GetMessageCount() > 0)
            return true;

        lock (_autosaveSync)
            return _dirtySessions.Contains(session);
    }

    public async Task DeleteSessionAsync(string id)
    {
        if (Session?.Id == id)
        {
            DetachAutosave(Session);
            Session = CreateNewSession();
        }

        // A pending autosave must not resurrect the file we are deleting.
        // Tombstone, а не только снятие с dirty: SaveSessionAsync мог уже снять сессию
        // в локальный pending, и одного RemoveWhere недостаточно — запись из pending
        // вернула бы файл. Проверка tombstone — в SaveSessionCoreAsync ПОД гейтом.
        lock (_autosaveSync)
        {
            _dirtySessions.RemoveWhere(s => s.Id == id);
            _deletedIds.Add(id);
        }

        // Под тем же гейтом, что и запись: если SaveSessionCoreAsync для этого id уже в полёте
        // (взял гейт и ждёт хост), удаление прошло бы ПЕРЕД его записью и файл вернулся бы.
        await _saveGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await sessionStore.DeleteAsync(id).ConfigureAwait(false);
        }
        finally
        {
            _saveGate.Release();
        }

        _recentSessionsCache?.RemoveAll(s => s.Id == id);
    }

    private async Task<List<string>> GetAllSessionIdsAsync()
    {
        // Список не получен — ведём себя как «сессий нет»: показать нечего, а удалять
        // по неполному знанию нельзя (все удаления идут по конкретному id).
        return await sessionStore.ListIdsAsync().ConfigureAwait(false) ?? [];
    }

    /// <summary>
    /// Одноразовый перенос сессий из localStorage в файлы.
    /// <para>
    /// Идемпотентна и БЕЗ флага: признак «миграция нужна» — это само наличие ключей
    /// <c>session_*</c> в localStorage, а после успешного прохода их там нет. Ключ удаляется
    /// ТОЛЬКО после успешной записи файла: сбой записи оставляет старую копию на месте, и
    /// следующий запуск повторит попытку — данные не теряются ни в одном из исходов.
    /// </para>
    /// <para>
    /// Переносятся БАЙТЫ (<see cref="ILocalStorageService.TryGetRawItemAsync"/>), а не модель:
    /// десериализация + ре-сериализация потеряла бы поле, которого не знает текущая сборка.
    /// </para>
    /// </summary>
    private async Task MigrateLegacySessionsAsync()
    {
        // Single-flight: список сессий и загрузка сессии могут стартовать одновременно (список
        // рисуется на OnInitializedAsync, а пользователь уже кликает по строке). Два прохода
        // подряд записали бы одни и те же файлы дважды и дважды удаляли бы ключи.
        //
        // Цикл, а не один await: если идущий проход НЕ довёл дело до конца (отказ записи,
        // сбой хранилища), ожидающий обязан попробовать сам — иначе он вернётся как будто
        // миграция состоялась, а его сессия так и останется в localStorage.
        while (true)
        {
            TaskCompletionSource? running;
            lock (_autosaveSync)
            {
                if (_legacyMigrationDone)
                    return;

                running = _legacyMigration;
                if (running is null)
                    _legacyMigration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            if (running is not null)
            {
                await running.Task.ConfigureAwait(false);
                continue;
            }

            await RunLegacyMigrationAsync().ConfigureAwait(false);
            return;
        }
    }

    private async Task RunLegacyMigrationAsync()
    {
        TaskCompletionSource? gate;
        lock (_autosaveSync)
            gate = _legacyMigration;

        try
        {
            await MigrateLegacySessionsCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            lock (_autosaveSync)
            {
                // Проход закончился (успехом или нет): следующий вызов либо увидит флаг и выйдет,
                // либо начнёт заново — но никогда не примет завершённый проход за идущий.
                _legacyMigration = null;
            }

            gate?.TrySetResult();
        }
    }

    private async Task MigrateLegacySessionsCoreAsync()
    {
        try
        {
            // Только те ключи, которые хост примет как идентификатор сессии: ключ с чужим
            // именем (например, с пробелом) не станет файлом ни при каких условиях, и звать
            // ради него хост — только шуметь в логе отказом.
            var legacyKeys = (await localStorage.GetAllKeysAsync())
                .Where(SessionFileProtocol.IsValidId)
                .ToList();

            if (legacyKeys.Count == 0)
            {
                MarkLegacyMigrationDone();
                return;
            }

            // Файлы, которые уже есть: их НЕЛЬЗЯ перезаписывать старыми байтами из ключа.
            // Сценарий: проход 1 записал файл, но не успел удалить ключ (сбой или закрытие VS);
            // пользователь открыл сессию и работал в ней — файл ушёл вперёд. Повторный проход
            // без этой проверки вернул бы его к старому содержимому.
            //
            // Список НЕ ПОЛУЧЕН (null) — не то же самое, что «файлов нет»: переносить в этом
            // состоянии нельзя, иначе отказ хоста открыл бы ту самую перезапись. Проход
            // считается незавершённым и повторится.
            var listed = await sessionStore.ListIdsAsync().ConfigureAwait(false);
            if (listed is null)
            {
                logger.LogWarning("Legacy session migration skipped: the session list could not be read.");
                return;
            }

            var existing = listed.ToHashSet(StringComparer.Ordinal);

            var allMigrated = true;

            foreach (var key in legacyKeys)
            {
                if (existing.Contains(key))
                {
                    // Файл уже есть и он новее ключа — переносить нечего, убираем только ключ.
                    await localStorage.RemoveItemAsync(key);
                    logger.LogInformation("Legacy session {id} already exists as a file; the stale key is removed.", key);
                    continue;
                }

                var raw = await localStorage.TryGetRawItemAsync(key);
                if (raw.Status == StorageRawItemStatus.Error)
                {
                    // Прочитать не удалось — НЕ «ключа нет». Удалить его здесь значило бы
                    // потерять сессию из-за одного сбоя interop.
                    allMigrated = false;
                    logger.LogWarning("Legacy session {id} was not read; it stays in localStorage.", key);
                    continue;
                }

                if (raw.Status == StorageRawItemStatus.Absent)
                {
                    // Ключ есть, а значения нет — переносить нечего, убираем пустышку.
                    await localStorage.RemoveItemAsync(key);
                    continue;
                }

                if (!await sessionStore.SaveAsync(key, raw.Value!).ConfigureAwait(false))
                {
                    allMigrated = false;
                    logger.LogError("Legacy session {id} was not migrated: file write failed. It stays in localStorage.", key);
                    continue;
                }

                await localStorage.RemoveItemAsync(key);
                logger.LogInformation("Legacy session {id} migrated to a file.", key);
            }

            // Флаг ставится только когда ПЕРЕНОС ЗАВЕРШЁН ЦЕЛИКОМ: иначе следующий вызов
            // повторит попытку, а не решит, что миграция уже была.
            if (allMigrated)
                MarkLegacyMigrationDone();
        }
        catch (Exception ex)
        {
            // Сбой не запоминается: следующая попытка должна случиться, а не ждать вечно
            // уже упавшую задачу.
            logger.LogWarning("Legacy session migration skipped: {message}", ex.Message);
        }
    }

    private void MarkLegacyMigrationDone()
    {
        lock (_autosaveSync)
            _legacyMigrationDone = true;
    }

    /// <summary>Миграция — одноразовая на жизнь сервиса; сбрасывается только при сбое.</summary>
    private bool _legacyMigrationDone;

    /// <summary>Идущий проход миграции (single-flight); null — прохода нет.</summary>
    private TaskCompletionSource? _legacyMigration;

    private static string GenerateSessionId() => $"session_{DateTime.Now:s}_{Guid.NewGuid():N}";

    private static ConversationSession CreateNewSession() => new() { Id = GenerateSessionId() };

    public async Task LoadLastSessionOrGenerateNewAsync()
    {
        // Первый вход в приложение — самое место для одноразового переноса старых сессий.
        await MigrateLegacySessionsAsync().ConfigureAwait(false);

        // самая свежая сессия по времени создания, закодированному в id после префикса "session_"
        var lastSessionId = (await GetAllSessionIdsAsync())
            .OrderByDescending(ParseSessionCreatedAt)
            .FirstOrDefault();

        Session = (lastSessionId is not null ? (await TryLoadSessionAsync(lastSessionId)).Session : null) ?? CreateNewSession();
    }

    private static DateTime ParseSessionCreatedAt(string id)
    {
        // Id format: "session_{yyyy-MM-ddTHH:mm:ss}_{guid}". The timestamp is the leading 19
        // characters of the payload; the suffix only guarantees uniqueness (two sessions created
        // in the same second used to share an Id and silently overwrite each other in storage).
        var payload = id[8..];
        var stamp = payload.Length >= 19 ? payload[..19] : payload;
        return DateTime.TryParseExact(stamp, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result)
            ? result
            : DateTime.MinValue;
    }

    public void Dispose()
    {
        Session.PropertyChanged -= SessionPropertyChanged;
        contextService.OnContextChanged -= OnIdeContextChanged;

        // Cannot await in a synchronous Dispose: drop the debounce timer and forget the
        // session. Callers that must not lose pending work call SaveSessionAsync first.
        lock (_autosaveSync)
        {
            _autosaveDebounce?.Cancel();
            _autosaveDebounce?.Dispose();
            _autosaveDebounce = null;
            _dirtySessions.Clear();
        }

        DetachAutosave(Session);
        // _saveGate is intentionally not disposed: an in-flight write may still release it.
    }
}
