using McpHost;
using Shared.Contracts.McpHost;

namespace ToolCore.Tests;

public class McpClientRegistryIntegrationTests
{
    /// <summary>
    /// Bounded tool timeout. The production default (10 min) would turn a stuck MCP server
    /// into a CI hang instead of a fast, readable failure.
    /// </summary>
    private const int ToolTimeoutMs = 30_000;

    private static string GetEchoServerExePath()
        => TestAssetLocator.GetAssetExePath("EchoMcpServer", "EchoMcpServer.exe");

    [Fact]
    public async Task ListTools_ReturnsEchoServerTools()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var tools = (await registry.ListToolsAsync(new McpListToolsParams
            {
                ServerId = "echo-test",
                Command = GetEchoServerExePath(),
            }, CancellationToken.None)).GetProperty("tools");

            var names = tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();

            Assert.Contains("echo", names);
            Assert.Contains("add", names);
            Assert.Contains("fail", names);

            var echo = tools.EnumerateArray().First(t => t.GetProperty("name").GetString() == "echo");
            Assert.True(echo.TryGetProperty("inputSchema", out _));
        }
    }

    [Fact]
    public async Task CallTool_Echo_ReturnsTextContent()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "echo-test",
                Command = GetEchoServerExePath(),
                ToolName = "echo",
                Arguments = JsonSerializer.SerializeToElement(new { text = "world" }),
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            Assert.False(result.GetProperty("isError").GetBoolean());
            var content = result.GetProperty("content");
            Assert.Equal(1, content.GetArrayLength());
            Assert.Equal("text", content[0].GetProperty("type").GetString());
            Assert.Equal("echo: world", content[0].GetProperty("text").GetString());
        }
    }

    [Fact]
    public async Task CallTool_Fail_ReturnsIsError()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "echo-test",
                Command = GetEchoServerExePath(),
                ToolName = "fail",
                Arguments = JsonSerializer.SerializeToElement(new { }),
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            Assert.True(result.GetProperty("isError").GetBoolean());
        }
    }

    [Fact]
    public async Task CallTool_UnknownTool_ReturnsErrorResult()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "echo-test",
                Command = GetEchoServerExePath(),
                ToolName = "no_such_tool",
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            Assert.True(result.GetProperty("isError").GetBoolean());
        }
    }

    [Fact]
    public async Task Environment_Sanitized_AllowlistKept_SecretsDropped()
    {
        IntegrationGate.SkipIfDisabled();

        Environment.SetEnvironmentVariable("INVGEN_TEST_SECRET", "top-secret", EnvironmentVariableTarget.Process);

        try
        {
            var registry = QuietMcpClientRegistry.Create();
            await using (registry)
            {
                var pathValue = await CallGetEnv(registry, "PATH");
                var secretValue = await CallGetEnv(registry, "INVGEN_TEST_SECRET");

                Assert.NotEqual("<unset>", pathValue);
                Assert.Equal("<unset>", secretValue);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("INVGEN_TEST_SECRET", null, EnvironmentVariableTarget.Process);
        }
    }

    [Fact]
    public async Task UserEnv_OverridesDefaults()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "echo-env-override",
                Command = GetEchoServerExePath(),
                ToolName = "get_env",
                Arguments = JsonSerializer.SerializeToElement(new { name = "ECHO_CUSTOM_VAR" }),
                Env = new Dictionary<string, string> { ["ECHO_CUSTOM_VAR"] = "custom-value" },
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            var text = result.GetProperty("content")[0].GetProperty("text").GetString();
            Assert.Equal("custom-value", text);
        }
    }

    [Fact]
    public async Task StopAll_DisposesServers_NextCallRestarts()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var launch = new McpListToolsParams { ServerId = "echo-restart", Command = GetEchoServerExePath() };
            await registry.ListToolsAsync(launch, CancellationToken.None);

            var stopped = await registry.StopAllAsync();
            Assert.Equal(1, stopped);
            Assert.Empty(registry.DescribeServers());

            var tools = (await registry.ListToolsAsync(launch, CancellationToken.None)).GetProperty("tools");
            Assert.True(tools.GetArrayLength() >= 3);
        }
    }

    [Fact]
    public async Task UnknownCommand_ListTools_ThrowsFileNotFound()
    {
        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            await Assert.ThrowsAnyAsync<Exception>(() => registry.ListToolsAsync(new McpListToolsParams
            {
                ServerId = "ghost",
                Command = "definitely-not-a-real-command-xyz",
            }, CancellationToken.None));
        }
    }

    [Fact]
    public async Task LaunchParamsChanged_SameServerId_ClientRestarts()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var v1 = await CallGetEnvWith(registry, "stale-server", new Dictionary<string, string> { ["ECHO_PROBE"] = "v1" }, "ECHO_PROBE");
            Assert.Equal("v1", v1);

            var v2 = await CallGetEnvWith(registry, "stale-server", new Dictionary<string, string> { ["ECHO_PROBE"] = "v2" }, "ECHO_PROBE");

            Assert.Equal("v2", v2);
        }
    }

    [Fact]
    public async Task SpawnArgs_PassedAsArray_SpacesPreservedWithoutSplitter()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var tools = (await registry.ListToolsAsync(new McpListToolsParams
            {
                ServerId = "spawn-args",
                Command = GetEchoServerExePath(),
                Args = ["--probe", "hello world", "x"],
            }, CancellationToken.None)).GetProperty("tools");
            Assert.Contains("spawn_args", tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()));

            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "spawn-args",
                Command = GetEchoServerExePath(),
                Args = ["--probe", "hello world", "x"],
                ToolName = "spawn_args",
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            Assert.False(result.GetProperty("isError").GetBoolean());
            var text = result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
            Assert.Contains("hello world|x", text);
        }
    }

    [Fact]
    public async Task ListTools_EmptyServerId_ThrowsArgumentException()
    {
        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => registry.ListToolsAsync(
                new McpListToolsParams { ServerId = "" }, CancellationToken.None));
        }
    }

    [Fact]
    public async Task ListTools_MissingCommandAndUrl_ThrowsArgumentException()
    {
        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => registry.ListToolsAsync(
                new McpListToolsParams { ServerId = "no-launch-info" }, CancellationToken.None));
        }
    }

    /// <summary>
    /// Validation happens BEFORE any launch, so this test must stay asset-free: it runs in the
    /// unit-only gate step where nothing is spawned and no test asset is guaranteed to be built.
    /// Resolving <c>GetEchoServerExePath()</c> here coupled a pure argument check to a built exe
    /// (and to the platform's apphost suffix), which is how the ubuntu gate went red.
    /// </summary>
    [Fact]
    public async Task CallTool_MissingToolName_ThrowsArgumentException()
    {
        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            await Assert.ThrowsAnyAsync<ArgumentException>(() => registry.CallToolAsync(
                new McpCallToolParams
                {
                    ServerId = "s",
                    Command = "placeholder-never-spawned",
                    ToolName = "",
                }, CancellationToken.None));
        }
    }

    [Fact]
    public async Task KilledChildProcess_AutoRecovers_OnNextCall()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var marker = "m-" + Guid.NewGuid().ToString("N")[..8];
            var launch = new McpCallToolParams
            {
                ServerId = "recover",
                Command = GetEchoServerExePath(),
                ToolName = "spawn_args",
                Args = ["--marker", marker],
                TimeoutMs = ToolTimeoutMs,
            };

            var first = await registry.CallToolAsync(launch, CancellationToken.None);
            Assert.Contains(marker, Text(first));

            var exitCall = new McpCallToolParams
            {
                ServerId = launch.ServerId,
                Command = launch.Command,
                Args = launch.Args,
                ToolName = "exit",
                TimeoutMs = ToolTimeoutMs,
            };
            await Assert.ThrowsAnyAsync<Exception>(
                () => registry.CallToolAsync(exitCall, CancellationToken.None));

            var third = await registry.CallToolAsync(launch, CancellationToken.None);
            Assert.False(third.GetProperty("isError").GetBoolean());
            Assert.Contains(marker, Text(third));

            var tools = (await registry.ListToolsAsync(new McpListToolsParams
            {
                ServerId = launch.ServerId,
                Command = launch.Command,
                Args = launch.Args,
            }, CancellationToken.None)).GetProperty("tools");
            Assert.True(tools.GetArrayLength() >= 5);
        }
    }

    [Fact]
    public async Task CallTool_Cyrillic_RoundTripsUnescaped()
    {
        IntegrationGate.SkipIfDisabled();

        var registry = QuietMcpClientRegistry.Create();
        await using (registry)
        {
            var result = await registry.CallToolAsync(new McpCallToolParams
            {
                ServerId = "cyr-test",
                Command = GetEchoServerExePath(),
                ToolName = "cyr",
                Arguments = JsonSerializer.SerializeToElement(new { text = "мир — «тест» \"в кавычках\"" }),
                TimeoutMs = ToolTimeoutMs,
            }, CancellationToken.None);

            Assert.False(result.GetProperty("isError").GetBoolean());
            var text = Text(result);
            Assert.Contains("Привет, мир — «тест» \"в кавычках\"!", text);
            Assert.DoesNotContain("\\u", result.GetRawText());
            Assert.DoesNotContain("\\u04", text);
        }
    }

    /// <summary>
    /// The registry's two channels are delegates, not <c>Console</c>: that is what keeps the test
    /// run silent while a spawned host still drains them into the supervisor log.
    /// <para>
    /// Both channels are asserted: the lifecycle line (<c>log</c>) and the server's stderr
    /// (<c>logError</c>). Reverting either to <c>Console</c> makes this test fail — the no-op
    /// factory is what every other test in this file relies on.
    /// </para>
    /// </summary>
    [Fact]
    public async Task RegistryLog_GoesThroughTheSeam()
    {
        IntegrationGate.SkipIfDisabled();

        var lines = new List<string>();
        var serverErrors = new List<string>();
        var registry = QuietMcpClientRegistry.Create(log: lines.Add, logError: serverErrors.Add);
        await using (registry)
        {
            await registry.ListToolsAsync(new McpListToolsParams
            {
                ServerId = "seam-test",
                Command = GetEchoServerExePath(),
            }, CancellationToken.None);

            await registry.StopAllAsync();
        }

        // The stderr reader is a background task of the transport: the line may arrive after the
        // tool call has already returned.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (serverErrors.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20, CancellationToken.None);

        Assert.Contains(lines, l => l.Contains("seam-test", StringComparison.Ordinal) && l.Contains("started", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("seam-test", StringComparison.Ordinal) && l.Contains("stopped", StringComparison.Ordinal));
        Assert.Contains(serverErrors, l => l.Contains("echo server starting", StringComparison.Ordinal));
    }

    private static string Text(JsonElement toolResult)
        => toolResult.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;

    private static async Task<string> CallGetEnv(McpClientRegistry registry, string variableName)
    {
        return await CallGetEnvWith(registry, "echo-env-test", null, variableName);
    }

    private static async Task<string> CallGetEnvWith(
        McpClientRegistry registry,
        string serverId,
        Dictionary<string, string>? env,
        string variableName)
    {
        var result = await registry.CallToolAsync(new McpCallToolParams
        {
            ServerId = serverId,
            Command = GetEchoServerExePath(),
            ToolName = "get_env",
            Arguments = JsonSerializer.SerializeToElement(new { name = variableName }),
            Env = env,
            TimeoutMs = ToolTimeoutMs,
        }, CancellationToken.None);

        return result.GetProperty("content")[0].GetProperty("text").GetString() ?? string.Empty;
    }
}
