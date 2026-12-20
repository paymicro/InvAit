namespace UIBlazor.Models;

/// <summary>
/// Изображение, приложенное к сообщению пользователя (вставка из буфера обмена).
/// Хранится в сессии (файл сессии — см. docs/dev/session-storage.md) и попадает в wire-историю запроса к LLM.
/// </summary>
public sealed record ChatImage(string MimeType, string Base64, string? FileName = null)
{
    /// <summary>
    /// Готовый data-URL: рендер в img и wire-форматы провайдеров.
    /// [JsonIgnore] обязателен: сессия сериализуется дефолтными опциями (LocalStorageService),
    /// и без атрибута base64 писался бы в файл сессии ДВАЖДЫ (Base64 + DataUrl).
    /// </summary>
    [JsonIgnore]
    public string DataUrl => $"data:{MimeType};base64,{Base64}";
}

/// <summary>
/// Сообщение, собранное полем ввода: текст + приложенные изображения.
/// Форма параметра SendMessage у AiChatInput.
/// </summary>
public sealed record OutgoingMessage(string Text, IReadOnlyList<ChatImage> Images);
