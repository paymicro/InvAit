using Microsoft.Extensions.AI;

// Radzen.Blazor (global usings in test infra) also declares ChatMessage.
using ChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace UIBlazor.Tests.Services;

/// <summary>
/// Unit tests for the Phase 0 Microsoft Agent Framework adapter
/// (<see cref="AfCompletionsAdapter"/>, <see cref="AfMessageMapper"/>, <see cref="AfToolMapper"/>).
/// </summary>
public class AfAgentFrameworkTests
{
    // ── AfMessageMapper ──────────────────────────────────────────────────────────

    [Fact]
    public void Map_LegacyWireMessages_ProducesChatMessages()
    {
        // Arrange - exactly the WireMessage objects GetFormattedMessages produces
        var system = new WireMessage { Role = ChatMessageRole.System, Content = "system prompt" };
        var user = new WireMessage { Role = ChatMessageRole.User, Content = "hello" };
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            Content = "partial answer",
            ToolCalls = [new WireToolCall("c1", "read_files", "{\"filePath\":\"a.cs\"}")]
        };
        var tool = new WireMessage { Role = ChatMessageRole.Tool, ToolCallId = "c1", Content = "file data" };

        // Act
        var mapped = AfMessageMapper.Map([system, user, assistant, tool]);

        // Assert
        Assert.Equal(4, mapped.Count);
        Assert.Equal(ChatRole.System, mapped[0].Role);
        Assert.Equal("system prompt", mapped[0].Text);

        Assert.Equal(ChatRole.User, mapped[1].Role);
        Assert.Equal("hello", mapped[1].Text);

        Assert.Equal(ChatRole.Assistant, mapped[2].Role);
        Assert.Equal("partial answer", mapped[2].Text);
        var fcc = Assert.IsType<FunctionCallContent>(mapped[2].Contents.Last());
        Assert.Equal("c1", fcc.CallId);
        Assert.Equal("read_files", fcc.Name);
        Assert.Equal("a.cs", fcc.Arguments?["filePath"]?.ToString());

