namespace UIBlazor.Options;

public class SkillOptions : BaseOptions
{
    /// <summary>
    /// Имена скиллов, отключённых пользователем в настройках.
    /// <para>
    /// Храним именно список ОТКЛЮЧЁННЫХ, а не включённых: скиллы появляются и исчезают на диске
    /// (папки <c>.agents/skills</c>), и новый скилл должен работать сразу, без визита в настройки.
    /// Список включённых молча выключил бы всё, что появилось после последнего сохранения.
    /// </para>
    /// </summary>
    public List<string> DisabledSkills { get; set => SetIfChanged(ref field, value); } = [];
}
