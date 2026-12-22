namespace UIBlazor.Models;

/// <summary>
/// What a technical note (<see cref="VisualChatMessage.IsTechnical"/>) reports: the divider row
/// picks its title, icon and accent from it.
/// <para>
/// Persisted with the session, so the values are a file format: <see cref="Retry"/> stays 0 because
/// every note written before this enum existed was a retry note, and a missing field must read as
/// one.
/// </para>
/// </summary>
public enum TechnicalNoteKind
{
    /// <summary>A transport retry about to happen, or the terminal empty-response line.</summary>
    Retry = 0,

    /// <summary>An ERROR-level log entry duplicated into the transcript.</summary>
    Error = 1
}
