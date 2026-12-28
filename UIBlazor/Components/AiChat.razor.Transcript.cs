using Radzen;
using UIBlazor.Components.Chat;
using ConversationSession = UIBlazor.Models.ConversationSession;

namespace UIBlazor.Components;

public partial class AiChat : RadzenComponent
{
    private async Task ExecutePlanAsync(VisualChatMessage message)
    {
        if (!message.IsPlan) return;

        ChatService.Session.Mode = AppMode.Agent;
        await SendMessageAsync("Implement the plan.");
    }

    private Task HandleToolApprovalAsync((string MessageId, string ToolCallId, bool Approved) args)
    {
        return ToolCallHandler.HandleApprovalAsync(args.ToolCallId, args.Approved);
    }

    /// <summary>Short messages open expanded, long ones start collapsed behind "Show more".</summary>
    private static bool IsShortMessage(string content) => MessagePresentation.IsShortMessage(content);

    /// <summary>
    /// Session transcript, cached by IDENTITY + VERSION: the list is rebuilt only when the session
    /// object or <see cref="ConversationSession.Revision"/> changes. A fresh list on every render
    /// (the old behaviour) meant a copy of the whole history per frame - measurable at 500 messages,
    /// and it also made the windowed view look like a different list on every pass.
    /// <para>
    /// The key is the revision, NOT the message COUNT: a count cannot tell a replacement from a
    /// no-op. Regenerate is exactly that shape - the last assistant message is removed and the new
    /// turn message is added in the SAME event-handler batch - so one render sees "N messages"
    /// before and after, the cache answers with the pre-change list, and the transcript keeps
    /// showing the deleted answer while the new one streams into a bubble that is not in the DOM.
    /// The list only caught up on the next structural change (the "+1 message" the user saw).
    /// </para>
    /// </summary>
    private IReadOnlyList<VisualChatMessage> GetMessagesSnapshot()
    {
        var session = ChatService.Session;
        var revision = session.Revision;

        if (_messagesSnapshot is null
            || !ReferenceEquals(_messagesSnapshotSession, session)
            || _messagesSnapshotRevision != revision)
        {
            _messagesSnapshotSession = session;
            _messagesSnapshotRevision = revision;
            _messagesSnapshot = session.GetMessagesSnapshot();
        }

        return _messagesSnapshot;
    }

    private IReadOnlyList<VisualChatMessage>? _messagesSnapshot;
    private ConversationSession? _messagesSnapshotSession;

    /// <summary><see cref="ConversationSession.Revision"/> the cached snapshot was taken at.</summary>
    private long _messagesSnapshotRevision = -1;

    private static void OnEditMessage(VisualChatMessage message)
    {
        message.TempContent = message.Content;
        message.IsEditing = true;
    }

    private static void OnCancelEdit(VisualChatMessage message)
    {
        message.IsEditing = false;
        message.TempContent = string.Empty;
    }

    private async Task OnSaveEditAsync(VisualChatMessage message)
    {
        message.Content = message.TempContent;
        message.IsEditing = false;

        ChatService.Session.UpdateMessage(message.Id, message.Content);
        await ChatService.SaveSessionAsync();
        await InvokeAsync(StateHasChanged);
    }

    private async Task OnDeleteMessageAsync(VisualChatMessage message)
    {
        ChatService.Session.RemoveMessage(message.Id);
        await ChatService.SaveSessionAsync();
        await InvokeAsync(StateHasChanged);
    }

    private async Task OnRegenerateLastAsync()
    {
        var lastAssistantMessage = ChatService.Session.GetLastOrDefaultMessage(m => m.Role == ChatMessageRole.Assistant);
        if (lastAssistantMessage != null)
        {
            ChatService.Session.RemoveMessage(lastAssistantMessage.Id);
            await GetAiResponseAsync();
        }
    }
}