        Assert.Equal(ChatRole.Tool, mapped[3].Role);
        var frc = Assert.IsType<FunctionResultContent>(mapped[3].Contents.Single());
        Assert.Equal("c1", frc.CallId);
        Assert.Equal("file data", frc.Result);
    }

    [Fact]
    public void Map_AssistantWithoutContentAndToolCalls_OmitsTextContent()
    {
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new WireToolCall("c9", "bash", "{}")]
        };

        var mapped = AfMessageMapper.Map([assistant]);

        Assert.Single(mapped);
        Assert.Equal(ChatRole.Assistant, mapped[0].Role);
        Assert.All(mapped[0].Contents, c => Assert.IsType<FunctionCallContent>(c));
    }

    [Fact]
    public void Map_InvalidArgumentsJson_DropsArguments()
    {
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new WireToolCall("cx", "tool", "{bad")]
        };

        var mapped = AfMessageMapper.Map([assistant]);

        var fcc = Assert.IsType<FunctionCallContent>(mapped[0].Contents.Single());
        Assert.Equal("cx", fcc.CallId);
        Assert.Null(fcc.Arguments);
    }

    [Fact]
    public void Map_PartialArgumentsJson_RepairsArguments()
    {
        // Truncated JSON (e.g. arguments cut when the session was saved mid-tool-call):
        // the repair path must restore what it can —
        // the model sees the partial arguments instead of an empty {}.
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new WireToolCall("cp", "edit_file", "{\"filePath\":\"a.cs\"")]
        };

        var mapped = AfMessageMapper.Map([assistant]);

        var fcc = Assert.IsType<FunctionCallContent>(mapped[0].Contents.Single());
        Assert.Equal("cp", fcc.CallId);
        Assert.NotNull(fcc.Arguments);
        Assert.Equal("a.cs", fcc.Arguments?["filePath"]?.ToString());
    }

    /// <summary>
    /// A JSON <c>null</c> argument must be REPLAYED as <c>null</c>.
    /// <para>
    /// This is the seam the defect lived in: <c>BuildWire</c> rebuilds every turn's request from the
    /// session through this mapper, so while <c>JsonUtils.DeserializeParameters</c> folded <c>null</c>
    /// into <c>string.Empty</c> a correct first call came back to the model as <c>"startLine": ""</c>.
    /// The model then repeated its own call, and the host — which reads an empty string as a VALUE —
    /// refused it with `received the string ""`, blaming the model for what the transport did.
    /// </para>
    /// </summary>
    [Fact]
    public void Map_JsonNullArgument_IsReplayedAsNullNotAsAnEmptyString()
    {
        const string args = """{"files":[{"path":"a.cs","startLine":null,"lineCount":null}]}""";
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new WireToolCall("cn", BuiltInToolEnum.ReadFiles, args)]
        };

        var mapped = AfMessageMapper.Map([assistant]);

        var fcc = Assert.IsType<FunctionCallContent>(mapped[0].Contents.Single());

        // What the model is ACTUALLY sent — the exact text the defect showed up in. One assertion per
        // field and no blanket `DoesNotContain("\"\"\")`: the latter can only fail with a message that
        // names no key, and in this payload those two fields are the only possible source of `""`.
        var serialized = JsonSerializer.Serialize(fcc.Arguments);
        Assert.Contains("\"startLine\":null", serialized, StringComparison.Ordinal);
        Assert.Contains("\"lineCount\":null", serialized, StringComparison.Ordinal);

        // And the arguments still carry the absence rather than the string, which is what lets the
        // host treat the replayed call as "no range" instead of refusing it.
        var entry = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object?>>(
            Assert.IsAssignableFrom<IEnumerable<object?>>(fcc.Arguments!["files"]).Single());
        Assert.Null(entry["startLine"]);
        Assert.Equal("a.cs", entry["path"]);
    }

    /// <summary>
    /// The same replay, on the tool whose refusal the report did NOT name: `edit_file` declares
    /// `replaceAll` and `approximateLine` as `["…","null"]`, so `""` is a refusal there too and the
    /// second-turn call failed exactly like `read_files` did.
    /// </summary>
    [Fact]
    public void Map_EditFileJsonNulls_AreReplayedAsNullNotAsAnEmptyString()
    {
        const string args =
            """{"filePath":"a.cs","edits":[{"oldStr":"a","newStr":"b","replaceAll":null,"approximateLine":null}],"dryRun":null}""";
        var assistant = new WireMessage
        {
            Role = ChatMessageRole.Assistant,
            ToolCalls = [new WireToolCall("ce", BuiltInToolEnum.EditFile, args)]
        };

        var mapped = AfMessageMapper.Map([assistant]);

        var serialized = JsonSerializer.Serialize(Assert.IsType<FunctionCallContent>(mapped[0].Contents.Single()).Arguments);
        Assert.Contains("\"replaceAll\":null", serialized, StringComparison.Ordinal);
        Assert.Contains("\"approximateLine\":null", serialized, StringComparison.Ordinal);
        Assert.Contains("\"dryRun\":null", serialized, StringComparison.Ordinal);
    }

    /// <summary>
    /// The image seam: the transport payload tests construct <see cref="ChatMessage"/> DIRECTLY,
    /// so if <c>Map</c> dropped <c>WireMessage.Images</c> no test would fail — the bytes would just
    /// silently never reach the wire. This is the only place the wire image list is proven to
    /// become <c>TextContent</c> + <c>DataContent</c>.
    /// </summary>
    [Fact]
    public void Map_UserMessageWithImages_ProducesTextAndDataContents()
    {
        // 1x1 transparent PNG — the same canonical image the transport payload tests use.
        const string pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
        var user = new WireMessage
        {
            Role = ChatMessageRole.User,
            Content = "look",
            Images = [new ChatImage("image/png", pngBase64, "shot.png")]
        };

        var mapped = AfMessageMapper.Map([user]);

        Assert.Single(mapped);
        Assert.Equal(ChatRole.User, mapped[0].Role);
        Assert.Equal(2, mapped[0].Contents.Count);

        var text = Assert.IsType<TextContent>(mapped[0].Contents[0]);
        Assert.Equal("look", text.Text);

        var data = Assert.IsType<DataContent>(mapped[0].Contents[1]);
        Assert.Equal("image/png", data.MediaType);
        Assert.Equal(Convert.FromBase64String(pngBase64), data.Data.ToArray());
    }

    [Fact]
    public void Map_UserMessageImagesOnly_NoEmptyTextContent()
    {
        // Image-only turn: an empty text part would be an empty user content part on the wire.
        const string pngBase64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==";
        var user = new WireMessage
        {
            Role = ChatMessageRole.User,
            Content = "",
            Images = [new ChatImage("image/png", pngBase64)]
        };

        var mapped = AfMessageMapper.Map([user]);

        Assert.Single(mapped);
        var data = Assert.IsType<DataContent>(Assert.Single(mapped[0].Contents));
        Assert.Equal("image/png", data.MediaType);
        Assert.Equal(Convert.FromBase64String(pngBase64), data.Data.ToArray());
    }

    [Fact]
    public void Map_TextOnlyUserMessage_Unchanged()
    {
        // Regression: without images the user path must stay byte-for-byte what it was —
        // a single TextContent, no DataContent (prompt-cache parity).
        var user = new WireMessage { Role = ChatMessageRole.User, Content = "hi" };

        var mapped = AfMessageMapper.Map([user]);

        Assert.Single(mapped);
        Assert.Equal(ChatRole.User, mapped[0].Role);
        var text = Assert.IsType<TextContent>(Assert.Single(mapped[0].Contents));
        Assert.Equal("hi", text.Text);
        Assert.Empty(mapped[0].Contents.OfType<DataContent>());
    }

    // ── AfToolMapper ─────────────────────────────────────────────────────────────

    [Fact]
    public void MapTool_NativeDefinition_KeepsNameDescriptionSchema()
    {
        var tool = NewTool();

        var mapped = AfToolMapper.Map([tool]);

        Assert.Single(mapped);
        var decl = Assert.IsAssignableFrom<AIFunctionDeclaration>(mapped[0]);
        Assert.Equal("read_files", decl.Name);
        Assert.Equal("Reads files", decl.Description);

        var schema = decl.JsonSchema;
        Assert.Equal("object", schema.GetProperty("type").GetString());
        Assert.Equal("path", schema.GetProperty("properties").GetProperty("filePath").GetProperty("description").GetString());
        Assert.Contains("filePath", schema.GetProperty("required").EnumerateArray().Select(e => e.GetString()));
        Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
    }

    // ── AfChatClientFactory ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("")]
    [InlineData("sk-test")]
    public void Create_EmptyOrConfiguredApiKey_DoesNotThrow(string apiKey)
    {
        var profile = new ConnectionProfile
        {
            Endpoint = "https://api.test/v1",
            ApiKey = apiKey,
            Model = "test-model"
        };

        using var client = AfChatClientFactory.Create(profile, new HttpClient());

        Assert.NotNull(client);
    }

    [Fact]
    public void Create_CustomApiKeyHeaderAndExtraHeaders_AppliesPolicy()
    {
        var profile = new ConnectionProfile
        {
            Endpoint = "https://api.test/v1",
            ApiKey = "sk-test",
            ApiKeyHeader = "x-api-key",
            Model = "test-model",
            ExtraHeaders = [new() { Name = "x-custom", Value = "custom-value" }]
        };

        using var client = AfChatClientFactory.Create(profile, new HttpClient());

        // Smoke: client is constructed with the header policy registered (pipeline construction doesn't throw).
        Assert.NotNull(client);
    }

    // ── AfChatClientFactory (ApiProvider.Responses) ─────────────────────────────

    [Fact]
