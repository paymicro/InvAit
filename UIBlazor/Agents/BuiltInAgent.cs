namespace UIBlazor.Agents;

public class BuiltInAgent(IVsBridge vsBridge, ISkillService skillService, IInternalExecutor internalExecutor, IContextService contextService, ICommonSettingsProvider commonSettings)
{
    private readonly IContextService _contextService = contextService;

    public IReadOnlyList<Tool> Tools =
    [
        // File operations
        new()
        {
            Name = BuiltInToolEnum.ReadFiles,
            DisplayName = SharedResource.ToolReadFiles,
            Icon = "fa-solid fa-file-lines",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.ReadFiles)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.ReadFiles, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.ReadOpenFile,
            DisplayName = SharedResource.ToolReadOpenFile,
            Icon = "fa-solid fa-file-circle-check",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.ReadOpenFile)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.ReadOpenFile, null, c)
        },
        new()
        {
            Name = BuiltInToolEnum.CreateFile,
            DisplayName = SharedResource.ToolCreateFile,
            Icon = "fa-solid fa-file-circle-plus",
            Category = ToolCategory.WriteFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.CreateFile)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.CreateFile, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.EditFile,
            DisplayName = SharedResource.ToolEditFile,
            Icon = "fa-solid fa-pen",
            Category = ToolCategory.WriteFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.EditFile)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.EditFile, args, c)
        },
        
        // Search and navigation
        new()
        {
            Name = BuiltInToolEnum.SearchFiles,
            DisplayName = SharedResource.ToolSearchFiles,
            Icon = "fa-solid fa-folder-tree",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.SearchFiles)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.SearchFiles, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.Grep,
            DisplayName = SharedResource.ToolGrepSearch,
            Icon = "fa-solid fa-magnifying-glass-chart",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.Grep)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.Grep, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.FindDeclarations,
            DisplayName = SharedResource.ToolFindDeclarations,
            Icon = "fa-solid fa-sitemap",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.FindDeclarations)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.FindDeclarations, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.FindReferences,
            DisplayName = SharedResource.ToolFindReferences,
            Icon = "fa-solid fa-sitemap",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.FindReferences)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.FindReferences, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.Dir,
            DisplayName = SharedResource.ToolDir,
            Icon = "fa-solid fa-folder-open",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.Dir)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.Dir, args, c)
        },
        
        // Project and build
        new()
        {
            Name = BuiltInToolEnum.Build,
            DisplayName = SharedResource.ToolBuild,
            Icon = "fa-solid fa-hammer",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.Build)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.Build, null, c)
        },
        new()
        {
            Name = BuiltInToolEnum.RunTests,
            DisplayName = SharedResource.ToolRunTests,
            Icon = "fa-solid fa-flask",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.RunTests)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.RunTests, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.GetErrors,
            DisplayName = SharedResource.ToolGetErrors,
            Icon = "fa-solid fa-triangle-exclamation",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.GetErrors)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.GetErrors, null, c)
        },
        new()
        {
            Name = BuiltInToolEnum.GetProjectInfo,
            DisplayName = SharedResource.ToolGetProjectInfo,
            Icon = "fa-solid fa-circle-info",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.GetProjectInfo)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.GetProjectInfo, args, c)
        },
        new()
        {
            Name = BuiltInToolEnum.GetSolutionStructure,
            DisplayName = SharedResource.ToolGetSolutionStructure,
            Icon = "fa-solid fa-diagram-project",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.GetSolutionStructure)),
            ExecuteAsync = (_, c) => GetSolutionStructureAsync(contextService, vsBridge, c)
        },
        
        // Execution
        new()
        {
            Name = BuiltInToolEnum.Bash,
            DisplayName = SharedResource.ToolBash,
            Category = ToolCategory.Execution,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.Bash)),
            // Лимит команды — из настроек, а не константа хоста: аргументы дополняются здесь,
            // потому что делегат — единственное место, где строка аргументов живёт ТОЛЬКО до
            // отправки. Правка ToolCall.Function.Arguments попала бы в транскрипт (BuildWire
            // отправляет аргументы обратно модели) и в отображение вызова.
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(
                BuiltInToolEnum.Bash, WithToolTimeout(args, commonSettings.Current.ToolTimeoutMs), c)
        },
        
        // Git operations — это те же bash-команды, поэтому лимит у них тот же: из настроек.
        // Без инъекции значение приходило бы только из аргументов модели, то есть модель решала бы
        // за пользователя, сколько может идти его git.
        new()
        {
            Name = BuiltInToolEnum.GitStatus,
            DisplayName = SharedResource.ToolGitStatus,
            Icon = "fa-solid fa-code-branch",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.GitStatus)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(
                BuiltInToolEnum.GitStatus, WithToolTimeout(args, commonSettings.Current.ToolTimeoutMs), c)
        },
        new()
        {
            Name = BuiltInToolEnum.GitLog,
            DisplayName = SharedResource.ToolGitLog,
            Icon = "fa-solid fa-code-branch",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.GitLog)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(
                BuiltInToolEnum.GitLog, WithToolTimeout(args, commonSettings.Current.ToolTimeoutMs), c)
        },
        new()
        {
            Name = BasicEnum.SwitchMode,
            DisplayName = SharedResource.ToolSwitchMode,
            Category = ToolCategory.ModeSwitch,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.SwitchMode)),
            ExecuteAsync = (args, c) => internalExecutor.ExecuteToolAsync(BasicEnum.SwitchMode, args, c)
        },

        // Skills
        new()
        {
            Name = BasicEnum.ReadSkillContent,
            DisplayName = SharedResource.ToolReadSkillContent,
            Icon = "fa-solid fa-wand-magic-sparkles",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.ReadSkillContent)),
            ExecuteAsync = skillService.LoadSkillContentMarkDownAsync
        },
        new()
        {
            Name = BuiltInToolEnum.DeleteFile,
            DisplayName = SharedResource.ToolDeleteFile,
            Category = ToolCategory.DeleteFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.DeleteFile)),
            ExecuteAsync = (args, c) => vsBridge.ExecuteToolAsync(BuiltInToolEnum.DeleteFile, args, c)
        },

        // User interaction
        new()
        {
            Name = BasicEnum.AskUser,
            DisplayName = SharedResource.ToolAskUser,
            Icon = "fa-solid fa-comments",
            Category = ToolCategory.ReadFiles,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.AskUser)),
            ExecuteAsync = (args, c) => internalExecutor.ExecuteToolAsync(BasicEnum.AskUser, args, c)
        },

        // Multi-agent
        new()
        {
            Name = BuiltInToolEnum.DelegateTask,
            DisplayName = SharedResource.ToolDelegateTask,
            Category = ToolCategory.SubAgent,
            NativeTool = BuiltInToolDefs.MapMethodToTool(nameof(BuiltInToolDefs.DelegateTask)),
            ExecuteAsync = (args, c) => internalExecutor.ExecuteToolAsync(BuiltInToolEnum.DelegateTask, args, c),
            ExecuteWithContextAsync = (args, toolCall, c) => internalExecutor.ExecuteToolAsync(BuiltInToolEnum.DelegateTask, args, toolCall, c)
        }
    ];

    /// <summary>
    /// Добавляет в аргументы инструмента поле <c>timeoutMs</c> из настроек — хост возьмёт лимит
    /// оттуда вместо своей константы.
    /// <para>
    /// Значение ставится ПОСЛЕ копирования аргументов модели, поэтому одноимённое поле, если оно
    /// просочилось из ответа LLM, перекрывается настройкой: таймаут — решение пользователя, а не
    /// модели. Кривой/отсутствующий JSON не ошибка: аргументов нет — добавится только таймаут,
    /// и хост сам вернёт «Command is required».
    /// </para>
    /// </summary>
    internal static string? WithToolTimeout(string? argsJson, int timeoutMs)
    {
        var args = new Dictionary<string, object>(JsonUtils.DeserializeParameters(argsJson))
        {
            ["timeoutMs"] = timeoutMs
        };

        return JsonUtils.SerializeCompact(args);
    }

    /// <summary>
    /// Returns the solution structure as a formatted ASCII tree.
    /// Uses <see cref="SolutionTreeBuilder"/> + <see cref="SolutionTreeFormatter"/>
    /// on data from <see cref="IContextService.CurrentContext"/> — the same source
    /// used by <see cref="SystemPromptBuilder.BuildSolutionFiles"/>.
    /// Falls back to the VS bridge (flat path list) when context is not yet available.
    /// </summary>
    private static async Task<VsToolResult> GetSolutionStructureAsync(
        IContextService contextService,
        IVsBridge vsBridge,
        CancellationToken c)
    {
        var context = contextService.CurrentContext;

        if (context is null || context.SolutionFiles.Count == 0)
        {
            return await vsBridge.ExecuteToolAsync(BuiltInToolEnum.GetSolutionStructure, null, c);
        }

        var tree = SolutionTreeBuilder.Build(
            context.SolutionFiles,
            context.SolutionProjects,
            context.SolutionPath);
        var formatted = SolutionTreeFormatter.Format(tree);

        return new VsToolResult
        {
            Name = BuiltInToolEnum.GetSolutionStructure,
            Result = formatted,
            Success = true
        };
    }
}
