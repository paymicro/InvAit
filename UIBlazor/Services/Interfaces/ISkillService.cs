namespace UIBlazor.Services.Interfaces;

public interface ISkillService
{
    /// <summary>
    /// Получить метаданные всех скиллов (только название + описание для системного промпта)
    /// </summary>
    Task<List<SkillMetadata>> GetSkillsMetadataAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Загрузить полное содержимое скилла (только при активации)
    /// </summary>
    Task<VsToolResult> LoadSkillContentMarkDownAsync(string args, CancellationToken cancellationToken);

    /// <summary>
    /// Форматировать метаданные скиллов для системного промпта
    /// </summary>
    string FormatSkillsForSystemPrompt(List<SkillMetadata> skills);

    /// <summary>
    /// Включён ли скилл в настройках. Отключённый скилл не попадает в системный промпт
    /// и не загружается ни тулом <c>read_skill_content</c>, ни слэш-командой.
    /// </summary>
    bool IsSkillEnabled(string skillName);

    /// <summary>
    /// Сбросить кеш метаданных и содержимого и перечитать список скиллов с диска
    /// (кнопка обновления во вкладке настроек). Возвращает свежий список.
    /// </summary>
    Task<List<SkillMetadata>> RefreshCacheAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Событие после перечитывания списка скиллов с диска.
    /// <para>
    /// Нужно потому, что состав списка меняется БЕЗ сохранения настроек: скилл появился или
    /// исчез на диске. Без него кэш системного промпта остался бы со старым списком до
    /// следующего push контекста, а слэш-меню — со старым составом до перезагрузки WebView.
    /// </para>
    /// </summary>
    event Action? OnSkillsChanged;
}
