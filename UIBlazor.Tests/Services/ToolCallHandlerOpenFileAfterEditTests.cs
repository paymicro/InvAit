namespace UIBlazor.Tests.Services;

using UIBlazor.VS;

/// <summary>
/// <see cref="ToolCallHandler"/> fires a fire-and-forget <c>open_file</c> after a successful
/// <c>edit_file</c> or <c>create_file</c> when <c>ToolSettings.OpenFileAfterEdit</c> is true (the default).
/// The open is best-effort: a failure to reveal the tab must not fail the edit itself.
/// </summary>
public partial class ToolCallHandlerTests
{
    private static Tool SuccessEditFileTool
        => new()
        {
            Name = "edit_file",
            DisplayName = "Edit File",
            Enabled = true,
            // The handler opens the file only for a WriteFiles tool — the fixture must say so.
            Category = ToolCategory.WriteFiles,
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Description = "edit",
                    Name = "edit_file",
                    Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult { Success = true, Result = "ok" })
        };

    private static Tool SuccessCreateFileTool
        => new()
        {
            Name = "create_file",
            DisplayName = "Create File",
            Enabled = true,
            // The handler opens the file only for a WriteFiles tool — the fixture must say so.
            Category = ToolCategory.WriteFiles,
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Description = "create",
                    Name = "create_file",
                    Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult { Success = true, Result = "ok" })
        };

    [Fact]
    public async Task ProcessToolCallsAsync_EditFile_DefaultSetting_OpensFile()
    {
        // Arrange — ToolSettings.OpenFileAfterEdit defaults to true.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());
        _toolManagerMock.Setup(t => t.GetTool("edit_file")).Returns(SuccessEditFileTool);

        var bridgeMock = new Mock<IVsBridge>();
        bridgeMock.Setup(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Success = true });

        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("edit_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/Program.cs","edits":[{"oldStr":"x","newStr":"y"}]}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the file is opened via the bridge.
        Assert.True(list[0].Result?.Success);
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.Is<string?>(p => p != null && p.Contains("src/Program.cs")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_EditFile_SettingOff_DoesNotOpenFile()
    {
        // Arrange — the user turned the setting off.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings { OpenFileAfterEdit = false });
        _toolManagerMock.Setup(t => t.GetTool("edit_file")).Returns(SuccessEditFileTool);

        var bridgeMock = new Mock<IVsBridge>();
        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("edit_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/Program.cs","edits":[{"oldStr":"x","newStr":"y"}]}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the bridge was never called to open the file.
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_EditFile_FailedEdit_DoesNotOpenFile()
    {
        // Arrange — the edit itself failed; the file must not be opened.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());

        var tool = new Tool
        {
            Name = "edit_file",
            DisplayName = "Edit File",
            Enabled = true,
            // WriteFiles so the test exercises the Success gate, not the category gate.
            Category = ToolCategory.WriteFiles,
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Description = "edit",
                    Name = "edit_file",
                    Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult { Success = false, ErrorMessage = "failed" })
        };
        _toolManagerMock.Setup(t => t.GetTool("edit_file")).Returns(tool);

        var bridgeMock = new Mock<IVsBridge>();
        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("edit_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/Program.cs","edits":[{"oldStr":"x","newStr":"y"}]}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(list[0].Result?.Success);
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_EditFile_NoVsBridge_DoesNotCrash()
    {
        // Arrange — sub-agent handler has no vsBridge (null). Must not throw.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());
        _toolManagerMock.Setup(t => t.GetTool("edit_file")).Returns(SuccessEditFileTool);

        var list = CreateList("edit_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/Program.cs","edits":[{"oldStr":"x","newStr":"y"}]}""";

        // Act
        await _sut.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the edit succeeded despite the missing bridge.
        Assert.True(list[0].Result?.Success);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_OtherTool_DoesNotOpenFile()
    {
        // Arrange — only edit_file and create_file trigger the open.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());
        _toolManagerMock.Setup(t => t.GetTool("read_files")).Returns(new Tool
        {
            Name = "read_files",
            DisplayName = "Read Files",
            Enabled = true,
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Description = "read",
                    Name = "read_files",
                    Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult { Success = true, Result = "content" })
        });

        var bridgeMock = new Mock<IVsBridge>();
        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("read_files", ToolApprovalStatus.Approved);

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_CreateFile_DefaultSetting_OpensFile()
    {
        // Arrange — ToolSettings.OpenFileAfterEdit defaults to true.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());
        _toolManagerMock.Setup(t => t.GetTool("create_file")).Returns(SuccessCreateFileTool);

        var bridgeMock = new Mock<IVsBridge>();
        bridgeMock.Setup(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new VsToolResult { Success = true });

        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("create_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/NewFile.cs","content":"class Foo { }"}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the file is opened via the bridge.
        Assert.True(list[0].Result?.Success);
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.Is<string?>(p => p != null && p.Contains("src/NewFile.cs")), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_CreateFile_SettingOff_DoesNotOpenFile()
    {
        // Arrange — the user turned the setting off.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings { OpenFileAfterEdit = false });
        _toolManagerMock.Setup(t => t.GetTool("create_file")).Returns(SuccessCreateFileTool);

        var bridgeMock = new Mock<IVsBridge>();
        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("create_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/NewFile.cs","content":"class Foo { }"}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the bridge was never called to open the file.
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_CreateFile_FailedEdit_DoesNotOpenFile()
    {
        // Arrange — the create itself failed; the file must not be opened.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());

        var tool = new Tool
        {
            Name = "create_file",
            DisplayName = "Create File",
            Enabled = true,
            // WriteFiles so the test exercises the Success gate, not the category gate.
            Category = ToolCategory.WriteFiles,
            NativeTool = new NativeToolDefinition
            {
                Function = new NativeToolFunction
                {
                    Description = "create",
                    Name = "create_file",
                    Parameters = new NativeParameters { Type = NativeToolType.String, Properties = [] }
                }
            },
            ExecuteAsync = (_, _) => Task.FromResult(new VsToolResult { Success = false, ErrorMessage = "failed" })
        };
        _toolManagerMock.Setup(t => t.GetTool("create_file")).Returns(tool);

        var bridgeMock = new Mock<IVsBridge>();
        var handler = new ToolCallHandler(_toolManagerMock.Object, bridgeMock.Object);

        var list = CreateList("create_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/NewFile.cs","content":"class Foo { }"}""";

        // Act
        await handler.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert
        Assert.False(list[0].Result?.Success);
        bridgeMock.Verify(b => b.ExecuteToolAsync(BasicEnum.OpenFile, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ProcessToolCallsAsync_CreateFile_NoVsBridge_DoesNotCrash()
    {
        // Arrange — sub-agent handler has no vsBridge (null). Must not throw.
        _toolManagerMock.Setup(t => t.Current).Returns(new ToolSettings());
        _toolManagerMock.Setup(t => t.GetTool("create_file")).Returns(SuccessCreateFileTool);

        var list = CreateList("create_file", ToolApprovalStatus.Approved);
        list[0].Function.Arguments = """{"filePath":"src/NewFile.cs","content":"class Foo { }"}""";

        // Act
        await _sut.ProcessToolCallsAsync(list, AppMode.Agent, TestContext.Current.CancellationToken);

        // Assert — the create succeeded despite the missing bridge.
        Assert.True(list[0].Result?.Success);
    }
}
