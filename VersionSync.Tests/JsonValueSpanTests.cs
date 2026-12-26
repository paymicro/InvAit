using VersionSync;

namespace VersionSync.Tests;

/// <summary>
/// The span locator. It exists so a version bump is a SPLICE — the value's characters are replaced
/// in place — rather than a re-serialisation that reformats the whole file. Its failure mode is
/// silent: a span one character off writes a mangled version, and a span that lands on a
/// dependency's "version" writes a wrong number into a file the build still accepts.
/// </summary>
public class JsonValueSpanTests
{
    [Fact]
    public void TryFind_RootProperty_ReturnsTheValueSpan()
    {
        const string json = "{\n  \"name\": \"invaitcode\",\n  \"version\": \"0.1.7\"\n}\n";

        Assert.True(JsonValueSpan.TryFind(json, new[] { "version" }, out var start, out var length));
        Assert.Equal("0.1.7", json.Substring(start, length));
    }

    [Fact]
    public void TryFind_NestedPath_ReturnsTheNestedValueSpan()
    {
        const string json =
            "{\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"packages\": {\n" +
            "    \"\": { \"version\": \"0.1.7\" }\n" +
            "  }\n" +
            "}\n";

        Assert.True(JsonValueSpan.TryFind(json, new[] { "packages", "", "version" }, out var start, out var length));

        // The root copy sits earlier in the file; the empty-key path must reach the second one.
        Assert.True(start > json.IndexOf("\"packages\"", StringComparison.Ordinal));
        Assert.Equal("0.1.7", json.Substring(start, length));
    }

    /// <summary>
    /// Every dependency entry in package-lock.json has its own "version". A path that stopped
    /// matching at the right depth would splice a dependency's version instead of the project's.
    /// </summary>
    [Fact]
    public void TryFind_DependencyVersion_IsNotReachedByTheRootPath()
    {
        const string json =
            "{\n" +
            "  \"version\": \"0.1.7\",\n" +
            "  \"packages\": {\n" +
            "    \"node_modules/chai\": { \"version\": \"4.5.0\" }\n" +
            "  }\n" +
            "}\n";

        Assert.True(JsonValueSpan.TryFind(json, new[] { "version" }, out var start, out var length));
        Assert.Equal("0.1.7", json.Substring(start, length));
    }

    [Fact]
    public void TryFind_AbsentPath_ReturnsFalse()
    {
        const string json = "{ \"name\": \"invaitcode\" }";

        Assert.False(JsonValueSpan.TryFind(json, new[] { "version" }, out _, out _));
    }

    [Fact]
    public void TryFind_PathThroughAnArray_ReturnsFalse()
    {
        const string json = "{ \"items\": [ { \"version\": \"1.0.0\" } ] }";

        Assert.False(JsonValueSpan.TryFind(json, new[] { "items", "version" }, out _, out _));
    }

    /// <summary>
    /// A non-string value is not the version. Reporting it as found would let the caller splice a
    /// string over a number.
    /// </summary>
    [Fact]
    public void TryFind_NumberValue_ReturnsFalse()
    {
        const string json = "{ \"version\": 3 }";

        Assert.False(JsonValueSpan.TryFind(json, new[] { "version" }, out _, out _));
    }

    /// <summary>
    /// A key that merely CONTAINS the target name is a different key. The walker compares whole
    /// decoded keys, so "lockfileVersion" is not "version".
    /// </summary>
    [Fact]
    public void TryFind_KeyThatMerelyContainsTheName_ReturnsFalse()
    {
        const string json = "{ \"lockfileVersion\": 3 }";

        Assert.False(JsonValueSpan.TryFind(json, new[] { "version" }, out _, out _));
    }

    /// <summary>
    /// The span covers the characters BETWEEN the quotes, so the caller's splice must leave the
    /// quotes themselves intact.
    /// </summary>
    [Fact]
    public void TryFind_SpanExcludesTheQuotes()
    {
        const string json = "{ \"version\": \"0.1.7\" }";

        Assert.True(JsonValueSpan.TryFind(json, new[] { "version" }, out var start, out var length));
        Assert.Equal('"', json[start - 1]);
        Assert.Equal('"', json[start + length]);
    }

    /// <summary>
    /// A truncated document must not send the walker into an endless loop — it is handed whatever
    /// is on disk, including a half-written file.
    /// </summary>
    [Theory]
    [InlineData("{")]
    [InlineData("{ \"version\": ")]
    [InlineData("{ \"version\": \"0.1.7")]
    [InlineData("[[[[[[")]
    [InlineData("")]
    public void TryFind_TruncatedOrMalformedDocument_Terminates(string json)
    {
        Assert.False(JsonValueSpan.TryFind(json, new[] { "version" }, out _, out _));
    }
}
