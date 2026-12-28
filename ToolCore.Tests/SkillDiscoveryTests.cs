using System.IO.Abstractions.TestingHelpers;

namespace ToolCore.Tests;

/// <summary>
/// Обнаружение скиллов: лимит вложенности папок, правило сегмента <c>skills</c> и дедупликация по
/// имени папки. Лимит — правило, а не оптимизация: без него в промпт попадали тестовые скиллы из
/// ресурсов IDE (<c>.vscode-test/.../copilot/assets/prompts/skills/</c>).
/// </summary>
public class SkillDiscoveryTests
{
    private const string _solution = @"C:\ws";
    private const string _agentsRoot = @"C:\Users\dev\.agents";

    /// <summary>
    /// Литералы остаются Windows-образными, а в мок идут через <see cref="MockPaths"/>: на Unix
    /// такой путь не абсолютный, и всё дерево молча оказалось бы вне корня поиска.
    /// </summary>
    private static MockFileSystem Tree(params string[] skillPaths)
    {
        var data = new Dictionary<string, MockFileData>
        {
            [MockPaths.Mock(_solution + @"\.gitkeep")] = new MockFileData(string.Empty),
            [MockPaths.Mock(_agentsRoot + @"\.gitkeep")] = new MockFileData(string.Empty),
        };
        foreach (var path in skillPaths)
            data[MockPaths.Mock(path)] = new MockFileData("---\nname: x\ndescription: y\n---\n");
        return new MockFileSystem(data);
    }

    private static List<string> Find(MockFileSystem fs, string root)
        => new SkillDiscovery(fs).FindSkillFiles(MockPaths.Mock(root));

