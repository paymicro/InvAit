namespace Shared.Contracts;

/// <summary>
/// Метаданные скилла для системного промпта (название + описание).
/// Полное содержимое загружается только при активации скилла.
/// </summary>
public class SkillMetadata
{
    /// <summary>
    /// Название скилла из YAML frontmatter
    /// </summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Краткое описание скилла (триггер для активации)
    /// </summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>
    /// Абсолютный путь к файлу SKILL.md.
    /// <para>
    /// Нужен только UI (кнопка «открыть файл скилла» в настройках): скиллы лежат в РАЗНЫХ
    /// папках (локальные в решении, глобальные в ~/.agents/skills), поэтому одной кнопки
    /// «открыть папку скиллов» не существует.
    /// </para>
    /// </summary>
    public string FilePath { get; set; } = string.Empty;
}
