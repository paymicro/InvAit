using System.Globalization;

namespace UIBlazor.Options;

public class CommonOptions : BaseOptions
{
    /// <summary>
    /// Лимит одного вызова инструмента, мс. Едет в payload запроса (bash — как <c>timeoutMs</c>,
    /// MCP — так же), поэтому это не «сколько ждать в UI», а настоящий лимит команды на хосте.
    /// Клиент при этом ждёт <see cref="ToolTimeout.ClientWait"/> — строго дольше, иначе результат
    /// убитой команды теряется.
    /// </summary>
    public int ToolTimeoutMs { get; set => SetIfChanged(ref field, value); } = ToolTimeout.DefaultCommandMs;

    /// <summary>
    /// Idle window of an LLM request, in seconds. The window is re-armed after every delivered
    /// chunk, so it bounds the GAP between chunks (connect + first byte, then chunk-to-chunk),
    /// not the total generation time — a long answer with steady chunks is never cut.
    /// Non-streaming profiles have one body-read, so there the window is a total budget.
    /// <para>
    /// <c>0</c> (or any negative value) disables the timeout entirely, the same convention
    /// <see cref="ProfileOptions.ActiveProfile"/>&#39;s <c>TokensToCompress</c> uses for
    /// "unlimited". This matters because the window is the ONLY timeout of an LLM request
    /// (<see cref="UIBlazor.Services.AgentFramework.AfCompletionsAdapter"/> owns it; the
    /// transport clients get none), so there is no lower layer to fall back on.
    /// </para>
    /// </summary>
    public int HttpTimeoutSec { get; set => SetIfChanged(ref field, value); } = 100;

    public bool ShowMessageTimings { get; set => SetIfChanged(ref field, value); } = true;

    /// <summary>
    /// Whether a tool call block opens EXPANDED regardless of its state.
    /// <para>
    /// The default is <c>false</c>: a call that already finished opens collapsed to its header
    /// (icon, name, one-line summary), while a call that is still waiting for approval or running
    /// opens expanded — the user has to see what he is approving. The result arriving never flips
    /// the state, so a block the user opened stays open and one he closed stays closed.
    /// </para>
    /// <para>
    /// <c>delegate_task</c> ignores this: its body is the sub-agent branches, which collapse
    /// themselves when they finish.
    /// </para>
    /// </summary>
    public bool ToolCallExpandedByDefault { get; set => SetIfChanged(ref field, value); }

    /// <summary>
    /// Pins the transcript to the bottom ONCE, at the moment it becomes scrollable.
    /// <para>
    /// The bubbles opt out of native scroll anchoring (<c>.rz-chat-message { overflow-anchor: none }</c>),
    /// so a growing history never pulls the viewport down by itself - the <c>.anchor</c> row only
    /// keeps the view pinned once it is already inside the viewport. Without this the first long
    /// answer silently pushes its own tail below the fold.
    /// </para>
    /// <para>
    /// Deliberately ONE-SHOT: scrolling on every growth would fight a user who is reading the
    /// middle of the history. After the single hop the native anchor takes over, and an explicit
    /// scroll after sending a message is unaffected by this setting.
    /// </para>
    /// </summary>
    public bool AutoScrollOnOverflow { get; set => SetIfChanged(ref field, value); } = true;

    public string Culture { get; set => SetIfChanged(ref field, value); } = CultureInfo.CurrentCulture.Name;

    /// <summary>
    /// Retry budget of ONE turn (main agent) or one branch run (sub-agent), counted in ATTEMPTS.
    /// <para>
    /// Two kinds of failure spend it. First, failures that can succeed on a repeat:
    /// <see cref="Models.LlmApiException"/> with <c>IsRetryable</c> true (no status, <c>2xx</c>,
    /// <c>5xx</c>, <c>408</c>/<c>409</c>/<c>425</c>/<c>429</c>). A rejected request (<c>400</c>,
    /// <c>401</c>, <c>403</c>, <c>404</c> ...) and an exception that is not an
    /// <see cref="Models.LlmApiException"/> (a bug in our own code) fail on the first attempt —
    /// otherwise the budget turns into minutes of waiting for an answer that cannot change.
    /// </para>
    /// <para>
    /// Second, a SUCCESSFUL call that delivered nothing at all (no content, no reasoning, no tool
    /// calls): a silent model is not an answer, so it is retried on this same budget instead of
    /// ending the run. There is no retryability signal to read here — silence is indistinguishable
    /// from a provider hiccup, so the whole budget applies.
    /// </para>
    /// <para>
    /// The budget counts ATTEMPTS, not time, so what one attempt COSTS depends on the failure:
    /// a <c>429</c> waits a minute per attempt (capped at five) while everything else waits
    /// 2/5/10/20 s — see <see cref="Services.RetryHandler"/>.
    /// </para>
    /// </summary>
    public int MaxRetries { get; set => SetIfChanged(ref field, value); } = 10;

    public ContentFilterSettings ContentFilter { get; set => SetIfChanged(ref field, value); } = new();
}
