using System.Text.Encodings.Web;

namespace UIBlazor.Utils;

public static class JsonUtils
{
    private static readonly JsonSerializerOptions _jsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions _compactOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(object value) => JsonSerializer.Serialize(value, _jsonOptions);

    public static string SerializeCompact(object value) => JsonSerializer.Serialize(value, _compactOptions);

    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, _jsonOptions);

    public static T DeserializePartialAnonymousType<T>(string partialJson, T anonymousTypeObject)
    {
        if (string.IsNullOrWhiteSpace(partialJson))
        {
            return anonymousTypeObject;
        }

        try
        {
            // Используем стандартный метод восстановления для анонимных типов
            var repairedJson = RepairPartial(partialJson);
            return JsonSerializer.Deserialize<T>(repairedJson, _jsonOptions) ?? anonymousTypeObject;
        }
        catch (JsonException)
        {
            return anonymousTypeObject;
        }
    }

    /// <summary>
    /// The repaired form of a PARTIAL JSON payload — the same repair
    /// <see cref="DeserializePartialAnonymousType"/> applies, exposed for callers that want a
    /// <see cref="JsonDocument"/> instead of a deserialized object.
    /// <para>
    /// It exists so a caller that reads several fields of the same payload parses it ONCE: the
    /// dictionary route materialises every value as a <see cref="JsonElement"/> anyway, so going
    /// through it to reach a <see cref="JsonDocument"/> would pay for two full parses of a 100 KB
    /// payload per streamed chunk.
    /// </para>
    /// </summary>
    public static string RepairPartial(string partialJson)
    {
        var sb = new StringBuilder(partialJson.Length + 32);
        sb.Append(partialJson);

        RepairJson(sb);

        return sb.ToString();
    }

    /// <summary>
    /// Десериализация УЖЕ ВОССТАНОВЛЕННОГО валидного JSON (транспорты отдают аргументы
    /// tool calls восстановленными — RepairJson в UI не нужен). При невалидном JSON
    /// возвращается anonymousTypeObject (безопасный fallback).
    /// </summary>
    public static T DeserializeAnonymousType<T>(string json, T anonymousTypeObject)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return anonymousTypeObject;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, _jsonOptions) ?? anonymousTypeObject;
        }
        catch (JsonException)
        {
            return anonymousTypeObject;
        }
    }

    /// <summary>
    /// The payload as a dictionary, with a JSON <c>null</c> preserved as <c>null</c>.
    /// <para>
    /// The values are typed <c>object</c> rather than <c>object?</c> for compatibility, so a <c>null</c>
    /// VALUE is invisible to the compiler — every reader must use <c>?.</c>/
    /// <see cref="JsonUtils.GetString"/> instead of calling a member on the result directly (see
    /// <see cref="ConvertJsonElement"/> for what the empty-string fold used to cost).
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, object> DeserializeParameters(string? json)
    {
        // An absent payload is not an error: a tool called with no arguments must behave exactly like
        // one called with `{}`. Parsing it anyway worked only because `JsonDocument.Parse(null)` THROWS
        // and the catch below answered with an empty dictionary — the same result, at the price of an
        // exception per call and of a compiler warning that hid the intent.
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, object>();
        }

        try
        {
            var document = JsonDocument.Parse(json);
            var result = new Dictionary<string, object>();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                result[property.Name] = ConvertJsonElement(property.Value);
            }
            return result;
        }
        catch
        {
            return new Dictionary<string, object>();
        }
    }

    /// <summary>
    /// One JSON value as a CLR value. A JSON <c>null</c> stays <c>null</c>.
    /// <para>
    /// It used to become <c>string.Empty</c>, and that single fold broke every nullable argument on
    /// the SECOND turn of a loop. <c>AfMessageMapper.ParseArguments</c> rebuilds each turn's request
    /// from the session THROUGH this method, so a legal <c>"startLine": null</c> reached the model as
    /// <c>"startLine": ""</c>; the model copied its own call back, and the host refused it —
    /// <c>received the string ""</c> — although the call the UI sent the first time was correct.
    /// </para>
    /// <para>
    /// The two are not interchangeable: <c>null</c> is the absence the schema offers
    /// (<c>int?</c> → <c>["integer","null"]</c>), while an empty string is a VALUE the host reads and
    /// refuses. <c>mode</c> is the one argument that cannot show the bug: <c>FileWriteModeNames</c>
    /// resolves empty to <c>overwrite</c> on purpose, which hides the difference instead of removing it.
    /// </para>
    /// </summary>
    private static object ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString() ?? string.Empty,
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            // `null` — NOT string.Empty: see the summary. The `!` states that the dictionary is typed
            // `object` (see DeserializeParameters), so a null value is invisible to the compiler.
            JsonValueKind.Null => null!,
            JsonValueKind.Array => element.EnumerateArray().Select(ConvertJsonElement).ToList(),
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertJsonElement(p.Value)),
            _ => element.GetRawText()
        };
    }

    extension(IReadOnlyDictionary<string, object> parameters)
    {
        public object? GetValue(string key)
        {
            return parameters.GetValueOrDefault(key);
        }

        public string? GetString(string key)
        {
            return parameters.GetValue(key)?.ToString();
        }
    }

    /// <summary>
    /// Reads a boolean argument with the SAME tolerance as the host
    /// (<c>ToolCore/JsonUtils.GetBool</c>: <c>true</c>/<c>1</c>/<c>yes</c> and
    /// <c>false</c>/<c>0</c>/<c>no</c>, case-insensitive).
    /// <para>
    /// The tool schema is strict, so a string <c>"yes"</c> is formally a violation — but the host
    /// ACCEPTS it and performs the call. A UI that read it strictly would throw, and
    /// <c>DeserializeAnonymousType</c> answers a throw by returning ALL defaults: the block would
    /// lose its path and its diff exactly when the user is asked to approve the call. Tolerance here
    /// is not laxity, it is agreement with the host about what the call means.
    /// </para>
    /// </summary>
    public static bool GetBool(this JsonElement? element, bool defaultValue = false)
    {
        if (element is not { } value)
        {
            return defaultValue;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null
        };

        return text?.ToLowerInvariant() switch
        {
            "true" or "1" or "yes" => true,
            "false" or "0" or "no" => false,
            _ => defaultValue
        };
    }

    /// <summary>
    /// Reads an integer argument from a raw JSON value.
    /// <para>
    /// Tolerant in the one direction that keeps a block readable: a JSON number, or a string holding
    /// one. The host deserialises <c>edits</c> strictly and REFUSES <c>"approximateLine": "12"</c>, so
    /// this is not agreement about the call — it is the difference between showing the diff and
    /// showing an empty box while the refusal is explained in the result.
    /// </para>
    /// </summary>
    public static int? GetInt(this JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), out var parsed)
            ? parsed
            : null;
    }

    /// <summary>
    /// Reads a string argument from a raw JSON value.
    /// <para>
    /// A JSON <c>null</c> yields <c>null</c> — deliberately NOT the host's <c>string.Empty</c>, so a
    /// caller can tell an explicit null from a missing argument. For <c>mode</c> the difference does
    /// not matter (both resolve to <c>overwrite</c>); for anything with "absent vs empty" semantics
    /// it does, which is why this is stated rather than glossed over.
    /// </para>
    /// <para>
    /// Any other non-string kind is echoed as its raw text.
    /// </para>
    /// </summary>
    public static string? GetString(this JsonElement? element)
    {
        if (element is not { } value)
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.GetRawText()
        };
    }

    public static T? GetObject<T>(this JsonElement jsonElement) where T : class
    {
        try
        {
            return jsonElement.Deserialize<T>(_jsonOptions);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Property of a JSON object by name, case-insensitively on the second pass.
    /// <para>
    /// The second pass is load-bearing, not politeness: the arguments are re-serialised from the
    /// model's OWN spelling, so a provider sending <c>FilePath</c> where the schema says
    /// <c>filePath</c> would otherwise read as "the argument was not sent" — the diff rendered with
    /// its path while the header showed the edit count alone, and the two readers of the same
    /// payload disagreed.
    /// </para>
    /// </summary>
    public static bool TryGetPropertyIgnoreCase(this JsonElement element, string name, out JsonElement value)
    {
        value = default;

        if (element.ValueKind != JsonValueKind.Object)
            return false;

        if (element.TryGetProperty(name, out value))
            return true;

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        return false;
    }

    private static void RepairJson(StringBuilder sb)
    {
        var stack = new Stack<char>();
        var inString = false;
        var isEscaped = false;
        var lastTokenStartIndex = 0;

        // 1. Проход по StringBuilder без создания подстрок
        for (var i = 0; i < sb.Length; i++)
        {
            var c = sb[i];

            if (inString)
            {
                if (isEscaped)
                {
                    isEscaped = false;
                }
                else if (c == '\\')
                {
                    isEscaped = true;
                }
                else if (c == '"')
                {
                    inString = false;
                }
            }
            else
            {
                if (c == '"')
                {
                    inString = true;
                    lastTokenStartIndex = i;
                }
                else if (c == '{' || c == '[')
                {
                    stack.Push(c);
                    lastTokenStartIndex = i + 1;
                }
                else if (c == '}' || c == ']')
                {
                    if (stack.Count > 0) stack.Pop();
                    lastTokenStartIndex = i + 1;
                }
                else if (c == ',' || c == ':')
                {
                    lastTokenStartIndex = i + 1;
                }
            }
        }

        // Смотрим, какой контейнер сейчас является самым верхним
        var currentContainer = stack.Count > 0 ? stack.Peek() : '\0';

        // 2. Обработка незавершенной строки
        if (inString)
        {
            var isValue = false;

            // Если мы внутри массива, то любая строка — это значение, а не ключ
            if (currentContainer == '[')
            {
                isValue = true;
            }
            else
            {
                // Если мы внутри объекта, ищем двоеточие перед строкой
                for (var i = lastTokenStartIndex - 1; i >= 0; i--)
                {
                    var prevChar = sb[i];
                    if (char.IsWhiteSpace(prevChar)) continue;
                    if (prevChar == ':') isValue = true;
                    break;
                }
            }

            if (isValue)
            {
                if (isEscaped && sb[^1] == '\\')
                {
                    sb.Append('\\'); // Дублируем бэкслеш
                }
                sb.Append('"'); // Закрываем кавычку значения
            }
            else
            {
                // Это недописанный ключ в объекте — отсекаем его
                sb.Length = lastTokenStartIndex;
            }
        }

        // 3. Очищаем хвост от висящих запятых, двоеточий и пробелов
        while (sb.Length > 0)
        {
            var lastChar = sb[^1];
            if (lastChar == ',' || lastChar == ':' || char.IsWhiteSpace(lastChar))
            {
                sb.Length--;
            }
            else
            {
                break;
            }
        }

        // 4. Дополнительная проверка на «осиротевший» ключ (актуально только для ОБЪЕКТОВ)
        if (currentContainer == '{' && sb.Length > 0 && sb[^1] == '"')
        {
            var lastQuoteStart = -1;
            for (var i = sb.Length - 2; i >= 0; i--)
            {
                if (sb[i] == '"' && (i == 0 || sb[i - 1] != '\\'))
                {
                    lastQuoteStart = i;
                    break;
                }
            }

            if (lastQuoteStart >= 0)
            {
                var hasColon = false;
                for (var i = lastQuoteStart - 1; i >= 0; i--)
                {
                    var prevChar = sb[i];
                    if (char.IsWhiteSpace(prevChar)) continue;
                    if (prevChar == ':') hasColon = true;
                    break;
                }

                // Если перед строкой в объекте нет двоеточия — это ключ без значения, удаляем его
                if (!hasColon)
                {
                    sb.Length = lastQuoteStart;

                    while (sb.Length > 0)
                    {
                        var lastChar = sb[^1];
                        if (lastChar == ',' || char.IsWhiteSpace(lastChar))
                        {
                            sb.Length--;
                        }
                        else
                        {
                            break;
                        }
                    }
                }
            }
        }

        // 5. Закрываем все открытые контейнеры
        while (stack.Count > 0)
        {
            var openChar = stack.Pop();
            sb.Append(openChar == '{' ? '}' : ']');
        }
    }
}
