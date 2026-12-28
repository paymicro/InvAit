using System.IO.Abstractions;
using System.Security;

namespace ToolCore;

/// <summary>
/// Находит файлы скиллов (<c>*SKILL.md</c>) под корнем поиска.
/// <para>
/// ЛИМИТ ВЛОЖЕННОСТИ (<see cref="MaxFolderDepth"/> папок от корня поиска до папки со SKILL.md) —
/// это ПРАВИЛО, а не оптимизация: неограниченный обход затягивал в промпт тестовые и вендорные
/// скиллы из ресурсов IDE, например
/// <c>.vscode-test\vscode-win32-x64-archive-1.147.0\8a14f0cc1b\resources\app\extensions\copilot\assets\prompts\skills\</c>,
/// и модель тратила контекст на скиллы, которых пользователь не писал. 3 — ровно каноническая
/// раскладка <c>{solution}/.agents/skills/{name}/SKILL.md</c>; глобальный скилл от корня
/// <c>~/.agents</c> укладывается в 2.
/// </para>
/// <para>
/// ЦЕНА ЛИМИТА осознанна. Корень локального поиска — папка САМОГО ФАЙЛА РЕШЕНИЯ, а не корень
/// репозитория: при раскладке <c>{repo}/src/App.sln</c> это <c>{repo}/src</c>, поэтому
/// <c>{repo}/.agents/skills/{name}</c> не попадает в поиск вовсе — он ВЫШЕ корня. Внутри корня
/// потолок тоже реален: <c>{solution}/src/.agents/skills/{name}</c> — это 4 уровня. Скиллы
/// проекта должны лежать рядом с файлом решения.
/// </para>
/// <para>
/// Двойник этого класса — <c>findSkillFiles</c> в <c>VSCode/src/toolHandlers/skills.ts</c>: у
/// хостов нет общего кода, поэтому правку правила глубины, сегмента <c>skills</c>, списка
/// пропускаемых папок или порядка обхода нужно делать в ОБОИХ местах.
/// </para>
/// </summary>
public sealed class SkillDiscovery
{
    /// <summary>
    /// Максимум уровней папок между корнем поиска и папкой, в которой ЛЕЖИТ файл скилла:
    /// <c>.agents/skills/{name}</c> — это 3.
    /// </summary>
    public const int MaxFolderDepth = 3;

    private const string SkillFileSuffix = "SKILL.md";
    private const string SkillsSegment = "skills";

    /// <summary>
    /// Папки, в которые обход не заходит: те же имена, что <c>SKIP_DIRS</c> в
    /// <c>VSCode/src/toolHandlers/types.ts</c>. Без списка <c>node_modules/skills/{name}</c>
    /// попадал бы в промпт — ровно тот класс мусора, ради которого введён лимит глубины.
    /// </summary>
    private static readonly string[] _skippedFolders = ["node_modules", "bin", "obj", "out", "TestResults"];

    private readonly IFileSystem _fs;

    /// <summary>
    /// Имена папок уже выданных скиллов. Живёт в экземпляре, а не приходит параметром: правило
    /// «сравнение БЕЗ учёта регистра» — часть инварианта, и вызывающий хост не должен иметь
    /// возможности его нарушить. Один экземпляр = один проход обнаружения (локальный корень, затем
    /// глобальный), поэтому локальный скилл затеняет глобальный с тем же именем.
    /// </summary>
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);

    public SkillDiscovery(IFileSystem? fs = null) => _fs = fs ?? new FileSystem();

    /// <summary>
    /// Файлы скиллов под <paramref name="root"/> в детерминированном порядке (папки и файлы
    /// сортируются). Вызовы на ОДНОМ экземпляре делят множество выданных имён, поэтому
    /// одноимённый скилл из второго корня пропускается: иначе модель получила бы два скилла с
    /// одним именем, и второй был бы недостижим — <c>read_skill_content</c> ищет по имени.
    /// <para>
    /// Несуществующий или нечитаемый корень не ошибка: метод возвращает пустой список, а не
    /// бросает — отсутствие <c>.agents</c> в решении это нормальное состояние проекта.
    /// </para>
    /// </summary>
    public List<string> FindSkillFiles(string? root)
    {
        var found = new List<string>();
        if (string.IsNullOrEmpty(root))
            return found;

        try
        {
            if (!_fs.Directory.Exists(root))
                return found;

            Walk(root!, new List<string>(), found);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException
                                      or ArgumentException or NotSupportedException)
        {
            // Корень, который не читается (или не является допустимым путём), — это «скиллов
            // здесь нет», а не отказ всего get_skills_metadata.
        }

        return found;
    }

    private void Walk(string directory, List<string> segments, List<string> found)
    {
        string[] directories;
        string[] files;
        try
        {
            directories = _fs.Directory.GetDirectories(directory);
            files = _fs.Directory.GetFiles(directory);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException)
        {
            // Нечитаемая папка не повод потерять остальное дерево (и промпт целиком).
            return;
        }

        // Файловая система порядок не обещает, а победитель затенения не должен зависеть от нее
        // и от локали машины, поэтому порядок задаётся здесь. Компаратор — ординальный без учёта
        // регистра, как и сравнение имён: локаль-зависимый (collation) дал бы разный победитель
        // на разных машинах. Двойник в JS повторяет именно эту свёртку (в ASCII-буквах): полного
        // паритета для не-ASCII имён нет и быть не может (JS сворачивает ı в I, а CLR — нет).
        Array.Sort(directories, StringComparer.OrdinalIgnoreCase);
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);

        // 'segments' — имена папок от корня ВНУТРЬ до 'directory' (на корневом вызове пуст),
        // поэтому длина — это вложенность самой 'directory'.
        var depth = segments.Count;
        var inSkillsFolder = segments.Any(s => string.Equals(s, SkillsSegment, StringComparison.OrdinalIgnoreCase));

        // Файл в самом корне — не скилл (папки скилла нет, её имя было бы именем корня), и без
        // сегмента 'skills' — тоже: скилл живёт в папке скиллов, а случайный SKILL.md в дереве
        // документов ничего не описывает.
        if (depth > 0 && inSkillsFolder)
        {
            var folderName = _fs.Path.GetFileName(directory);
            foreach (var file in files)
            {
                if (!_fs.Path.GetFileName(file).EndsWith(SkillFileSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (_seen.Add(folderName))
                    found.Add(file);
            }
        }

        // На глубине MaxFolderDepth спускаться уже нельзя: её подпапка была бы 4-й.
        if (depth >= MaxFolderDepth)
            return;

        foreach (var child in directories)
        {
            if (IsSkippedFolder(child))
                continue;

            segments.Add(_fs.Path.GetFileName(child));
            Walk(child, segments, found);
            segments.RemoveAt(segments.Count - 1);
        }
    }

    private bool IsSkippedFolder(string path)
    {
        var name = _fs.Path.GetFileName(path);
        return _skippedFolders.Any(skipped => string.Equals(skipped, name, StringComparison.OrdinalIgnoreCase));
    }
}
