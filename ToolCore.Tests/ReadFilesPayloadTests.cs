using Shared.Contracts;

namespace ToolCore.Tests;

/// <summary>
/// The shape rules of `read_files`, pinned as SENTENCES — the refusal is the only thing the model
/// sees of a rejected call, so each case asserts the whole text it will read, not a boolean.
///
/// Every payload here goes through the SAME entry point a real call uses
/// (<c>ReadFilesPayload.TryParse</c> with the raw payload value), and the assertions use the exact
/// words <c>VSCode/src/toolHandlers/fileOps.ts</c> produces for the same payload.
/// </summary>
public class ReadFilesPayloadTests
{
    private const string RefusedNothingRead = "Nothing was read.";

    private static object? Files(string filesJson)
    {
        using var doc = JsonDocument.Parse(filesJson);
        return doc.RootElement.Clone();
    }

    private static bool Parse(string filesJson, out List<ReadFileParams> files, out string? refusal)
        => ReadFilesPayload.TryParse(Files(filesJson), out files, out refusal);

    /// <summary>
    /// The literal as the refusal echoes it: the raw JSON text, prefixed by its kind. Both hosts reuse
    /// the raw text, so a test that reformatted the value would be checking something else.
    /// </summary>
    private static string DescribeNumber(string literal) => "the number " + literal;

    // ── the array itself ─────────────────────────────────────────────────────────

    [Fact]
    public void TryParse_MissingFiles_AsksForTheArrayWithAnExample()
    {
        Assert.False(ReadFilesPayload.TryParse(null, out var files, out var refusal));

        Assert.Empty(files);
        Assert.Equal(
            "Failed to read 'files': the value is missing. Send a JSON array of reads, " +
            "e.g. [{\"path\": \"src/File.cs\"}]. Nothing was read.",
            refusal);
    }

    [Theory]
    [InlineData("\"oops\"", "the string \"oops\"")]
    [InlineData("{}", "an object {}")]
    [InlineData("7", "the number 7")]
    public void TryParse_FilesThatIsNotAnArray_NamesTheKindItReceived(string json, string described)
    {
        Assert.False(Parse(json, out var files, out var refusal));

        Assert.Empty(files);
        Assert.Equal($"Failed to read 'files': expected a JSON array, received {described}. {RefusedNothingRead}", refusal);
    }

    [Fact]
    public void TryParse_EmptyArray_IsAnEmptyPlan_NotAParseFailure()
    {
        // An empty array is a legal (empty) request; the host words it "No files specified.".
        Assert.True(Parse("[]", out var files, out var refusal));

        Assert.Null(refusal);
        Assert.Empty(files);
    }

