namespace UIBlazor.Tests;

public class JsonUtilsTests
{
    private class TestObject
    {
        public string Name { get; set; } = "";
        public int Value { get; set; }
    }

    [Fact]
    public void Deserialize_CompleteJson_ReturnsAllFields()
    {
        // Arrange
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", \"content\": \"hello\"}";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Equal("hello", result.content);
    }

    [Fact]
    public void Deserialize_CutOnKey_IgnoresIncompleteKey()
    {
        // Arrange
        // Оборвалось на ключе "cont
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", \"cont";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Null(result.content); // Ключ проигнорирован
    }

    [Fact]
    public void Deserialize_CutOnTrailingComma_RemovesCommaAndCloses()
    {
        // Arrange
        // Оборвалось сразу после запятой
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", ";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Null(result.content);
    }

    [Fact]
    public void Deserialize_CutOnValue_ClosesQuotesAndReturnsPartialValue()
    {
        // Arrange
        // Оборвалось внутри значения "he
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", \"content\": \"he";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Equal("he", result.content); // Значение успешно прочитано частично
    }

    [Fact]
    public void Deserialize_CutOnColon_IgnoresKeyWithoutValue()
    {
        // Arrange
        // Оборвалось сразу на двоеточии после ключа
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", \"content\"::";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Null(result.content);
    }

    [Fact]
    public void Deserialize_CutOnEscapeCharacter_RemovesEscapeCharAndCloses()
    {
        // Arrange
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"C:\\\\Users\\\\Admin\\\\";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _template);

