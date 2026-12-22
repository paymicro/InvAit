namespace UIBlazor.Tests.Services;

using Shared.Contracts;

/// <summary>
/// Tests for <seealso cref="FileContentFormatter"/>.
/// </summary>
public class FileContentFormatterTests
{
    #region TryDeserialize

    [Fact]
    public void TryDeserialize_EmptyContent_ReturnsNull()
    {
        Assert.Null(FileContentFormatter.TryDeserialize(""));
        Assert.Null(FileContentFormatter.TryDeserialize(null!));
    }

    [Fact]
    public void TryDeserialize_NonJsonContent_ReturnsNull()
    {
        Assert.Null(FileContentFormatter.TryDeserialize("Just plain text"));
        Assert.Null(FileContentFormatter.TryDeserialize("### Program.cs\n```\ncode\n```"));
    }

    [Fact]
    public void TryDeserialize_JsonArray_ReturnsFileContents()
    {
        var json = """[{"path":"Program.cs","lines":["using System;","var x = 1;"]}]""";

        var result = FileContentFormatter.TryDeserialize(json);

        Assert.NotNull(result);
        Assert.Single(result);
        Assert.Equal("Program.cs", result![0].Path);
        Assert.Equal(2, result[0].Lines.Count);
        Assert.Equal("using System;", result[0].Lines[0]);
    }

    [Fact]
    public void TryDeserialize_WithOptionalFields_ReturnsFileContents()
    {
        var json = """[{"path":"Big.cs","lines":["line1","line2"],"totalLines":500,"startLine":10}]""";

        var result = FileContentFormatter.TryDeserialize(json);

        Assert.NotNull(result);
        Assert.Equal(500, result![0].TotalLines);
        Assert.Equal(10, result[0].StartLine);
    }

    [Fact]
    public void TryDeserialize_WithErrorField_ReturnsFileContents()
    {
        var json = """[{"path":"missing.cs","lines":[],"error":"File doesn't exist."}]""";

        var result = FileContentFormatter.TryDeserialize(json);

        Assert.NotNull(result);
        Assert.Equal("File doesn't exist.", result![0].Error);
    }

    [Fact]
    public void TryDeserialize_EmptyPathAndLines_ReturnsNull()
    {
        // JSON array that deserializes but no item has valid Path or Lines
        var json = """[{"path":"","lines":[]}]""";

        var result = FileContentFormatter.TryDeserialize(json);

        Assert.Null(result);
    }

    [Fact]
    public void TryDeserialize_NonFileContentJsonArray_ReturnsNull()
    {
        // Valid JSON array but not FileContent shape
        var json = """[{"name":"foo","value":"bar"}]""";

        var result = FileContentFormatter.TryDeserialize(json);

        Assert.Null(result);
    }

    #endregion

    #region Format

