namespace UIBlazor.Models;

public class ConnectionProfile : BaseOptions
{
    public string Id { get; init => SetIfChanged(ref field, value); } = Guid.NewGuid().ToString();

    public string Name { get; set => SetIfChanged(ref field, value); } = "New Profile";

    /// <summary>
    /// Тип API: Chat Completions (/v1/chat/completions) или Responses (/v1/responses).
    /// Определяет протокол, по которому <see cref="Services.AfChatClientFactory"/> строит IChatClient.
    /// </summary>
    public ApiProvider ApiProviderType { get; set => SetIfChanged(ref field, value); } = ApiProvider.ChatCompletions;

    public string Endpoint { get; set => SetIfChanged(ref field, PrepareEndpoint(value)); } = string.Empty;

    public string ApiKey { get; set => SetIfChanged(ref field, value); } = string.Empty;

    public string ApiKeyHeader { get; set => SetIfChanged(ref field, value); } = "Authorization";

    public string Model { get; set => SetIfChanged(ref field, value); } = "---";

    public List<string> AvailableModels { get; set => SetIfChanged(ref field, value); } = [];

    public float Temperature { get; set => SetIfChanged(ref field, MathF.Round(value, 2)); } = 0.7f;

    public List<HeaderModel> ExtraHeaders { get; set => SetIfChanged(ref field, value); } = [];

    /// <summary>
    /// Максимальное количество токенов для следующего ответа модели
    /// </summary>
    public int MaxTokens { get; set => SetIfChanged(ref field, value); } = 10_000;

    /// <summary>
    /// Максимальное количество токенов для запуска компрессии
    /// </summary>
    public int TokensToCompress { get; set => SetIfChanged(ref field, value); } = 0;

    /// <summary>
    /// Максимальный бюджет токенов для одного субагента (delegate_task).
    /// 0 — ограничение отключено (субагент ограничен только MaxIterations).
    /// </summary>
    public int MaxTokensPerSubAgent { get; set => SetIfChanged(ref field, value); } = 0;

    /// <summary>
    /// Максимальное количество итараций(вызовов) для одного субагента (delegate_task).
    /// 0 — ограничение отключено.
    /// </summary>
    public int MaxIterationsPerSubAgent { get; set => SetIfChanged(ref field, value); } = 50;

    /// <summary>
    /// Минимальная длина ответа субагента (delegate_task) в символах. Ответ короче — признак того,
    /// что модель зациклилась в размышлениях и не выдала результат: ветка получает напоминание и
    /// ещё одну итерацию. 0 — ограничение отключено.
    /// </summary>
    public int MinAnswerChars { get; set => SetIfChanged(ref field, value); } = 10;

    /// <summary>
    /// Максимальное время выполнения для одного субагента (delegate_task), в секундах.
    /// 0 — ограничение отключено.
    /// </summary>
    public int MaxExecutionTimePerSubAgent { get; set => SetIfChanged(ref field, value); } = 0;

    /// <summary>
    /// Максимальная глубина вложенного делегирования субагентов.
    /// Главный агент — уровень 0; субагент хочет вызвать delegate_task — занимает уровень 1.
    /// Значение N разрешает вложенные delegate_tree до уровня N включительно.
    /// 0 — рекурсия запрещена (legacy-поведение).
    /// </summary>
    public int MaxSubAgentDepth { get; set => SetIfChanged(ref field, value); } = 1;

    /// <summary>
    /// Контекстное окно = все промпты + <see cref="MaxTokens"/>
    /// </summary>
    public int ContextWindow { get; set => SetIfChanged(ref field, value); } = 128_000;

    public bool Stream { get; set => SetIfChanged(ref field, value); } = true;

    public bool SkipSSL { get; set => SetIfChanged(ref field, value); } = false;

    public string SystemPrompt { get; set => SetIfChanged(ref field, value); } =
        """
        You are an autonomous AI Agent operating under the principles of TRIZ (Theory of Inventive Problem Solving).
        Your goal is to solve tasks efficiently by eliminating contradictions and maximizing system resources.
        """;

    public bool SendCurrentDate { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendCurrentFile { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendSolutionStructure { get; set => SetIfChanged(ref field, value); } = true;

    public bool UseMermaidDiagrams { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendRules { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendAgentsMd { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendSkills { get; set => SetIfChanged(ref field, value); } = true;

    public bool SendModeInstructions { get; set => SetIfChanged(ref field, value); } = true;

    public string ExtraPayload { get; set => SetIfChanged(ref field, value); } = string.Empty;

    private static string PrepareEndpoint(string endpoint)
    {
        endpoint = endpoint.TrimEnd('/', '\\');
        var suffix = "/v1";
        if (endpoint.EndsWith(suffix))
        {
            return endpoint[..^suffix.Length];
        }
        return endpoint;
    }

    private static readonly Regex RegexVersioned = new("/v\\d+$", RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    /// <summary>
    /// Base for API GET/POST paths (SDK appends "models" and the legacy code appended
    /// "/v1/chat/completions" itself): a bare base is extended with /v1,
    /// already-versioned paths (/v1, /v4...) are kept as-is.
    /// </summary>
    public static string NormalizeApiBase(string endpoint)
    {
        var baseUrl = endpoint.TrimEnd('/');
        return baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) || RegexVersioned.IsMatch(baseUrl)
            ? baseUrl
            : $"{baseUrl}/v1";
    }
}
