using System.ComponentModel;
using Microsoft.JSInterop;
using Radzen;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    private async Task ScrollToBottomAsync()
    {
        await Task.Yield();
        try
        {
            // Скролл — UI-операция и не должен жить на токене LLM-прогона: после отмены
            // ответа _cts остаётся cancelled до следующего GetAiResponseAsync (который сам
            // не стартует, если SendMessage упадёт раньше), и InvokeVoidAsync на этом токене
            // бросал OperationCanceledException в SendMessageAsync ДО старта нового прогона —
            // сообщения добавлялись визуально, но не отправлялись агенту и не сохранялись
            // в localStorage (до перезагрузки окна).
            await JsRuntime.InvokeVoidAsync("scrollToAnchor", CancellationToken.None);
        }
        catch (Exception ex)
        {
            // Скролл — косметика: сбой JS-моста не должен ломать конвейер сообщений.
            Logger.LogWarning(ex, "ScrollToBottomAsync failed");
        }
    }

    /// <summary>
    /// True while the JS overflow watcher is attached. Mirrors the JS side so the component can
    /// tell "already armed" from "needs arming" without a round trip.
    /// </summary>
    private bool _autoScrollWatchArmed;

    /// <summary>
    /// The container <c>.rz-chat-messages</c> holds the transcript OR the recent-sessions picker;
    /// the watcher must never attach to the picker. Written by the razor block, never re-queried in
    /// <c>OnAfterRenderAsync</c> - the DOM update is an <c>await</c>, so a message landing in that
    /// window would arm the watcher while the container still holds the picker
    /// (docs/dev/render-performance.md).
    /// </summary>
    private bool _pickerShown;

    /// <summary>
    /// Attaches the overflow watcher exactly while the TRANSCRIPT is on screen: the picker shares
    /// the container the watcher targets, so an armed watcher scrolls the sessions list and records
    /// <c>hasScroll = true</c> for it - spending the one hop the transcript is owed. Hence DETACHED
    /// (not merely disabled) on an empty session, armed fresh when the first message arrives.
    /// </summary>
    private async Task SyncAutoScrollWatchAsync()
    {
        var transcriptOnScreen = !_pickerShown;
        if (transcriptOnScreen == _autoScrollWatchArmed)
            return;

        if (transcriptOnScreen)
        {
            // Only after the JS call succeeded: the mirror is persistent, so a failed arm would
            // otherwise never be retried and the transcript would lose its one hop.
            if (!await ApplyAutoScrollSettingAsync())
                return;

            _autoScrollWatchArmed = true;
        }
        else
        {
            _autoScrollWatchArmed = false;
            StopAutoScrollWatch();
        }
    }

    /// <summary>
    /// Arms the one-shot "pin to the bottom when the transcript becomes scrollable" watcher
    /// (<c>watchChatOverflow</c> in <c>app.js</c>). The setting is read at call time, so a change in
    /// Settings re-arms the same watcher with the new value instead of restarting the chat.
    /// </summary>
    /// <returns><c>false</c> when the JS bridge refused the call - do not record the watcher as attached.</returns>
    private async Task<bool> ApplyAutoScrollSettingAsync()
    {
        try
        {
            await JsRuntime.InvokeVoidAsync("watchChatOverflow", CancellationToken.None,
                CommonSettingsProvider.Current.AutoScrollOnOverflow);
            return true;
        }
        catch (Exception ex) when (ex is JSException or ObjectDisposedException or InvalidOperationException)
        {
            // Scroll is cosmetic: a broken JS bridge must not break the transcript.
            Logger.LogWarning(ex, "watchChatOverflow failed");
            return false;
        }
    }

    /// <summary>
    /// Re-arms the watcher when the setting is toggled. Filtered by property name on purpose: every
    /// other Misc setting would otherwise re-run the JS hop for nothing.
    /// </summary>
    private void OnCommonSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(CommonOptions.AutoScrollOnOverflow))
            return;

        // The armed check is INSIDE the lambda: PropertyChanged fires on the setter's thread, so a
        // check out here could pass just before the picker detaches and then re-arm the watcher on
        // the sessions list. ContinueWith observes the failure (only three bridge exceptions are
        // filtered).
        _ = InvokeAsync(async () =>
        {
            // Not armed (picker on screen): the value is read at the next arm.
            if (_autoScrollWatchArmed)
                await ApplyAutoScrollSettingAsync();
        }).ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
    }

    /// <summary>
    /// Detaches the JS observers. Fire-and-forget by necessity (Dispose is synchronous) and the
    /// continuation observes the failure: a runtime that is already torn down by a WebView reload
    /// throws, and that must not become an unobserved task exception.
    /// </summary>
    private void StopAutoScrollWatch()
    {
        try
        {
            JsRuntime.InvokeVoidAsync("stopChatOverflowWatch", CancellationToken.None)
                .AsTask()
                .ContinueWith(static t => _ = t.Exception, TaskScheduler.Default);
        }
        catch (Exception ex) when (ex is JSException or ObjectDisposedException or InvalidOperationException)
        {
            // Cosmetic: the observers die with the page anyway.
        }
    }

    /// <summary>
    /// Scrolls the chat to a specific message and highlights it. Used for the compression
    /// summary, which is inserted into the MIDDLE of the history while the user stares at the
    /// bottom of the chat.
    /// </summary>
    private async Task ScrollToMessageAsync(string messageId)
    {
        await Task.Yield();

        // The target may be inside the archive plaque: a message that is not in the DOM cannot be
        // scrolled to, so the window is expanded first (the compression summary lands in the middle
        // of the history - exactly the case this method exists for).
        if (_messageList is not null)
            await _messageList.EnsureVisibleAsync(messageId);

        // Let Blazor render the rewritten history first, otherwise the target node is missing.
        await InvokeAsync(StateHasChanged);
        await Task.Yield();

        try
        {
            await JsRuntime.InvokeVoidAsync("scrollToMessage", CancellationToken.None, messageId);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "ScrollToMessageAsync failed");
        }
    }
}
