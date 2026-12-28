using System.ComponentModel;
using Microsoft.JSInterop;
using Radzen;
using ConversationSession = UIBlazor.Models.ConversationSession;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    protected override async Task OnInitializedAsync()
    {
        await base.OnInitializedAsync();

        _dotNetRef = DotNetObjectReference.Create(this);
        ChatService.SessionChanged += HandleSessionChanged;
        ChatService.CompressionStarted += OnCompressionStarted;
        ChatService.CompressionCompleted += OnCompressionCompleted;
        SubAgentExecutor.SubAgentStateChanged += OnSubAgentStateChanged;
        ToolCallHandler.ApprovalRequired += OnApprovalRequired;
        CommonSettingsProvider.Current.PropertyChanged += OnCommonSettingsChanged;
        UiErrorLogger.EntryLogged += OnErrorLogged;

        ToolManager.RegisterAllTools();
        await VsBridge.InitializeAsync();
        await InvokeAsync(StateHasChanged);
    }

    private void HandleSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ConversationSession))
            return;

        // Очередь привязана к тому разговору, в котором её набрали: ни /compress, ни ответ на
        // отложенное сообщение не должны сработать над чужой историей. Чистится здесь, а не
        // только в NewSessionAsync: сессию меняет и загрузка из списка (LoadSessionAsync).
        _compressQueued = false;
        _messageQueued = false;

        // No history walk here anymore: the transcript is windowed and every message is prepared
        // lazily on its first materialisation (MessageListView -> MessagePresentation). A full pass
        // over 500 messages on this path was one of the blocks that made the WebView2 watchdog
        // kill the renderer.
        _messagesSnapshot = null;
        InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// Called when a sub-agent's state changes during execution.
    /// Triggers Blazor re-render so the ToolCallBlock component can pick up
    /// the newly-attached SubAgentMessage, subscribe to its StateChanged event,
    /// and render the SubAgentView with live updates.
    /// Also checks if the sub-agent has a pending tool call requiring user action.
    /// </summary>
    private void OnSubAgentStateChanged(SubAgentMessage subAgent)
    {
        // Check if sub-agent has a tool call requiring user action
        if (!string.IsNullOrEmpty(subAgent.PendingToolCallId))
        {
            var toolCallId = subAgent.PendingToolCallId;
            subAgent.PendingToolCallId = null; // Clear to avoid duplicate notifications
            _ = InvokeAsync(async () =>
            {
                try
                {
                    await HandleApprovalRequiredAsync(toolCallId, isSubAgent: true);
                }
                catch (Exception ex)
                {
                    Logger.LogError(ex, "Error handling sub-agent approval notification");
                }
            });
        }

        InvokeAsync(StateHasChanged);
    }

    /// <summary>
    /// Called when the main agent's ToolCallHandler has a tool requiring approval or ask_user.
    /// </summary>
    private void OnApprovalRequired(string toolCallId)
    {
        _ = InvokeAsync(async () =>
        {
            try
            {
                await HandleApprovalRequiredAsync(toolCallId, isSubAgent: false);
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "Error handling approval notification");
            }
        });
    }

    /// <summary>
    /// Handles a tool call that requires user action (approval or ask_user).
    /// Shows a notification and scrolls to the tool call element with highlight.
    /// </summary>
    private async Task HandleApprovalRequiredAsync(string toolCallId, bool isSubAgent)
    {
        // Show notification
        NotificationService.NotifyWarning(UiErrorLogger, isSubAgent
            ? $"{SharedResource.SubAgent}: {SharedResource.ApproveRequired}"
            : SharedResource.ApproveRequired, null, "Approval");

        // Wait for Blazor to render the tool call block, then scroll to it
        await Task.Yield();
        await InvokeAsync(StateHasChanged);
        await Task.Yield();
        await JsRuntime.InvokeVoidAsync("scrollToToolCall", toolCallId);
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            await JsRuntime.InvokeVoidAsync("setChatHandler", _dotNetRef);
        }

        // One-shot pin to the bottom when the transcript becomes scrollable. Armed here (not in
        // OnInitialized) because the watcher needs the transcript element to exist - and only
        // while the TRANSCRIPT is on screen: an empty session shows the recent-sessions picker in
        // the same container, where the watcher would scroll the sessions list instead.
        await SyncAutoScrollWatchAsync();
    }

    private async Task OnProfileChangeAsync(object value)
    {
        var profileId = value as string;
        if (!string.IsNullOrEmpty(profileId))
        {
            await ProfileManager.ActivateProfileAsync(profileId);
            NotificationService.Notify(new NotificationMessage
            {
                Severity = NotificationSeverity.Info,
                Summary = "Profile Changed",
                Detail = "Active profile updated.",
                Duration = 1000,
                ShowProgress = true,
            });
        }
    }

    private async Task OnShowSettingsAsync()
    {
        _callSettings = true; // для отрисовки анимации кнопки IsBusy
        await InvokeAsync(StateHasChanged);
        await Task.Yield();

        await DialogService.OpenSideAsync<SettingsDialog>(SharedResource.Settings,
            options: new SideDialogOptions
            {
                CloseDialogOnOverlayClick = true,
                Resizable = true,
                Position = DialogPosition.Right,
                MinHeight = 250.0,
                MinWidth = 400.0
            });

        _callSettings = false;
    }

    public override void Dispose()
    {
        base.Dispose();

        _dotNetRef?.Dispose();
        ChatService.SessionChanged -= HandleSessionChanged;
        ChatService.CompressionStarted -= OnCompressionStarted;
        ChatService.CompressionCompleted -= OnCompressionCompleted;
        SubAgentExecutor.SubAgentStateChanged -= OnSubAgentStateChanged;
        ToolCallHandler.ApprovalRequired -= OnApprovalRequired;
        CommonSettingsProvider.Current.PropertyChanged -= OnCommonSettingsChanged;
        UiErrorLogger.EntryLogged -= OnErrorLogged;

        StopAutoScrollWatch();

        _cts?.Cancel();
        _cts?.Dispose();

        GC.SuppressFinalize(this);
    }
}
