namespace UIBlazor.Agents;

/// <summary>
/// То что не должно идти в VS а обрабатывается прямо тут
/// </summary>
public class InternalExecutor(IServiceProvider serviceProvider) : IInternalExecutor
{
    public async Task<VsToolResult> ExecuteToolAsync(string name, string argsJson, CancellationToken cancellationToken)
        => await ExecuteToolAsync(name, argsJson, null, cancellationToken);

    public async Task<VsToolResult> ExecuteToolAsync(string name, string argsJson, ToolCall? toolCall, CancellationToken cancellationToken)
    {
        if (name == BasicEnum.SwitchMode)
        {
            var args = JsonUtils.DeserializeParameters(argsJson);
            if (args != null && args.TryGetValue("mode", out var modeObj))
            {
                // `?.`: a JSON null now stays null in this dictionary (the empty-string fold that used
                // to hide it is gone — see JsonUtils.ConvertJsonElement), and `"mode": null` has to
                // reach the refusal below rather than throw a NullReferenceException out of a tool body.
                if (Enum.TryParse<AppMode>(modeObj?.ToString(), true, out var mode))
                {
                    serviceProvider.GetRequiredService<IChatService>().Session.Mode = mode;
                    return new VsToolResult
                    {
                        Success = true,
                        Result = $"Switched to {mode} mode successfully. Now you have access to different set of tools."
                    };
                }
            }
            return new VsToolResult
            {
                Success = false,
                ErrorMessage = "Not supported mode"
            };
        }

        if (name == BasicEnum.AskUser)
        {
            return ExecuteAskUserAsync(argsJson);
        }

        if (name == BuiltInToolEnum.DelegateTask)
        {
            if (toolCall is null)
            {
                return new VsToolResult
                {
                    Success = false,
                    ErrorMessage = SubAgentErrors.ToolCallContextRequired
                };
            }

            var subAgentExecutor = serviceProvider.GetRequiredService<ISubAgentExecutor>();
            return await subAgentExecutor.ExecuteAsync(argsJson, toolCall, cancellationToken);
        }

        return new VsToolResult
        {
            Success = false,
            ErrorMessage = $"Not supported tool {name}"
        };
    }

    /// <summary>
    /// Execute ask_user tool.
    /// Parses question and options from named JSON fields.
    /// Returns JSON with question and options for UI to render.
    /// </summary>
    private static VsToolResult ExecuteAskUserAsync(string argsJson)
    {
        var args = JsonUtils.DeserializeParameters(argsJson);
        var question = string.Empty;
        var options = new List<string>();

        if (args?.TryGetValue("question", out var questionObj) == true)
        {
            question = questionObj?.ToString()?.Trim() ?? string.Empty;
        }

        if (args?.TryGetValue("options", out var optionsObj) == true)
        {
            // All three option shapes (JSON array as JsonElement, List<object> from
            // DeserializeParameters, or a single value) normalize the same way.
            var items = optionsObj switch
            {
                JsonElement { ValueKind: JsonValueKind.Array } el => el.EnumerateArray().Select(i => (object?)i),
                IList list => list.Cast<object?>(),
                null => (IEnumerable<object?>)Enumerable.Empty<object?>(),
                _ => [optionsObj]
            };

            options.AddRange(items
                .Select(item => item?.ToString()?.Trim())
                .Where(option => !string.IsNullOrEmpty(option))
                .Select(option => option!));
        }

        var resultJson = JsonSerializer.Serialize(new { question, options });

        return new VsToolResult
        {
            Success = true,
            Result = resultJson
        };
    }
}