#pragma warning disable OPENAI001 // OpenAI Responses bridge (Microsoft.Extensions.AI.OpenAI)
    public void Create_ResponsesProvider_BuildsResponsesBridge()
    {
        var profile = new ConnectionProfile
        {
            Endpoint = "https://api.test/v1",
            ApiKey = "sk-test",
            Model = "test-model",
            ApiProviderType = ApiProvider.Responses
        };

        using var client = AfChatClientFactory.Create(profile, new HttpClient());

        // Smoke: the Responses branch constructs and returns a chat client whose model
        // (via the wrapped ResponsesClient) matches the profile.
        Assert.NotNull(client);
        Assert.Equal("test-model", client.GetService<ChatClientMetadata>().DefaultModelId);
    }
#pragma warning restore OPENAI001

    private static Tool NewTool()
    {
        return new Tool
        {
            Name = "read_files",
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Name = "read_files",
                    Description = "Reads files",
                    Strict = true,
                    Parameters = new NativeParameters
                    {
                        Type = NativeToolType.Object,
                        Properties = new()
                        {
                            ["filePath"] = new NativePropertyDefinition
                            {
                                Type = NativeToolType.String,
                                Description = "path"
                            }
                        },
                        Required = ["filePath"]
                    }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult())
        };
    }

    // ── AfCompletionsAdapter (streaming) ────────────────────────────────────────

    [Fact]
    public async Task GetCompletionsAsync_Streams_Text_Reasoning_ToolCalls_Usage()
    {
        // Arrange - mirrors what MEAI yields: text/reasoning chunks while streaming,
        // then one combined update with tool calls, and a final usage update.
        var updates = new[]
        {
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [new TextReasoningContent(" let me think")]
            },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [new TextContent("answer part")]
            },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [new FunctionCallContent("call_1", "read_files", new Dictionary<string, object?> { ["filePath"] = "a.cs" })],
                FinishReason = ChatFinishReason.ToolCalls
            },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [UsageFrom(100, 500, 600, reasoning: 300)]
            }
        };

        var fake = new FakeChatClient(updates);
        var adapter = CreateAdapter(fake);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        // Act
        var deltas = await Collect(adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken));

        // Assert - deltas
        Assert.Equal(3, deltas.Count);
        Assert.Equal(" let me think", deltas[0].ReasoningContent);
        Assert.Equal("answer part", deltas[1].Content);
        Assert.NotNull(deltas[2].ToolCalls);
        Assert.Single(deltas[2].ToolCalls);

        // Assert - tool call accumulation
        var toolCall = capture.AccumulatedToolCalls!.Single();
        Assert.Equal("call_1", toolCall.Id);
        Assert.Equal("read_files", toolCall.Function.Name);
        Assert.Equal("{\"filePath\":\"a.cs\"}", toolCall.Function.Arguments);
        Assert.Equal(0, toolCall.Index);

        // Assert - finish reason comes from the tool-call update
        Assert.Equal("tool_calls", capture.FinishReason);

        // Assert - usage: reasoning tokens excluded from session context position
        Assert.Equal(500, capture.CompletionTokens);
        Assert.Equal(300, capture.ReasoningTokens);
        Assert.Equal(200, capture.VisibleCompletionTokens);
        Assert.Equal(300, session.TotalTokens);
        Assert.Equal(600, capture.Usage!.TotalTokens);
    }

    [Fact]
    public async Task GetCompletionsAsync_InlineThinkBlock_MovesToReasoningContent()
    {
        // Kimi/DeepSeek style: the think block arrives inside Content.
        // Tags are constructed from parts so the test stays ASCII-robust.
        var thinkStart = "<" + "think>";
        var thinkEnd = "</" + "think>";

        var updates = new[]
        {
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [new TextContent(thinkStart + "I will read the file")]
            },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null)
            {
                Contents = [new TextContent(thinkEnd + "Here is the result")]
            }
        };

        var fake = new FakeChatClient(updates);
        var adapter = CreateAdapter(fake);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        var deltas = await Collect(adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken));

        Assert.Equal(2, deltas.Count);
        Assert.Equal("I will read the file", deltas[0].ReasoningContent);
        Assert.Equal("Here is the result", deltas[1].Content);
    }

    /// <summary>
    /// The non-streaming path must carry the response's <c>AdditionalProperties</c> onto the
    /// update it emits: the provider quota rides that bag, and dropping it here would make the
    /// non-streaming path report no limits while the streaming one does.
    /// </summary>
    [Fact]
    public async Task GetCompletionsAsync_NoStream_CarriesProviderLimits()
    {
        var message = new ChatMessage(ChatRole.Assistant, [new TextContent("direct answer")]);
        var response = new ChatResponse(message)
        {
            FinishReason = ChatFinishReason.Stop,
            ModelId = "gpt-test",
            AdditionalProperties = new AdditionalPropertiesDictionary
            {
                [ProviderUsageLimits.AdditionalPropertiesKey] = new ProviderUsageLimits { RateLimitLimit = 200, RateLimitRemaining = 185 }
            }
        };
        var fake = new FakeChatClient(response);
        var adapter = CreateAdapter(fake, stream: false);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        await Collect(adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken));

        Assert.NotNull(session.UsageLimits);
        Assert.Equal(200, session.UsageLimits!.RateLimitLimit);
        Assert.Equal(185, session.UsageLimits.RateLimitRemaining);
    }

    [Fact]
    public async Task GetCompletionsAsync_NoStream_ObjectsUsageAndFinishReason()
    {
        var message = new ChatMessage(ChatRole.Assistant, [new TextContent("direct answer")]);
        var response = new ChatResponse(message)
        {
            FinishReason = ChatFinishReason.Stop,
            ModelId = "gpt-test"
        };
        var fake = new FakeChatClient(response);
        var adapter = CreateAdapter(fake, stream: false);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        var deltas = await Collect(adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken));

        Assert.Single(deltas);
        Assert.Equal("direct answer", deltas[0].Content);
        Assert.Equal("stop", capture.FinishReason);
        Assert.Null(capture.Usage);
    }

    [Fact]
    public async Task GetCompletionsAsync_UsageWithoutReasoningDetails_KeepsStreamingEstimate()
    {
        // Provider does not send reasoning token details → the heuristic estimate
        // accumulated during streaming must be preserved ("12345678" 8 chars → 2 tokens).
        var updates = new[]
        {
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null) { Contents = [new TextReasoningContent("12345678")] },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null) { Contents = [new TextContent("abcd")] },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null) { Contents = [UsageFrom(100, 100, 200, reasoning: null)] }
        };

        var fake = new FakeChatClient(updates);
        var adapter = CreateAdapter(fake);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        // Mid-stream: as soon as only reasoning has arrived, CompletionTokens must grow
        // (it always tracks the FULL generation) — otherwise badges look frozen while thinking.
        await using var enumerator = adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);

        Assert.True(await enumerator.MoveNextAsync());
        Assert.NotNull(enumerator.Current.ReasoningContent);
        Assert.Equal(2, capture.CompletionTokens);
        Assert.Equal(2, capture.ReasoningTokens);

        while (await enumerator.MoveNextAsync())
        {
        }

        // Final usage has no reasoning details → heuristic split is preserved; the usage
        // itself overwrites CompletionTokens (full generation incl. this "abcd" delta).
        Assert.Equal(2, capture.ReasoningTokens);
        Assert.Equal(100, capture.CompletionTokens);
        Assert.Equal(98, capture.VisibleCompletionTokens);
        Assert.Equal(198, session.TotalTokens);
    }

    [Fact]
    public async Task GetCompletionsAsync_ReasoningDetailsPresent_OverrideStreamingEstimate()
    {
        // Provider reports exact reasoning_tokens — they win over the char-based heuristic.
        var updates = new[]
        {
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null) { Contents = [new TextReasoningContent("12345678")] },
            new ChatResponseUpdate(ChatRole.Assistant, (string?)null) { Contents = [UsageFrom(50, 80, 130, reasoning: 77)] }
        };

        var fake = new FakeChatClient(updates);
        var adapter = CreateAdapter(fake);
        var session = new ConversationSession { Id = "s" };
        var capture = new CompletionsResult();

        await Collect(adapter.GetCompletionsAsync(
            [new WireMessage { Role = ChatMessageRole.User, Content = "hi" }], [], session, capture, TestContext.Current.CancellationToken));

        Assert.Equal(77, capture.ReasoningTokens);
        Assert.Equal(80, capture.CompletionTokens);
        Assert.Equal(53, session.TotalTokens);
    }

    private static AfCompletionsAdapter CreateAdapter(FakeChatClient fake, bool stream = true)
        => new(
            () => new ConnectionProfile { Endpoint = "https://api.test", ApiKey = "key", Model = "test-model", Stream = stream, Temperature = 0.7f, MaxTokens = 1000 },
            new HttpClient(),
            () => 30,
            (_, _) => fake);

    private static UsageContent UsageFrom(int input, int output, int total, int? reasoning) => new(new UsageDetails
    {
        InputTokenCount = input,
        OutputTokenCount = output,
        TotalTokenCount = total,
        ReasoningTokenCount = reasoning
    });

    private static async Task<List<ChatDelta>> Collect(IAsyncEnumerable<ChatDelta> stream)
    {
        var list = new List<ChatDelta>();
        await foreach (var delta in stream)
        {
            list.Add(delta);
        }
        return list;
    }

    private sealed class FakeChatClient : IChatClient
    {
        private readonly IAsyncEnumerable<ChatResponseUpdate>? _updates;
        private readonly ChatResponse? _response;

        public FakeChatClient(IEnumerable<ChatResponseUpdate> updates)
            => _updates = Enumerate(updates);

        public FakeChatClient(ChatResponse response)
            => _response = response;

        private static async IAsyncEnumerable<ChatResponseUpdate> Enumerate(IEnumerable<ChatResponseUpdate> updates)
        {
            foreach (var update in updates)
            {
                yield return update;
            }
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            CapturedMessages = messages.ToList();
            CapturedOptions = options;
            return Task.FromResult(_response!);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            CapturedMessages = messages.ToList();
            CapturedOptions = options;
            return _updates!;
        }

        public List<ChatMessage>? CapturedMessages { get; private set; }
        public ChatOptions? CapturedOptions { get; private set; }

        public object? GetService(Type serviceType, object? serviceKey) => null;
        public void Dispose() { }
    }
}
