namespace UIBlazor.Components.ToolViews;

/// <summary>
/// The one-line description a collapsed tool call shows next to its icon:
/// <c>file1.cs, file2.cs:1-5</c> for <c>read_files</c>, the model's own sentence for <c>bash</c>,
/// the regex for <c>grep</c>.
/// <para>
/// It reads the RAW arguments, tolerantly, for the same reason the file-tool views do: the
/// arguments arrive in chunks and are repaired to valid JSON at every chunk, so a partial payload
/// already carries a readable prefix. A shape this class does not understand yields an empty
/// string — the header then shows the tool name alone, which is still correct.
/// </para>
/// <para>
/// Nothing here throws. The summary is decoration: a malformed argument must never take the block
/// (and with it the approval buttons) down.
/// </para>
/// </summary>
public static class ToolCallSummary
{
    /// <summary>How many entries of a list argument are named before the rest is counted.</summary>
    private const int MaxListedEntries = 3;

    /// <summary>Longest single value shown in the header before it is cut.</summary>
    private const int MaxValueLength = 80;

    /// <summary>
    /// Builds the summary from an ALREADY PARSED arguments root.
    /// <para>
    /// This is the overload the view uses: <c>ToolCallBlock</c> keeps one <c>JsonDocument</c> per
    /// distinct arguments string for its own argument reads, and the header must not pay for a
    /// second full parse of a 100 KB payload on every streamed chunk.
    /// </para>
    /// </summary>
    public static string Build(string toolName, JsonElement root)
    {
        try
        {
            return root.ValueKind != JsonValueKind.Object ? string.Empty : BuildCore(toolName, root);
        }
        catch (ObjectDisposedException)
        {
            // The caller's JsonDocument was disposed between the parse and this call. The summary
            // is decoration: an empty header beats an exception out of BuildRenderTree.
            return string.Empty;
        }
    }

    private static string BuildCore(string toolName, JsonElement root)
    {
        return toolName switch
        {
            BuiltInToolEnum.ReadFiles => ReadFiles(root),
            BuiltInToolEnum.EditFile => WithCount(Text(root, "filePath"), Count(root, "edits"), "edit"),
            BuiltInToolEnum.CreateFile => WithMode(Text(root, "filePath"), Text(root, "mode")),
            BuiltInToolEnum.DeleteFile => Text(root, "path"),
            BuiltInToolEnum.Dir => WithRecursive(Text(root, "path"), Bool(root, "recursive")),
            BuiltInToolEnum.Bash => Bash(root),
            BuiltInToolEnum.Grep => Text(root, "regex"),
            BuiltInToolEnum.SearchFiles => Text(root, "regex"),
            BuiltInToolEnum.FindDeclarations => Text(root, "symbol"),
            BuiltInToolEnum.FindReferences => Text(root, "symbol"),
            BuiltInToolEnum.GitLog => Text(root, "number"),
            BasicEnum.SwitchMode => Text(root, "mode"),
            BasicEnum.ReadSkillContent => WithSkillFile(Text(root, "skillName"), Text(root, "fileName")),
            BasicEnum.AskUser => Text(root, "question"),
            BuiltInToolEnum.DelegateTask => DelegateTask(root),
            _ => FirstString(root)
        };
    }

    /// <summary>
    /// Builds the summary from the raw arguments string. <paramref name="argsJson"/> may be partial
    /// (mid-stream) or malformed; both degrade to an empty string rather than an exception.
    /// </summary>
    public static string Build(string toolName, string argsJson)
    {
        if (string.IsNullOrWhiteSpace(argsJson))
            return string.Empty;

        try
        {
            using var document = JsonDocument.Parse(JsonUtils.RepairPartial(argsJson));
            return Build(toolName, document.RootElement);
        }
        catch (JsonException)
        {
            // The repair could not make sense of the payload: the header shows the name alone.
            return string.Empty;
        }
    }

