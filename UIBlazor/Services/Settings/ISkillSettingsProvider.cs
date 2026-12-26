namespace UIBlazor.Services.Settings;

public interface ISkillSettingsProvider : IBaseSettingsProvider
{
    SkillOptions Current { get; }

    Task SaveAsync();

    /// <summary>
    /// Включён ли скилл с данным именем. Неизвестное имя считается включённым:
    /// список хранит только отключённые.
    /// </summary>
    bool IsEnabled(string skillName);

    /// <summary>
    /// Переключить скилл и сохранить настройки. Сохранение немедленное (не через троттлер):
    /// от него зависит и системный промпт, и загрузка контента, а пользователь ждёт эффекта
    /// сразу после клика по чекбоксу.
    /// </summary>
    Task SetSkillEnabledAsync(string skillName, bool enabled);
}
