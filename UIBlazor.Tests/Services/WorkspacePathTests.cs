namespace UIBlazor.Tests.Services;

/// <summary>
/// <see cref="WorkspacePath"/>: нормализация значения для показа, ключ сравнения и сравнение.
/// </summary>
public class WorkspacePathTests
{
    [Theory]
    [InlineData(@"C:\Repo", @"C:\Repo")]
    [InlineData(@"C:\Repo\", @"C:\Repo")]
    [InlineData(@"C:\Repo///", @"C:\Repo")]
    [InlineData("  C:\\Repo  ", @"C:\Repo")]
    [InlineData(@"C:\Repo\Src", @"C:\Repo\Src")]
    [InlineData("/home/user/repo/", "/home/user/repo")]
    public void Normalize_TrimsWhitespaceAndTrailingSeparators(string input, string expected)
    {
        Assert.Equal(expected, WorkspacePath.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Normalize_EmptyOrWhitespace_IsEmptyString(string? input)
    {
        // Пустая строка — единственное представление «воркспейс неизвестен».
        Assert.Equal(string.Empty, WorkspacePath.Normalize(input));
    }

    [Theory]
    [InlineData(@"C:\", @"C:\")]
    [InlineData("C:/", "C:/")]
    [InlineData(@"\", @"\")]
    [InlineData("/", "/")]
    public void Normalize_Root_KeepsItsSeparator(string input, string expected)
    {
        // "C:\" — папка, "C:" — нет; срезать у корня разделитель значило бы показать не путь.
        Assert.Equal(expected, WorkspacePath.Normalize(input));
    }

    [Fact]
    public void Normalize_DriveWithoutSeparator_IsUnchanged()
    {
        // "C:" — не корень, а обозначение тома: дописывать ему разделитель нельзя.
        Assert.Equal("C:", WorkspacePath.Normalize("C:"));
    }

    [Fact]
    public void Normalize_KeepsInnerSeparatorsAsSent()
    {
        // Внутренние разделители не переписываются: значение показывается пользователю как есть.
        Assert.Equal(@"C:\Repo/Src", WorkspacePath.Normalize(@"C:\Repo/Src\"));
    }

    [Theory]
    [InlineData(@"C:\Repo", @"C:\Repo")]
    [InlineData(@"C:\Repo\", @"C:\Repo")]
    [InlineData(@"C:\Repo", "c:\\repo")]
    [InlineData("  C:\\Repo  ", @"C:\Repo\")]
    [InlineData(@"C:\Repo", "C:/Repo")]
    [InlineData(@"C:\Repo\Src", "C:/Repo/Src")]
    [InlineData("/home/user/repo", "/home/user/repo/")]
    public void AreSame_SameFolder_IgnoresCaseSeparatorsAndTrailingSlash(string left, string right)
    {
        // Один каталог приходит с разными разделителями: C:\Repo из VS, C:/Repo из VS Code.
        Assert.True(WorkspacePath.AreSame(left, right));
    }

    [Theory]
    [InlineData(@"C:\Repo", @"C:\Repo2")]
    [InlineData(@"C:\Repo", @"D:\Repo")]
    [InlineData(@"C:\Repo\Src", @"C:\Repo")]
    [InlineData("/home/user/repo", "/home/user/repo2")]
    public void AreSame_DifferentFolders_IsFalse(string left, string right)
    {
        Assert.False(WorkspacePath.AreSame(left, right));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", "")]
    [InlineData(@"C:\Repo", null)]
    [InlineData(null, @"C:\Repo")]
    [InlineData(@"C:\Repo", "")]
    [InlineData("   ", "   ")]
    public void AreSame_UnknownNeverMatches_EvenItself(string? left, string? right)
    {
        // «Неизвестно» не равно «неизвестно»: иначе, пока контекст IDE не пришёл, подсветились
        // бы все старые сессии сразу.
        Assert.False(WorkspacePath.AreSame(left, right));
    }

    [Fact]
    public void ComparisonKey_UnifiesSeparatorsAndCase()
    {
        Assert.Equal("c:/repo/src", WorkspacePath.ComparisonKey(@"C:\Repo\Src"));
        Assert.Equal("c:/repo/src", WorkspacePath.ComparisonKey("c:/repo/src/"));
    }

    [Fact]
    public void ComparisonKey_EmptyInput_IsEmpty()
    {
        Assert.Equal(string.Empty, WorkspacePath.ComparisonKey(null));
        Assert.Equal(string.Empty, WorkspacePath.ComparisonKey("  "));
    }
}