    // ── one entry ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("[{\"path\":\"a.cs\"},null]", "entry 2 of 2 must be a JSON object with a 'path', received null")]
    [InlineData("[\"a.cs\"]", "entry 1 of 1 must be a JSON object with a 'path', received the string \"a.cs\"")]
    [InlineData("[7]", "entry 1 of 1 must be a JSON object with a 'path', received the number 7")]
    [InlineData("[[\"a.cs\"]]", "entry 1 of 1 must be a JSON object with a 'path', received an array [\"a.cs\"]")]
    public void TryParse_EntryThatIsNotAnObject_IsRefusedWithItsPosition(string json, string expectedBody)
    {
        Assert.False(Parse(json, out var files, out var refusal));

        Assert.Empty(files);
        Assert.Equal($"Failed to read 'files': {expectedBody}. {RefusedNothingRead}", refusal);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"path\":null}")]
    [InlineData("{\"path\":\"\"}")]
    [InlineData("{\"path\":\"   \"}")]
    [InlineData("{\"path\":42}")]
    [InlineData("{\"Path\":\"a.cs\",\"path\":null}")]
    public void TryParse_EntryWithoutAUsablePath_IsRefusedByPosition(string json)
    {
        // A blank path is the same mistake as a missing one: the host resolved it to the solution
        // root and answered "Path cannot be null or empty." from OUTSIDE its own error handling,
        // which destroyed the rest of the batch.
        Assert.False(Parse($"[{json}]", out var files, out var refusal));

        Assert.Empty(files);
        Assert.Equal(
            "Failed to read 'files': entry 1 of 1 has no 'path'. Each entry needs a 'path' string. Nothing was read.",
            refusal);
    }

    [Fact]
    public void TryParse_RefusalNamesTheBrokenEntryInASecondOne()
    {
        Assert.False(Parse("[{\"path\":\"a.cs\"},{\"path\":\"b.cs\",\"startLine\":\"2\"}]", out _, out var refusal));

        Assert.Equal(
            "Failed to read 'files': entry 2 of 2: 'startLine' must be a whole line number between 1 and 100000, " +
            "written as plain digits, or null for no range, received the string \"2\". Nothing was read.",
            refusal);
    }

    // ── a range ──────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("\"3\"", "the string \"3\"")]
    // `""` left this theory: a blank string is the same "no range" as null — see
    // TryParse_BlankStringRange_IsNoRange.
    [InlineData("true", "the boolean true")]
    [InlineData("{}", "an object {}")]
    // NOT `""` anymore: a blank string is the same "no range" as null (see
    // TryParse_BlankStringRange_IsNoRange) — weak models spell the absence that way, and refusing
    // it punished a synonym of a legal call.
    [InlineData("[]", "an array []")]
    [InlineData("1.5", "the number 1.5")]
    [InlineData("118.0", "the number 118.0")]
    [InlineData("0.0", "the number 0.0")]
    [InlineData("1.5e1", "the number 1.5e1")]      // the shift bug lived here: this was 150
    [InlineData("1e2", "the number 1e2")]
    [InlineData("1e-29", "the number 1e-29")]       // `TryGetDecimal` rounds this to 0
    [InlineData("1e400", "the number 1e400")]       // integral, but not a plain integer
    [InlineData("0.99999999999999999999999999999", "the number 0.99999999999999999999999999999")]
    [InlineData("100001", "the number 100001")]    // past the bound (100000)
    [InlineData("3000000000", "the number 3000000000")]
    [InlineData("-3000000000", "the number -3000000000")]
    public void TryParse_RangeThatIsNotAPlainLineNumber_IsRefused(string literal, string described)
    {
        // ONE theory, because there is ONE sentence: a string, a fraction, an exponent, a value past the
        // bound and a value wider than `int` all need the same correction — send plain digits in range.
        // Four theories stood here, one per failure KIND, and that split was the old two-sentence design
        // leaking into the tests: telling "not an integer" from "too big" needed a `long` parse and
        // earned nothing, since the model acts the same way on both.
        //
        // The literals are what a decimal-based test would have got WRONG. `TryGetDecimal` keeps 28-29
        // significant digits and rounds before any check runs, so `1e-29` arrived as `0` ("no range",
        // the WHOLE file, silently) and 29 nines as `1` (one line instead of a refusal). `TryGetInt32`
        // never looks at a fraction, so the hazard is unreachable. These used to be folded to -1 and
        // answered with the whole file while VS Code refused the call.
        Assert.False(Parse($"[{{\"path\":\"a.cs\",\"startLine\":{literal}}}]", out var files, out var refusal));

        Assert.Empty(files);
        Assert.Equal(
            "Failed to read 'files': entry 1 of 1: 'startLine' must be a whole line number between 1 and 100000, " +
            $"written as plain digits, or null for no range, received {described}. {RefusedNothingRead}",
            refusal);
    }

    [Fact]
    public void TryParse_TheBoundItself_IsAccepted()
    {
        Assert.True(Parse("[{\"path\":\"a.cs\",\"startLine\":100000}]", out var files, out var refusal), refusal);

        Assert.Null(refusal);
        Assert.Equal(100000, Assert.Single(files).StartLine);
    }

    [Theory]
    [InlineData("118", 118)]
    [InlineData("1", -1)] // `1` is the same slice as "no range" (skipCount 0), so it folds too
    [InlineData("0", -1)]
    [InlineData("-1", -1)]
    [InlineData("-3", -1)] // negative means "no range" and is normalised, not refused
    [InlineData("null", -1)]
    public void TryParse_IntegralRange_IsAcceptedAndNormalised(string literal, int expected)
    {
        Assert.True(Parse($"[{{\"path\":\"a.cs\",\"startLine\":{literal}}}]", out var files, out var refusal));

        Assert.Null(refusal);
        Assert.Equal(expected, Assert.Single(files).StartLine);
    }

    [Fact]
    public void TryParse_LineCountOne_IsACountNotACoordinate_AndStays()
    {
        // `startLine: 1` folds to "no range" because it is the same SLICE; `lineCount: 1` is one
        // line and folding it would answer with the whole file.
        Assert.True(Parse("[{\"path\":\"a.cs\",\"startLine\":1,\"lineCount\":1}]", out var files, out var refusal));

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal(-1, entry.StartLine);
        Assert.Equal(1, entry.LineCount);
    }

    /// <summary>
    /// A BLANK string is the same "no range" as null: weak models spell the absence with an empty
    /// string, and refusing that punished a synonym of a legal call — the read the model wanted
    /// (the whole file) was correct, only the spelling was off. Whitespace-only counts too. A
    /// NON-blank string ("3") stays a refusal, so this is a fold of the absence, not of numbers.
    /// </summary>
    [Theory]
    [InlineData("", "startLine")]
    [InlineData("", "lineCount")]
    [InlineData(" ", "startLine")]
    [InlineData(" ", "lineCount")]
    public void TryParse_BlankStringRange_IsNoRange(string literal, string field)
    {
        Assert.True(
            Parse($"[{{\"path\":\"a.cs\",\"{field}\":\"{literal}\"}}]", out var files, out var refusal),
            refusal);

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal(-1, entry.StartLine);
        Assert.Equal(-1, entry.LineCount);
    }

    [Fact]
    public void TryParse_NonBlankStringRange_IsStillRefused()
    {
        Assert.False(Parse("[{\"path\":\"a.cs\",\"startLine\":\"3\"}]", out _, out var refusal));

        Assert.NotNull(refusal);
        Assert.Contains("received the string \"3\"", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_AbsentRange_IsNoRange()
    {
        Assert.True(Parse("[{\"path\":\"a.cs\"}]", out var files, out var refusal));

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal("a.cs", entry.Path);
        // The PLAN is normalised, not the contract: an absent bound and every "no range" spelling
        // are one number by the time the host reads it, so the read loop never branches on null.
        Assert.Equal(-1, entry.StartLine);
        Assert.Equal(-1, entry.LineCount);
    }

    // ── normalisation and dedup ───────────────────────────────────────────────────

    [Fact]
    public void TryParse_ThreeSpellingsOfNoRange_CollapseIntoOneEntry()
    {
        // The dedup key is the whole request, so the spellings must be one number BEFORE the key:
        // otherwise the answer carries the same file three times and the model pays for all three.
        Assert.True(Parse(
            "[{\"path\":\"src/File.cs\",\"startLine\":null,\"lineCount\":null}," +
            "{\"path\":\"src/File.cs\",\"startLine\":-1,\"lineCount\":-1}," +
            "{\"path\":\"src/File.cs\",\"startLine\":0,\"lineCount\":0}," +
            "{\"path\":\"src/File.cs\"}]",
            out var files,
            out var refusal));

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal("src/File.cs", entry.Path);
        Assert.Equal(-1, entry.StartLine);
        Assert.Equal(-1, entry.LineCount);
    }

    [Fact]
    public void TryParse_TwoRangesOfOneFile_StayTwoReads()
    {
        Assert.True(Parse(
            "[{\"path\":\"a.cs\",\"startLine\":2,\"lineCount\":10}," +
            "{\"path\":\"a.cs\",\"startLine\":100,\"lineCount\":10}]",
            out var files,
            out _));

        Assert.Equal(2, files.Count);
        Assert.Equal(2, files[0].StartLine);
        Assert.Equal(100, files[1].StartLine);
    }

    [Fact]
    public void TryParse_StartLineOneAndNoRange_WithSameCount_CollapseIntoOneEntry()
    {
        // Both spellings ask for the SAME slice (skipCount 0), so they must reach the same dedup key:
        // otherwise the answer carries two entries of one file whose headers are identical.
        Assert.True(Parse(
            "[{\"path\":\"a.cs\",\"startLine\":null,\"lineCount\":2}," +
            "{\"path\":\"a.cs\",\"startLine\":1,\"lineCount\":2}," +
            "{\"path\":\"a.cs\",\"startLine\":0,\"lineCount\":2}]",
            out var files,
            out var refusal));

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal(-1, entry.StartLine);
        Assert.Equal(2, entry.LineCount);
    }

    [Theory]
    [InlineData("src/File.cs", "src/file.cs")]
    [InlineData("src/file.cs", "SRC/FILE.CS")]
    public void TryParse_PathsDifferingOnlyByCase_CollapseIntoOneEntry(string first, string second)
    {
        // The key folds case because on Windows these are ONE file: reading it twice returned the
        // model a duplicate it paid for. The VS Code host pins this too — and until this test the
        // C# half of the contract was unpinned, so deleting ToLowerInvariant stayed green here while
        // the sibling suite failed.
        Assert.True(Parse(
            $"[{{\"path\":\"{first}\"}},{{\"path\":\"{second}\"}}]",
            out var files,
            out var refusal));

        Assert.Null(refusal);
        // The FIRST spelling wins, which is what both hosts push into their dedup set.
        Assert.Equal(first, Assert.Single(files).Path);
    }

    [Fact]
    public void TryParse_KeepsRequestOrder()
    {
        Assert.True(Parse("[{\"path\":\"b.cs\"},{\"path\":\"a.cs\"}]", out var files, out _));

        Assert.Equal(new[] { "b.cs", "a.cs" }, new[] { files[0].Path, files[1].Path });
    }

    // ── the slice marker the formatter reads ─────────────────────────────────────

    [Theory]
    [InlineData(0, -1, null)]  // whole file: the ONLY shape printed unnumbered
    [InlineData(0, 0, null)]   // the same, spelled as 0
    [InlineData(0, 10, 1)]     // `lineCount` from the top is a SLICE that starts at line 1
    [InlineData(0, 1, 1)]      // `lineCount: 1` is a count, not a coordinate — still a slice
    [InlineData(9, -1, 10)]    // `startLine: 10` with no count
    [InlineData(9, 5, 10)]     // both bounds
    public void SliceStartLine_MarksASlice_AndOnlyAWholeFileIsNull(int skipCount, int lineCount, int? expected)
    {
        // A `lineCount` read from the top of the file used to arrive with `null` — the same value a
        // whole-file read carries — so the formatter printed it unnumbered and the model could not
        // tell 10 lines from a 500-line file. The VS Code host pins the same rule in `fileOps.test.ts`.
        Assert.Equal(expected, ReadFilesPayload.SliceStartLine(skipCount, lineCount));
    }

    // ── parity with the approval card and with the other host ────────────────────

    [Theory]
    [InlineData("Path", "StartLine", "LineCount")]
    [InlineData("PATH", "STARTLINE", "LINECOUNT")]
    [InlineData("path", "startline", "linecount")]
    public void TryParse_PropertyNamesAreReadIgnoringCase(string path, string startLine, string lineCount)
    {
        // `System.Text.Json` bound these with `PropertyNameCaseInsensitive = true` before this parser
        // existed, and the approval card reads them with `OrdinalIgnoreCase`. A case-sensitive read
        // would refuse a payload the UI had just rendered as a valid call.
        Assert.True(Parse(
            $"[{{\"{path}\":\"a.cs\",\"{startLine}\":2,\"{lineCount}\":3}}]",
            out var files,
            out var refusal));

        Assert.Null(refusal);
        var entry = Assert.Single(files);
        Assert.Equal("a.cs", entry.Path);
        Assert.Equal(2, entry.StartLine);
        Assert.Equal(3, entry.LineCount);
    }

    [Fact]
    public void TryParse_UnknownExtraField_IsIgnored()
    {
        Assert.True(Parse("[{\"path\":\"a.cs\",\"encoding\":\"utf-8\"}]", out var files, out var refusal));

        Assert.Null(refusal);
        Assert.Equal("a.cs", Assert.Single(files).Path);
    }

    [Theory]
    // `startLine:""` left this theory: a blank string is the same "no range" as null — see
    // TryParse_BlankStringRange_IsNoRange.
    [InlineData("[{\"path\":\"a.cs\",\"lineCount\":1.5}]")]
    [InlineData("[\"a.cs\"]")]
    [InlineData("{}")]
    public void TryParse_Refusal_NeverQuotesAJsonPathOrAPosition(string json)
    {
        // The text this replaces was `The JSON value could not be converted to
        // System.Nullable`1[System.Int32]. Path: $[0].startLine | LineNumber: 5`, where every number
        // described the pretty-printed COPY `JsonUtils.GetObject` had serialised, and the CLR type
        // name described an implementation detail. None of that is the model's payload.
        Assert.False(Parse(json, out _, out var refusal));

        Assert.NotNull(refusal);
        Assert.DoesNotContain("LineNumber", refusal, System.StringComparison.Ordinal);
        Assert.DoesNotContain("BytePositionInLine", refusal, System.StringComparison.Ordinal);
        Assert.DoesNotContain("Path: $", refusal, System.StringComparison.Ordinal);
        Assert.DoesNotContain("could not be converted", refusal, System.StringComparison.Ordinal);
        Assert.DoesNotContain("System.Nullable", refusal, System.StringComparison.Ordinal);
        Assert.DoesNotContain("System.Collections", refusal, System.StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_HugeOffendingValue_IsCutAndMarked()
    {
        var huge = new string('x', 500);

        Assert.False(Parse($"[{{\"path\":\"a.cs\",\"startLine\":\"{huge}\"}}]", out _, out var refusal));

        Assert.NotNull(refusal);
        Assert.DoesNotContain(huge, refusal, System.StringComparison.Ordinal);
        // A cut JSON string keeps its opening AND its closing quote: `the string "xxx…"`.
        Assert.Contains("received the string \"", refusal, System.StringComparison.Ordinal);
        Assert.Contains("…\"", refusal, System.StringComparison.Ordinal);
    }

    [Fact]
    public void TryParse_Failure_PublishesNothing()
    {
        // The plan is assembled locally and published only on success, so a caller that ignores the
        // return value cannot read half a payload this method already refused.
        Assert.False(Parse("[{\"path\":\"a.cs\"},{\"path\":\"b.cs\",\"startLine\":\"2\"}]", out var files, out _));

        Assert.Empty(files);
    }
}