    /// <summary>
    /// <c>read_files</c>: every entry is a path plus the range it asked for, so the header says
    /// which part of which file the call is about — <c>file1.cs, file2.cs:1-5</c>.
    /// </summary>
    private static string ReadFiles(JsonElement root)
    {
        if (!TryGetList(root, "files", out var files))
            return string.Empty;

        var parts = new List<string>(files.Count);
        foreach (var file in files)
        {
            var path = Text(file, "path");
            if (path.Length == 0)
                continue;

            parts.Add(path + Range(file));
        }

        return Join(parts);
    }

    /// <summary>
    /// The line range of one <c>read_files</c> entry. <c>null</c>, <c>-1</c>, <c>0</c> and <c>1</c>
    /// all mean "from the top" (the same normalisation the host applies in
    /// <c>ReadFilesPayload.TryParse</c>), so they print nothing: a bare path already says "the
    /// whole file".
    /// </summary>
    private static string Range(JsonElement file)
    {
        var start = Number(file, "startLine");
        var count = Number(file, "lineCount");

        var hasStart = start is > 1;
        var hasCount = count is > 0;

        if (!hasStart && !hasCount)
            return string.Empty;

        // long arithmetic: the host caps a line number at ReadFilesPayload.MaxLineNumber, but a
        // header must not print garbage for a call that ignored the cap.
        if (hasStart && hasCount)
            return $":{start}-{(long)start! + count!.Value - 1}";

        return hasStart ? $":{start}-" : $":1-{count}";
    }

    /// <summary>
    /// <c>bash</c>: the model's own one-sentence explanation is exactly what the header wants.
    /// The command is the fallback for a call that carries no description (old sessions, a
    /// provider without strict mode) — its first line, because a multi-line script has no place in
    /// a single-line header.
    /// </summary>
    private static string Bash(JsonElement root)
    {
        var description = Text(root, "description");
        if (description.Length > 0)
            return description;

        return Text(root, "command").Split('\n', 2)[0].Trim();
    }

    /// <summary>
    /// <c>delegate_task</c>: the tasks it delegates. The batch shape is the current one, the single
    /// <c>task</c> field is the legacy shape the orchestrator still accepts.
    /// </summary>
    private static string DelegateTask(JsonElement root)
    {
        if (TryGetList(root, "tasks", out var tasks))
        {
            var parts = new List<string>(tasks.Count);
            foreach (var task in tasks)
            {
                if (Text(task, "task") is { Length: > 0 } text)
                    parts.Add(text);
            }

            if (parts.Count > 0)
                return Join(parts);
        }

        return Text(root, "task");
    }

    /// <summary>
    /// MCP tools carry a schema this class knows nothing about, so the header shows the first
    /// STRING argument — enough to tell two calls of the same server apart. Numbers and booleans
    /// are skipped: <c>{"count":3}</c> says nothing about what the call does. The value goes
    /// through the same bound as every other one: an MCP argument can be a whole document.
    /// </summary>
    private static string FirstString(JsonElement root)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (property.Value.ValueKind != JsonValueKind.String)
                continue;