    [Fact]
    public void CanonicalLocalLayout_IsFound()
    {
        var fs = Tree(_solution + @"\.agents\skills\code-review\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
        Assert.StartsWith(MockPaths.Mock(_solution), found[0]);
    }

    [Fact]
    public void GlobalLayout_FromAgentsRoot_IsFound()
    {
        // Корень — ~/.agents, а не ~/.agents/skills: так хосты считают раскладку, и тогда
        // .agents/skills/{name} — те же 3 уровня, что и локальный скилл.
        var fs = Tree(_agentsRoot + @"\skills\deploy\SKILL.md");

        var found = Find(fs, _agentsRoot);

        Assert.Single(found);
    }

    [Fact]
    public void FolderAtMaxDepth_IsFound_AndDeeper_IsNot()
    {
        // .agents/skills/{name} = 3 (канонический), .agents/skills/a/b/{name} = 5 — глубже лимита.
        var fs = Tree(
            _solution + @"\.agents\skills\at-limit\SKILL.md",
            _solution + @"\.agents\skills\a\b\deeper\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
        Assert.Contains("at-limit", found[0]);
    }

    [Fact]
    public void VendorSkillsTree_IsNotDiscovered()
    {
        // Реальный путь из ресурсов VS Code: раньше такой файл попадал в промпт.
        var fs = Tree(
            _solution + @"\.vscode-test\vscode-win32-x64-archive-1.147.0\8a14f0cc1b\resources\app\extensions\copilot\assets\prompts\skills\vendor\SKILL.md",
            _solution + @"\.agents\skills\mine\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
        Assert.Contains("mine", found[0]);
    }

    [Fact]
    public void SkillFile_WithoutSkillsSegment_IsIgnored()
    {
        // Случайный SKILL.md в дереве документов скиллом не является: папка скилла обязана
        // иметь сегмент 'skills'.
        var fs = Tree(
            _solution + @"\docs\SKILL.md",
            _solution + @"\docs\sub\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Empty(found);
    }

    [Fact]
    public void SkillFile_InRootItself_IsIgnored()
    {
        // У файла в корне нет папки скилла — имя скилла было бы именем корня.
        var fs = Tree(_solution + @"\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Empty(found);
    }

    [Fact]
    public void SegmentSkills_IsCaseInsensitive()
    {
        var fs = Tree(_solution + @"\.agents\Skills\nu\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
    }

    [Fact]
    public void LocalSkill_ShadowsGlobalOneWithTheSameName()
    {
        // Один seen-set на оба корня: иначе модель получила бы два скилла с одним именем, и
        // второй был бы недостижим (read_skill_content ищет по имени).
        var fs = Tree(
            _solution + @"\.agents\skills\deploy\SKILL.md",
            _agentsRoot + @"\skills\deploy\SKILL.md");
        // Множество имён живёт в экземпляре: один экземпляр — один проход по обоим корням.
        var discovery = new SkillDiscovery(fs);

        var local = discovery.FindSkillFiles(MockPaths.Mock(_solution));
        var global = discovery.FindSkillFiles(MockPaths.Mock(_agentsRoot));

        Assert.Single(local);
        Assert.Empty(global);
    }

    [Fact]
    public void SameNameInOneRoot_SecondFolderIsSkipped()
    {
        // Два одинаковых имени В ОДНОМ корне: вендорная папка рядом со своей. Множество имён
        // пропускает вторую папку, и в промпте не появляется два скилла с одним именем.
        // Вендорная папка заведена ПЕРВОЙ: иначе победа .agents доказывалась бы порядком
        // вставки, а не сортировкой обхода.
        var fs = Tree(
            _solution + @"\vendor\skills\dup\SKILL.md",
            _solution + @"\.agents\skills\dup\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
        Assert.Contains(MockPaths.Mock(_solution + @"\.agents"), found[0]);
    }

    [Fact]
    public void SameName_DifferingInCase_IsSkippedToo()
    {
        // Сравнение имён без учёта регистра — инвариант, поэтому Deploy и deploy — один скилл.
        var fs = Tree(
            _solution + @"\.agents\skills\Deploy\SKILL.md",
            _solution + @"\vendor\skills\deploy\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
    }

    [Fact]
    public void FolderOneLevelDeeperThanTheLimit_IsNotDiscovered()
    {
        // .agents/skills/{name} — 3, значит .agents/skills/a/b — уже 4.
        var fs = Tree(_solution + @"\.agents\skills\a\b\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Empty(found);
    }

    [Fact]
    public void SkillsFolderUnderNodeModules_IsSkipped()
    {
        // Без списка пропускаемых папок node_modules/skills/{name} попал бы в промпт —
        // ровно тот мусор, ради которого введён лимит глубины.
        var fs = Tree(
            _solution + @"\node_modules\skills\pkg\SKILL.md",
            _solution + @"\bin\skills\pkg2\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Empty(found);
    }

    [Fact]
    public void MissingRoot_ReturnsEmpty_WithoutThrowing()
    {
        var fs = Tree();

        var found = Find(fs, @"C:\does-not-exist");

        Assert.Empty(found);
    }

    [Fact]
    public void NameCompare_FoldsToUpper_AsOrdinalIgnoreCase()
    {
        // `Apps` vs `_vendor`: при свёртке в ВЕРХНИЙ регистр APPS < _VENDOR (0x5F после Z), а
        // при свёртке в нижний побеждает `_vendor`. Правило — OrdinalIgnoreCase, и двойник в
        // VS Code обязан дать того же победителя.
        var fs = Tree(
            _solution + @"\_vendor\skills\dup\SKILL.md",
            _solution + @"\Apps\skills\dup\SKILL.md");

        var found = Find(fs, _solution);

        Assert.Single(found);
        Assert.Contains("Apps", found[0]);
    }

    [Fact]
    public void Order_IsDeterministic_RegardlessOfFileSystemOrder()
    {
        // Два хоста обязаны согласиться, какой скилл затеняет одноимённый, — порядок задаёт код,
        // а не файловая система.
        var fs = Tree(
            _solution + @"\.agents\skills\zeta\SKILL.md",
            _solution + @"\.agents\skills\alpha\SKILL.md",
            _solution + @"\skills\beta\SKILL.md");

        var found = Find(fs, _solution);

        // Обход в глубину, папки на каждом уровне по алфавиту: .agents раньше skills.
        Assert.Equal(
            new[] { "alpha", "zeta", "beta" },
            found.Select(p => Path.GetFileName(Path.GetDirectoryName(p) ?? string.Empty)).ToArray());
    }
}
