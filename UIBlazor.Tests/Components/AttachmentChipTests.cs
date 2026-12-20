namespace UIBlazor.Tests.Components;

/// <summary>
/// Tests for <see cref="AttachmentChip"/>
/// </summary>
public class AttachmentChipTests : BunitContext
{
    public AttachmentChipTests()
    {
        Services.AddRadzenComponents();
    }

    #region Rendering Tests

    [Fact]
    public void ShouldRenderChipContainer()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var chip = cut.Find(".input-chip");
        Assert.NotNull(chip);
    }

    [Fact]
    public void ShouldRenderIcon()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, "fa-solid fa-file-code"));

        // Assert
        var iconSpan = cut.Find(".chip-icon");
        Assert.NotNull(iconSpan);
        Assert.Contains("fa-file-code", iconSpan.GetAttribute("class"));
    }

    [Fact]
    public void ShouldRenderFileName()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\MyFile.cs",
            FileName = "MyFile.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var nameSpan = cut.Find(".chip-name");
        Assert.NotNull(nameSpan);
        Assert.Equal("MyFile.cs", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldRenderDefaultIcon_WhenIconNotProvided()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act - don't set Icon parameter
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert - should use default FA icon "fa-solid fa-file"
        var iconSpan = cut.Find(".chip-icon");
        Assert.Contains("fa-file", iconSpan.GetAttribute("class"));
    }

    [Fact]
    public void ShouldRenderCustomIcon_WhenIconProvided()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.razor",
            FileName = "file.razor"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, "fa-solid fa-bolt"));

        // Assert
        var iconSpan = cut.Find(".chip-icon");
        Assert.Contains("fa-bolt", iconSpan.GetAttribute("class"));
    }

    [Fact]
    public void ShouldRenderCorrectStructure()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, "fa-solid fa-file-code"));

        // Assert - verify all elements are present
        var chip = cut.Find(".input-chip");
        Assert.NotNull(chip);
        var iconSpan = cut.Find(".chip-icon");
        Assert.NotNull(iconSpan);
        var nameSpan = cut.Find(".chip-name");
        Assert.NotNull(nameSpan);
        var removeButton = cut.Find(".chip-remove");
        Assert.NotNull(removeButton);
    }

    #endregion

    #region Parameter Tests

    [Fact]
    public void ShouldDisplayTokenFileName()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\Projects\\MyApp\\Services\\UserService.cs",
            FileName = "UserService.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("UserService.cs", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldDisplayFileName_WithSpecialCharacters()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\my-file.config.json",
            FileName = "my-file.config.json"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("my-file.config.json", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldDisplayFileName_WithUnicode()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\путь\\к\\файлу.cs",
            FileName = "файлу.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("файлу.cs", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldDisplayFileName_WithLongName()
    {
        // Arrange
        var longFileName = "VeryLongFileNameThatExceedsNormalLengthAndShouldBeTruncatedWithEllipsis.cs";
        var token = new FileToken
        {
            FilePath = $"C:\\path\\to\\{longFileName}",
            FileName = longFileName
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert - file name should be displayed (CSS handles truncation)
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal(longFileName, nameSpan.TextContent);
    }

    [Fact]
    public void ShouldUpdateDisplay_WhenTokenChanges()
    {
        // Arrange
        var token1 = new FileToken
        {
            FilePath = "C:\\path\\to\\FirstFile.cs",
            FileName = "FirstFile.cs"
        };

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token1));

        // Assert initial state
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("FirstFile.cs", nameSpan.TextContent);

        // Act - change token
        var token2 = new FileToken
        {
            FilePath = "C:\\path\\to\\SecondFile.cs",
            FileName = "SecondFile.cs"
        };

        cut.Render(parameters => parameters
            .Add(p => p.Token, token2));

        // Assert - should display new file name
        nameSpan = cut.Find(".chip-name");
        Assert.Equal("SecondFile.cs", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldUpdateDisplay_WhenIconChanges()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, "fa-solid fa-file-code"));

        // Assert initial icon
        var iconSpan = cut.Find(".chip-icon");
        Assert.Contains("fa-file-code", iconSpan.GetAttribute("class"));

        // Act - change icon
        cut.Render(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, "fa-solid fa-bolt"));

        // Assert - should display new icon
        iconSpan = cut.Find(".chip-icon");
        Assert.Contains("fa-bolt", iconSpan.GetAttribute("class"));
    }

    #endregion

    #region Event Tests

    [Fact]
    public async Task ShouldInvokeOnRemoveClick_WhenRemoveButtonClicked()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        var removeClicked = false;
        InputToken? receivedToken = null;

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.OnRemoveClick, EventCallback.Factory.Create<InputToken>(this, t =>
            {
                removeClicked = true;
                receivedToken = t;
            })));

        // Act
        var removeButton = cut.Find(".chip-remove");
        await cut.InvokeAsync(() => removeButton.Click());

        // Assert
        Assert.True(removeClicked);
        Assert.NotNull(receivedToken);
        Assert.Equal(token, receivedToken);
    }

    [Fact]
    public async Task ShouldPassCorrectToken_ToOnRemoveClick()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\Projects\\MyApp\\Program.cs",
            FileName = "Program.cs",
            FileContent = "file content here"
        };

        FileToken? receivedFileToken = null;

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.OnRemoveClick, EventCallback.Factory.Create<InputToken>(this, t => receivedFileToken = t as FileToken)));

        // Act
        var removeButton = cut.Find(".chip-remove");
        await cut.InvokeAsync(() => removeButton.Click());

        // Assert
        Assert.NotNull(receivedFileToken);
        Assert.Equal("C:\\Projects\\MyApp\\Program.cs", receivedFileToken.FilePath);
        Assert.Equal("Program.cs", receivedFileToken.FileName);
        Assert.Equal("file content here", receivedFileToken.FileContent);
    }

    [Fact]
    public async Task ShouldNotThrow_WhenOnRemoveClickNotProvided()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));
        // OnRemoveClick not set

        // Act & Assert - should not throw
        var removeButton = cut.Find(".chip-remove");
        var exception = await Record.ExceptionAsync(() => cut.InvokeAsync(() => removeButton.Click()));
        Assert.Null(exception);
    }

    [Fact]
    public async Task ShouldInvokeOnRemoveClick_MultipleTimes()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        var clickCount = 0;

        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.OnRemoveClick, EventCallback.Factory.Create<InputToken>(this, _ => clickCount++)));

        // Act - click multiple times
        var removeButton = cut.Find(".chip-remove");
        await cut.InvokeAsync(() => removeButton.Click());
        await cut.InvokeAsync(() => removeButton.Click());
        await cut.InvokeAsync(() => removeButton.Click());

        // Assert
        Assert.Equal(3, clickCount);
    }

    #endregion

    #region CSS Class Tests

    [Fact]
    public void ShouldHaveInputChipClass()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var chip = cut.Find("div.input-chip");
        Assert.NotNull(chip);
    }

    [Fact]
    public void ShouldHaveChipIconClass_OnIconSpan()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var iconSpan = cut.Find("i.chip-icon");
        Assert.NotNull(iconSpan);
    }

    [Fact]
    public void ShouldHaveChipNameClass_OnNameSpan()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var nameSpan = cut.Find("span.chip-name");
        Assert.NotNull(nameSpan);
    }

    [Fact]
    public void ShouldHaveChipRemoveClass_OnRemoveButton()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert
        var removeButton = cut.Find("button.chip-remove");
        Assert.NotNull(removeButton);
    }

    #endregion

    #region Icon Variations Tests

    [Theory]
    [InlineData("fa-solid fa-file", "document")]
    [InlineData("fa-solid fa-bolt", "razor")]
    [InlineData("fa-solid fa-globe", "html")]
    [InlineData("fa-solid fa-palette", "css")]
    [InlineData("fa-solid fa-file-code", "javascript")]
    [InlineData("fa-solid fa-list-check", "json")]
    [InlineData("fa-solid fa-file-lines", "text")]
    [InlineData("fa-solid fa-book", "markdown")]
    [InlineData("fa-solid fa-image", "image")]
    [InlineData("fa-solid fa-gear", "config")]
    [InlineData("fa-solid fa-cube", "project")]
    public void ShouldRenderVariousIcons(string icon, string description)
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.ext",
            FileName = $"file.{description}"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token)
            .Add(p => p.Icon, icon));

        // Assert
        var iconSpan = cut.Find(".chip-icon");
        Assert.Contains(icon, iconSpan.GetAttribute("class"));
    }

    #endregion

    #region FileToken Properties Tests

    [Fact]
    public void ShouldWork_WithTokenHavingEmptyFilePath()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "",
            FileName = "OnlyName.cs"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert - should render without errors
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("OnlyName.cs", nameSpan.TextContent);
    }

    [Fact]
    public void ShouldWork_WithTokenHavingFileContent()
    {
        // Arrange
        var token = new FileToken
        {
            FilePath = "C:\\path\\to\\file.cs",
            FileName = "file.cs",
            FileContent = "namespace Test { }"
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert - should render without errors (FileContent is not displayed in UI)
        var nameSpan = cut.Find(".chip-name");
        Assert.Equal("file.cs", nameSpan.TextContent);
    }

    #endregion

    #region ImageToken Tests

    [Fact]
    public void AttachmentChip_WithImageToken_RendersPreviewWithoutName()
    {
        // Arrange
        var token = new ImageToken
        {
            FileName = "shot.png",
            MimeType = "image/png",
            Base64 = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="
        };

        // Act
        var cut = Render<AttachmentChip>(parameters => parameters
            .Add(p => p.Token, token));

        // Assert - превью без имени, кнопка удаления поверх
        var chip = cut.Find(".image-chip");
        Assert.NotNull(chip);
        var img = chip.QuerySelector("img");
        Assert.NotNull(img);
        Assert.StartsWith("data:image/png;base64,", img.GetAttribute("src"));
        Assert.Throws<ElementNotFoundException>(() => cut.Find(".chip-name"));
        Assert.NotNull(cut.Find(".chip-remove"));
    }

    #endregion
}