            if (Bound(property.Value.GetString() ?? string.Empty) is { Length: > 0 } text)
                return text;
        }

        return string.Empty;
    }

    /// <summary>Joins the entries, naming at most <see cref="MaxListedEntries"/> and counting the rest.</summary>
    private static string Join(List<string> parts)
    {
        if (parts.Count == 0)
            return string.Empty;

        if (parts.Count <= MaxListedEntries)
            return string.Join(", ", parts);

        var listed = string.Join(", ", parts.Take(MaxListedEntries));
        return $"{listed} +{parts.Count - MaxListedEntries}";
    }

    private static string WithCount(string value, int? count, string noun)
    {
        if (count is not > 0)
            return value;

        var suffix = count == 1 ? $"1 {noun}" : $"{count} {noun}s";
        return value.Length == 0 ? suffix : $"{value} ({suffix})";
    }

    /// <summary>
    /// A suffix is only appended to a value that exists: <c>{"mode":"append"}</c> with no path
    /// would otherwise render as <c>" (append)"</c> — a leading separator over nothing.
    /// </summary>
    private static string WithMode(string value, string mode)
        => mode.Length == 0 || value.Length == 0 ? value : $"{value} ({mode})";

    private static string WithRecursive(string value, bool? recursive)
        => recursive is true && value.Length > 0 ? $"{value} (recursive)" : value;

    private static string WithSkillFile(string skill, string file)
        => file.Length == 0 || skill.Length == 0 ? skill : $"{skill}/{file}";

    /// <summary>
    /// A trimmed, single-line, bounded string argument — or an empty string when it is absent or
    /// not a string. Every value that reaches the header goes through here, so the bound is one
    /// rule in one place.
    /// </summary>
    private static string Text(JsonElement owner, string name)
        => owner.TryGetPropertyIgnoreCase(name, out var value) ? Bound(TextOf(value)) : string.Empty;

    /// <summary>
    /// The text form of a value: a string as it is, a number as its raw digits (so
    /// <c>git_log</c>'s count reads as <c>10</c>), anything else as nothing.
    /// </summary>
    private static string TextOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString() ?? string.Empty,
        JsonValueKind.Number => value.GetRawText(),
        _ => string.Empty
    };

    /// <summary>
    /// Trims, cuts at the first newline and at <see cref="MaxValueLength"/>.
    /// <para>
    /// The cut never splits a surrogate pair: a lone high surrogate is not valid UTF-16 and the
    /// browser renders it as a replacement character — an emoji in a path would come out as
    /// garbage instead of an ellipsis.
    /// </para>
    /// </summary>
    private static string Bound(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
            return string.Empty;

        // A single-line header: a newline would break the ellipsis and push the badges out of view.
        var line = text.Split('\n', 2)[0].Trim();
        if (line.Length <= MaxValueLength)
            return line;

        var cut = MaxValueLength;
        if (char.IsHighSurrogate(line[cut - 1]))
            cut--;

        return line[..cut] + "…";
    }

    /// <summary>
    /// An integer argument, or null when it is absent or not a number. Tolerant in the one
    /// direction that keeps the header readable — a JSON number or a string holding one — the same
    /// rule <see cref="JsonUtils.GetInt"/> applies to the file-tool views.
    /// </summary>
    private static int? Number(JsonElement owner, string name)
        => owner.TryGetPropertyIgnoreCase(name, out var value) ? ((JsonElement?)value).GetInt() : null;

    /// <summary>
    /// A boolean argument, with the host's own tolerance (<c>true</c>/<c>1</c>/<c>yes</c> and
    /// <c>false</c>/<c>0</c>/<c>no</c>): the host ACCEPTS <c>"recursive":"yes"</c> and performs the
    /// call, so a header that read it strictly would describe a different call than the one that
    /// ran.
    /// </summary>
    private static bool? Bool(JsonElement owner, string name)
    {
        if (!owner.TryGetPropertyIgnoreCase(name, out var value))
            return null;

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String or JsonValueKind.Number => ((JsonElement?)value).GetBool(),
            _ => null
        };
    }

    /// <summary>Number of entries of a list argument, or null when it is absent or not a list.</summary>
    private static int? Count(JsonElement owner, string name)
        => TryGetList(owner, name, out var list) ? list.Count : null;

    /// <summary>
    /// Reads a list argument as its entries. Anything that is not a JSON array is reported as "not
    /// a list" instead of being guessed at.
    /// </summary>
    private static bool TryGetList(JsonElement owner, string name, out List<JsonElement> list)
    {
        list = [];

        if (!owner.TryGetPropertyIgnoreCase(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return false;

        list = [.. value.EnumerateArray()];
        return true;
    }
}