        // Assert
        Assert.Equal("C:\\Users\\Admin\\", result.filePath);
    }

    [Fact]
    public void Deserialize_CutInsideArrayValue_ClosesArrayCorrectly()
    {
        // Arrange
        var _complexTemplate = new
        {
            filePath = default(string),
            tags = default(string[]),
            meta = new
            {
                author = default(string),
                version = default(int)
            }
        };
        // Стрим оборвался внутри строкового значения внутри массива tags
        var json = "{\"filePath\": \"1.txt\", \"tags\": [\"git\", \"csh";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _complexTemplate);

        Assert.Equal("1.txt", result.filePath);
        Assert.NotNull(result.tags);
        Assert.Equal(2, result.tags.Length);
        Assert.Equal("git", result.tags[0]);
        Assert.Equal("csh", result.tags[1]); // Частичное значение закрылось кавычкой
    }

    [Fact]
    public void Deserialize_CutOnArrayComma_RemovesCommaAndClosesArray()
    {
        // Arrange
        var _complexTemplate = new
        {
            filePath = default(string),
            tags = default(string[]), // Массив строк
            meta = new
            {
                author = default(string),
                version = default(int)
            }
        };
        // Стрим оборвался сразу после запятой в массиве, перед следующим элементом
        var json = "{\"filePath\": \"1.txt\", \"tags\": [\"git\", ";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _complexTemplate);

        Assert.Equal("1.txt", result.filePath);
        Assert.NotNull(result.tags);
        Assert.Single(result.tags); // В массиве должен остаться ровно 1 валидный элемент
        Assert.Equal("git", result.tags[0]);
    }

    [Fact]
    public void Deserialize_CutInsideNestedObject_ClosesNestedObjectAndRoot()
    {
        // Arrange
        var _complexTemplate = new
        {
            filePath = default(string),
            tags = default(string[]), // Массив строк
            meta = new
            {
                author = default(string),
                version = default(int)
            }
        };
        // Стрим оборвался глубоко внутри вложенного объекта meta на значении author
        var json = "{\"filePath\": \"1.txt\", \"meta\": {\"author\": \"Jo";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _complexTemplate);

        Assert.Equal("1.txt", result.filePath);
        Assert.NotNull(result.meta);
        Assert.Equal("Jo", result.meta.author); // Вложенный объект успешно частично собран
        Assert.Equal(0, result.meta.version);   // Недошедшее поле осталось дефолтным
    }

    [Fact]
    public void Deserialize_CutOnNestedObjectKey_IgnoresIncompleteNestedKey()
    {
        // Arrange
        var _complexTemplate = new
        {
            filePath = default(string),
            tags = default(string[]), // Массив строк
            meta = new
            {
                author = default(string),
                version = default(int)
            }
        };
        // Стрим оборвался на ключе внутри вложенного объекта: "vers
        var json = "{\"filePath\": \"1.txt\", \"meta\": {\"author\": \"John\", \"vers";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _complexTemplate);

        Assert.Equal("1.txt", result.filePath);
        Assert.NotNull(result.meta);
        Assert.Equal("John", result.meta.author);
        Assert.Equal(0, result.meta.version); // Недописанный ключ проигнорирован, объект валиден
    }

    [Fact]
    public void Deserialize_CutOnNestedObjectColon_IgnoresKeyWithoutValueInNestedObject()
    {
        // Arrange
        var _complexTemplate = new
        {
            filePath = default(string),
            tags = default(string[]), // Массив строк
            meta = new
            {
                author = default(string),
                version = default(int)
            }
        };
        // Стрим оборвался на двоеточии после ключа во вложенном объекте
        var json = "{\"filePath\": \"1.txt\", \"meta\": {\"author\": \"John\", \"version\"::";

        // Act
        var result = JsonUtils.DeserializePartialAnonymousType(json, _complexTemplate);

        Assert.Equal("1.txt", result.filePath);
        Assert.NotNull(result.meta);
        Assert.Equal("John", result.meta.author);
        Assert.Equal(0, result.meta.version);
    }

    [Fact]
    public void Deserialize_EmptyOrInvalidStart_ReturnsDefaultTemplate()
    {
        // Arrange
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };

        // Act
        var resultEmpty = JsonUtils.DeserializePartialAnonymousType("", _template);
        var resultOnlyBrace = JsonUtils.DeserializePartialAnonymousType("{", _template);
        var resultFirstKeyCut = JsonUtils.DeserializePartialAnonymousType("{\"file", _template);

        // Assert
        Assert.Null(resultEmpty.filePath);
        Assert.Null(resultOnlyBrace.filePath);
        Assert.Null(resultFirstKeyCut.filePath);
    }

    [Fact]
    public void DeserializeAnonymousType_ValidJson_ReturnsAllFields()
    {
        // Arrange - transports deliver already-repaired valid JSON; no RepairJson needed.
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };
        var json = "{\"filePath\": \"config.json\", \"content\": \"hello\"}";

        // Act
        var result = JsonUtils.DeserializeAnonymousType(json, _template);

        // Assert
        Assert.Equal("config.json", result.filePath);
        Assert.Equal("hello", result.content);
    }

    [Fact]
    public void DeserializeAnonymousType_InvalidJson_ReturnsDefaultTemplate()
    {
        // Arrange - safety fallback: broken JSON must not throw.
        var _template = new
        {
            filePath = default(string),
            content = default(string)
        };

        // Act
        var empty = JsonUtils.DeserializeAnonymousType("", _template);
        var broken = JsonUtils.DeserializeAnonymousType("{\"filePath\": ", _template);

        // Assert
        Assert.Null(empty.filePath);
        Assert.Null(broken.filePath);
    }

    [Fact]
    public void Serialize_ReturnsJsonString()
    {
        var obj = new TestObject { Name = "test", Value = 123 };
        var json = JsonUtils.Serialize(obj);
        Assert.Contains("\"name\": \"test\"", json);
        Assert.Contains("\"value\": 123", json);
    }

    [Fact]
    public void Deserialize_ReturnsObject()
    {
        var json = "{\"name\": \"test\", \"value\": 123}";
        var obj = JsonUtils.Deserialize<TestObject>(json);
        Assert.NotNull(obj);
        Assert.Equal("test", obj.Name);
        Assert.Equal(123, obj.Value);
    }

    [Fact]
    public void DeserializeParameters_ReturnsDictionary()
    {
        var json = "{\"param1\": \"value1\", \"param2\": 2}";
        var dict = JsonUtils.DeserializeParameters(json);
        Assert.Equal("value1", dict["param1"].ToString());
        Assert.Equal("2", dict["param2"].ToString());
    }

    [Fact]
    public void DeserializeParameters_InvalidJson_ReturnsEmptyDictionary()
    {
        var json = "invalid json";
        var dict = JsonUtils.DeserializeParameters(json);
        Assert.Empty(dict);
    }

    [Fact]
    public void GetValue_ReturnsValueOrNull()
    {
        var dict = new Dictionary<string, object> { { "key", "value" } };
        Assert.Equal("value", dict.GetValue("key"));
        Assert.Null(dict.GetValue("missing"));
    }

    [Fact]
    public void GetString_ReturnsStringOrNull()
    {
        var dict = new Dictionary<string, object> { { "key", "value" }, { "intKey", 123 } };
        Assert.Equal("value", dict.GetString("key"));
        Assert.Equal("123", dict.GetString("intKey"));
        Assert.Null(dict.GetString("missing"));
    }

    // ── JSON null ───────────────────────────────────────────────────────

    /// <summary>
    /// A JSON <c>null</c> must reach every reader as <c>null</c>, never as <c>string.Empty</c>.
    /// <para>
    /// This dictionary is what <c>AfMessageMapper</c> turns back into the request history, so the old
    /// fold was not a display detail: a legal <c>"startLine": null</c> went back to the model as
    /// <c>"startLine": ""</c>, the model repeated its own call, and the host refused it with
    /// <c>received the string ""</c> — on every turn after the first, while the call the UI had sent
    /// the first time was correct.
    /// </para>
    /// </summary>
    [Fact]
    public void DeserializeParameters_JsonNull_StaysNull()
    {
        var args = JsonUtils.DeserializeParameters("""{"startLine":null,"mode":null}""");

        // The KEY survives too: `startLine`/`lineCount` are in the nested `required` list, so a
        // replayed call that DROPPED them would violate the schema the tool was declared with.
        Assert.True(args.ContainsKey("startLine"));
        Assert.Null(args["startLine"]);
        Assert.Null(args["mode"]);
    }

    [Fact]
    public void DeserializeParameters_NullNestedInArrayAndObject_StaysNull()
    {
        // The shape the defect actually reached the host in: a file tool keeps its nullables one level
        // down, inside `files` (the `edits` twin is pinned through the mapper — see
        // AfAgentFrameworkTests.Map_EditFileJsonNulls_AreReplayedAsNullNotAsAnEmptyString).
        var args = JsonUtils.DeserializeParameters("""{"files":[{"path":"a.cs","startLine":null}]}""");

        var entry = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IEnumerable<object?>>(args["files"]).Single());

        Assert.Null(entry["startLine"]);
        Assert.Equal("a.cs", entry["path"]);
    }

    [Fact]
    public void DeserializeParameters_EmptyString_IsStillAValue()
    {
        // The twin of the null case, and it is what makes that one meaningful: `""` IS a value the
        // host reads and refuses, so it must not be normalised into "absent" either. A test that pinned
        // only the null side would also pass for a parser that collapsed "which of the two" the other
        // way round.
        var args = JsonUtils.DeserializeParameters("""{"startLine":""}""");

        Assert.Equal(string.Empty, args["startLine"]);
    }

    [Fact]
    public void WithToolTimeout_RebuiltPayload_KeepsNull()
    {
        // The helper CALLS this pair, so it is tested through the helper rather than by
        // re-implementing it: it copies the model's arguments and only adds `timeoutMs`, so a null
        // beside that field has to survive the rebuild.
        var rebuilt = BuiltInAgent.WithToolTimeout("""{"command":"dir","item":null}""", 15_000);

        Assert.Contains("\"item\":null", rebuilt, StringComparison.Ordinal);
        Assert.Contains("\"timeoutMs\":15000", rebuilt, StringComparison.Ordinal);
    }
}
