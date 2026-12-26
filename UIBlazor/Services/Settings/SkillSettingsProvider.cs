namespace UIBlazor.Services.Settings;

/// <summary>
/// Настройки скиллов: какие из найденных на диске скиллов пользователь отключил.
/// <para>
/// Отдельный провайдер, а не часть <see cref="ToolManager"/>, потому что <see cref="ISkillService"/>
/// обязан читать это состояние, а <see cref="IToolManager"/> уже зависит от <c>BuiltInAgent</c>,
/// который зависит от <see cref="ISkillService"/> — расширение <see cref="ToolManager"/> замкнуло бы
/// DI-цикл.
/// </para>
/// </summary>
public class SkillSettingsProvider(
    ILocalStorageService storage,
    ILogger<SkillSettingsProvider> logger)
    : BaseSettingsProvider<SkillOptions>(storage, logger, "SkillSettings"), ISkillSettingsProvider
{
    public override async Task ResetAsync()
    {
        // На месте — по той же причине, что и в SetSkillEnabledAsync: переприсваивание
        // подняло бы PropertyChanged и дало второе сохранение через троттлер.
        (Current.DisabledSkills ??= []).Clear();
        await SaveAsync();
    }

    public bool IsEnabled(string skillName)
    {
        if (string.IsNullOrEmpty(skillName))
            return true;

        // `?? []` — не перестраховка: BaseSettingsProvider копирует загруженный объект
        // ПО СВОЙСТВАМ, и «DisabledSkills: null» в localStorage затрёт инициализатор `= []`.
        // IsEnabled зовётся на каждой сборке промпта и на каждом нажатии клавиши в слэш-меню,
        // то есть один битый ключ уронил бы весь чат.
        return !(Current.DisabledSkills ?? []).Contains(skillName, StringComparer.OrdinalIgnoreCase);
    }

    public async Task SetSkillEnabledAsync(string skillName, bool enabled)
    {
        if (string.IsNullOrEmpty(skillName))
            return;

        // Список мутируется НА МЕСТЕ, а не переприсваивается: присваивание подняло бы
        // PropertyChanged, троттлер сохранил бы ещё раз через 750 мс, и один клик по чекбоксу
        // дал бы два сохранения и два OnSaved (то есть две инвалидации кэша промпта).
        var disabled = Current.DisabledSkills ??= [];
        disabled.RemoveAll(n => string.Equals(n, skillName, StringComparison.OrdinalIgnoreCase));

        if (!enabled)
        {
            disabled.Add(skillName);
        }

        await SaveAsync();
    }
}
