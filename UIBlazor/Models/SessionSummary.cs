namespace UIBlazor.Models;

/// <summary>
/// A lightweight summary of a conversation session for display in lists.
/// </summary>
public class SessionSummary
{
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Дата начала сессии — дата её первого сообщения (см.
    /// <see cref="ConversationSession.CreatedAt"/>), а не момент открытия чата.
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.Now;

    /// <summary>
    /// The first user message in the session, truncated for display.
    /// </summary>
    public string FirstUserMessage { get; set; } = string.Empty;

    /// <summary>
    /// Папка, в которой сессия работала (см. <see cref="ConversationSession.Workspace"/>).
    /// Пустая строка = «неизвестно»; сравнивать через <see cref="WorkspacePath.AreSame"/>, а не
    /// напрямую — «неизвестно» не совпадает ни с чем.
    /// </summary>
    public string Workspace { get; set; } = string.Empty;
}