    [Fact]
    public void Format_SingleFileWhole_ReturnsRawText()
    {
        // One file read in full is the file itself: no header, no numbers, no fence. The model asked
        // for a file and gets a file — the same shape `cat` gives.
        var files = new List<FileContent>
        {
            new() { Path = "Program.cs", Lines = ["using System;", "var x = 1;"] }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        // The exact-equality assert below already pins the absence of a header, a fence and a
        // number prefix; a `DoesNotContain(":")` on top of it would only fail on a file whose
        // CONTENT has a colon.
        Assert.Equal("using System;" + Environment.NewLine + "var x = 1;" + Environment.NewLine, result);
        Assert.DoesNotContain("###", result);
        Assert.DoesNotContain("```", result);
    }

    [Fact]
    public void Format_SingleFileWhole_NotAskedByPath_IsNamed()
    {
        // `read_open_file` takes NO arguments — the path comes from the IDE, not from the model —
        // so a bare content block would reach the model with no way to attribute it. A sub-agent has
        // no "active file" block in its prompt either. The name is therefore printed, and the file
        // is still UNNUMBERED: it was read in full.
        var files = new List<FileContent>
        {
            new() { Path = "Program.cs", Lines = ["using System;", "var x = 1;"] }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadOpenFile);

        Assert.Equal(
            "### Program.cs" + Environment.NewLine +
            "using System;" + Environment.NewLine +
            "var x = 1;" + Environment.NewLine,
            result);
    }

    [Fact]
    public void Format_SingleFileWhole_NoToolName_IsNamed()
    {
        // A caller that does not say which tool produced the answer gets the SAFE shape: a missing
        // name is unrecoverable for the model, a redundant one costs a few tokens.
        var files = new List<FileContent>
        {
            new() { Path = "Program.cs", Lines = ["using System;"] }
        };

        var result = FileContentFormatter.Format(files);

        Assert.Contains("### Program.cs", result);
        Assert.Contains("using System;", result);
    }

    [Fact]
    public void Format_SingleFileSlice_NumbersFromStartLineWithoutHeader()
    {
        // A SLICE needs the map from a line to its place in the file, so it is numbered — `N:line`,
        // the shape `grep -n` prints. The file name is NOT repeated: the answer carries one file.
        var files = new List<FileContent>
        {
            new() { Path = "Big.cs", Lines = ["line10", "line11"], StartLine = 10 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Equal("10:line10" + Environment.NewLine + "11:line11" + Environment.NewLine, result);
        Assert.DoesNotContain("###", result);
    }

    [Fact]
    public void Format_LineCountOnlyRead_IsNumbered()
    {
        // A `lineCount` read from the top of the file is a SLICE whose start is line 1. The host
        // marks it with `StartLine = 1`; without that it arrived as `null` and its lines were
        // indistinguishable from a whole file's — the model could not tell 10 lines from 500.
        var files = new List<FileContent>
        {
            new() { Path = "Big.cs", Lines = ["line1", "line2"], StartLine = 1 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Equal("1:line1" + Environment.NewLine + "2:line2" + Environment.NewLine, result);
    }

    [Fact]
    public void Format_MultipleFiles_AddsHeaderAndNumbers()
    {
        // Several entries: the model must know which file a line came from, so every entry is named
        // and numbered.
        var files = new List<FileContent>
        {
            new() { Path = "File1.cs", Lines = ["line1"] },
            new() { Path = "File2.cs", Lines = ["lineA"] }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Contains("### File1.cs", result);
        Assert.Contains("### File2.cs", result);
        Assert.Contains("---", result);
        Assert.Contains("1:line1", result);
        Assert.Contains("1:lineA", result);
    }

    [Fact]
    public void Format_WithError_ShowsErrorWithoutCodeBlock()
    {
        var files = new List<FileContent>
        {
            new() { Path = "missing.cs", Lines = [], Error = "File doesn't exist." }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        // The error text names no file, so the header stays even for a single entry.
        Assert.Contains("### missing.cs", result);
        Assert.Contains("File doesn't exist.", result);
        Assert.DoesNotContain("```", result);
    }

    [Fact]
    public void Format_WithNullLines_ShowsTheHeaderOnly()
    {
        // An empty file would otherwise format to an empty string, which reads as "nothing happened".
        var files = new List<FileContent>
        {
            new() { Path = "empty.cs", Lines = null! }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Contains("### empty.cs", result);
        Assert.DoesNotContain("```", result);
    }

    [Fact]
    public void Format_WithTotalLinesButNoTruncation_DoesNotShowNotice()
    {
        // TotalLines equals Lines.Count — file was read to the end
        var files = new List<FileContent>
        {
            new() { Path = "full.cs", Lines = ["line1", "line2"], TotalLines = 2 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.DoesNotContain("File has", result);
        Assert.DoesNotContain("startLine=", result);
    }

    [Fact]
    public void Format_WithStartLine_NumbersFromStartLine()
    {
        var files = new List<FileContent>
        {
            new() { Path = "Big.cs", Lines = ["line10", "line11"], StartLine = 10 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Contains("10:line10", result);
        Assert.Contains("11:line11", result);
    }

    [Fact]
    public void Format_WithTruncation_ShowsNotice()
    {
        var files = new List<FileContent>
        {
            new() { Path = "Big.cs", Lines = ["line1", "line2"], TotalLines = 500 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Contains("File has 500 lines total", result);
        Assert.Contains("Showing lines 1-2", result);
        Assert.Contains("startLine=3", result);
    }

    [Fact]
    public void Format_WithTruncationAndStartLine_ShowsCorrectNotice()
    {
        var files = new List<FileContent>
        {
            new() { Path = "Big.cs", Lines = ["line10", "line11"], StartLine = 10, TotalLines = 500 }
        };

        var result = FileContentFormatter.Format(files, BuiltInToolEnum.ReadFiles);

        Assert.Contains("Showing lines 10-11", result);
        Assert.Contains("startLine=12", result);
    }

    #endregion

    #region FormatContent (integration)

    [Fact]
    public void FormatContent_JsonContent_FormatsTheFile()
    {
        var json = """[{"path":"Program.cs","lines":["using System;","var x = 1;"]}]""";

        var result = FileContentFormatter.FormatContent(json, BuiltInToolEnum.ReadFiles);

        // One file read in full: the text itself, no header and no numbers.
        Assert.Contains("using System;", result);
        Assert.Contains("var x = 1;", result);
        Assert.DoesNotContain("### Program.cs", result);
        Assert.DoesNotContain("1:", result);
    }

    [Fact]
    public void FormatContent_RawText_ReturnsAsIs()
    {
        var content = "Just plain text from bash output";

        var result = FileContentFormatter.FormatContent(content);

        Assert.Equal(content, result);
    }

    [Fact]
    public void FormatContent_OldMarkdownFormat_ReturnsAsIs()
    {
        // Old sessions in localStorage may have this format
        var content = "### Program.cs\n```\nusing System;\n```";

        var result = FileContentFormatter.FormatContent(content);

        Assert.Equal(content, result);
    }

    #endregion

    #region Filter + Format pipeline

    [Fact]
    public void Pipeline_FilterThenFormat_StripsComments_KeepsCode()
    {
        var json = """[{"path":"Program.cs","lines":["using System;","// this is a comment","var x = 1;"]}]""";

        var filter = new ContentFilterService(Mock.Of<ICommonSettingsProvider>(
            x => x.Current == new CommonOptions
            {
                ContentFilter = new ContentFilterSettings
                {
                    IsEnabled = true,
                    StripComments = true,
                    StripBlankLines = false,
                    TrimWhitespace = false
                }
            }));

        var filtered = filter.Filter(json, "read_files");

        // Comment should be removed, code preserved
        Assert.DoesNotContain("// this is a comment", filtered);
        Assert.Contains("using System;", filtered);
        Assert.Contains("var x = 1;", filtered);
    }

    [Fact]
    public void Pipeline_FilterStripsBlankLines_KeepsCode()
    {
        var json = """[{"path":"Program.cs","lines":["using System;","","","var x = 1;"]}]""";

        var filter = new ContentFilterService(Mock.Of<ICommonSettingsProvider>(
            x => x.Current == new CommonOptions
            {
                ContentFilter = new ContentFilterSettings
                {
                    IsEnabled = true,
                    StripComments = false,
                    StripBlankLines = true,
                    TrimWhitespace = false
                }
            }));

        var filtered = filter.Filter(json, "read_files");

        // Blank lines removed
        Assert.Contains("using System;", filtered);
        Assert.Contains("var x = 1;", filtered);
        Assert.DoesNotContain("\n\n", filtered);
    }

    #endregion

    #region Range header and one truncation branch

    [Fact]
    public void Format_SameFileTwoRanges_RendersDistinguishableHeaders()
    {
        // Regression: the dedup key used to be the path ALONE, so the second range of one file was
        // dropped before formatting. Even once both entries arrive, two identical `### path`
        // headers read as a duplicate of one file rather than as two slices — hence the range.
        var result = FileContentFormatter.Format(
        [
            new() { Path = "Big.cs", Lines = ["line1", "line2"] },
            new() { Path = "Big.cs", Lines = ["line10", "line11"], StartLine = 10 }
        ], BuiltInToolEnum.ReadFiles);

        var headers = result
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith("### ", StringComparison.Ordinal))
            .ToList();

        // BOTH entries carry a range: the first one starts at line 1 and has no StartLine, so the
        // old `StartLine is not null` test printed a bare `### Big.cs` next to `### Big.cs (lines
        // 10-11)` — which reads as "the whole file, then a slice of it" instead of two slices.
        Assert.Equal(new[] { "### Big.cs (lines 1-2)", "### Big.cs (lines 10-11)" }, headers);

        // And the SLICES are the ones that were asked for, in ONE answer: each numbered from its own
        // start, neither replaced by the other, neither widened to the whole file.
        Assert.Contains("1:line1", result);
        Assert.Contains("2:line2", result);
        Assert.Contains("10:line10", result);
        Assert.Contains("11:line11", result);
    }

    [Fact]
    public void Format_SameFileTwoRangesStartingAtLineOne_RendersDistinguishableHeaders()
    {
        // The case the old header rule could not see: neither entry has a StartLine (both start at
        // line 1), so `StartLine is not null` was false for both and the answer carried two
        // byte-identical `### Big.cs` headers — the model could not tell which slice was which.
        var result = FileContentFormatter.Format(
        [
            new() { Path = "Big.cs", Lines = ["line1", "line2"] },
            new() { Path = "Big.cs", Lines = ["line1", "line2", "line3", "line4", "line5"] }
        ], BuiltInToolEnum.ReadFiles);

        var headers = result
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith("### ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new[] { "### Big.cs (lines 1-2)", "### Big.cs (lines 1-5)" }, headers);
    }

    [Fact]
    public void Format_SingleFileSlice_HasNoHeader()
    {
        // The line numbers already say where the slice starts, so a unique path needs no header —
        // the range in the header is a DISAMBIGUATOR for a repeated path, not a decoration.
        var result = FileContentFormatter.Format(
            [new() { Path = "Big.cs", Lines = ["line10", "line11"], StartLine = 10 }], BuiltInToolEnum.ReadFiles);

        Assert.DoesNotContain("###", result);
        Assert.DoesNotContain("(lines", result);
        Assert.Contains("10:line10", result);
    }

    [Fact]
    public void Format_RepeatedPathWithError_ErrorEntryHasNoRange()
    {
        // An error entry has no slice, so there is no range to name — the two headers must still be
        // distinguishable, and the error one is told apart by its text.
        var result = FileContentFormatter.Format(
        [
            new() { Path = "Big.cs", Lines = ["line1", "line2"] },
            new() { Path = "Big.cs", Lines = [], Error = "File doesn't exist." }
        ], BuiltInToolEnum.ReadFiles);

        var headers = result
            .Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.StartsWith("### ", StringComparison.Ordinal))
            .ToList();

        Assert.Equal(new[] { "### Big.cs (lines 1-2)", "### Big.cs" }, headers);
        Assert.Contains("File doesn't exist.", result);
    }

    [Fact]
    public void Format_RepeatedPathDifferingOnlyByCase_IsStillRepeated()
    {
        // The dedup key folds case (on Windows these are ONE file), so the header rule must fold it
        // too — otherwise `a.cs` and `A.cs` print two identical-looking headers.
        var result = FileContentFormatter.Format(
        [
            new() { Path = "Big.cs", Lines = ["line1"] },
            new() { Path = "BIG.CS", Lines = ["line9"], StartLine = 9 }
        ], BuiltInToolEnum.ReadFiles);

        Assert.Contains("### Big.cs (lines 1-1)", result);
        Assert.Contains("### BIG.CS (lines 9-9)", result);
    }

    [Fact]
    public void Format_TruncationWithoutStartLine_ShowsOneToCount()
    {
        var result = FileContentFormatter.Format(
            [new() { Path = "Big.cs", Lines = ["a", "b"], TotalLines = 10 }], BuiltInToolEnum.ReadFiles);

        Assert.Contains("Showing lines 1-2", result);
        Assert.Contains("Use startLine=3", result);
    }

    [Fact]
    public void Format_TruncationWithStartLine_ShowsTheSlice()
    {
        var result = FileContentFormatter.Format(
            [new() { Path = "Big.cs", Lines = ["a", "b"], StartLine = 3, TotalLines = 10 }], BuiltInToolEnum.ReadFiles);

        Assert.Contains("Showing lines 3-4", result);
        Assert.Contains("Use startLine=5", result);
    }

    [Theory]
    [InlineData(null, 2, 2)] // slice ends exactly at the last line
    [InlineData(3, 2, 4)]   // a later slice ends exactly at the last line
    public void Format_NoNotice_WhenTheSliceReachesTheEnd(int? startLine, int lineCount, int totalLines)
    {
        // Both SHAPES that reach the end. The two old branches handled these separately, and the
        // collapsed branch must keep both silent — a notice offering "the rest" of a complete file
        // sends the model on a pointless second read.
        var lines = Enumerable.Range(0, lineCount).Select(i => $"l{i}").ToArray();

        var result = FileContentFormatter.Format(
            [new() { Path = "Big.cs", Lines = [.. lines], StartLine = startLine, TotalLines = totalLines }], BuiltInToolEnum.ReadFiles);

        Assert.DoesNotContain("File has", result);
        Assert.DoesNotContain("Use startLine=", result);
    }

    #endregion
}
