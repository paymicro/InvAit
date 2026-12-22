using System.Text;
using System.Text.Json;
using Shared.Contracts;

namespace UIBlazor.Services;

/// <summary>
/// Formats <see cref="FileContent"/> arrays into the text the model reads — unix-like: a numbered
/// line is <c>N:line</c>, and the file name and the numbers appear only when the answer needs them
/// (see <see cref="Format"/>).
/// Also provides deserialization with graceful fallback for backward compatibility
/// (old sessions in localStorage may contain raw markdown text instead of JSON).
/// </summary>
public static class FileContentFormatter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    /// <summary>
    /// Tries to deserialize content as a JSON array of <see cref="FileContent"/>.
    /// Returns null if the content is not structured file content (e.g. raw text from bash, old sessions).
    /// Validates that at least one item has a non-empty <see cref="FileContent.Path"/> or non-empty <see cref="FileContent.Lines"/>.
    /// </summary>
    public static List<FileContent>? TryDeserialize(string content)
    {
        if (string.IsNullOrEmpty(content))
            return null;

        var trimmed = content.TrimStart();
        if (!trimmed.StartsWith('['))
            return null;

        try
        {
            var result = JsonSerializer.Deserialize<List<FileContent>>(content, JsonOptions);
            if (result is null || result.Count == 0)
                return null;

            // Validate: at least one item must look like a real FileContent
            // (non-empty Path or non-empty Lines), otherwise it's some other JSON array
            var hasValid = false;
            foreach (var fc in result)
            {
                if (!string.IsNullOrEmpty(fc.Path) || (fc.Lines is { Count: > 0 }))
                {
                    hasValid = true;
                    break;
                }
            }

            return hasValid ? result : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Formats <see cref="FileContent"/> array into text the model reads.
    /// <para>
    /// The shape follows the unix tools the model already knows: a numbered line is <c>N:line</c>
    /// (like <c>grep -n</c>), and a file's NAME is printed only when the answer needs it. A single
    /// file read in full through <c>read_files</c> is therefore the file itself — no header, no
    /// numbers, no fence — which is what <c>cat</c> gives.
    /// </para>
    /// </summary>
    /// <param name="files">The entries of one answer, in request order.</param>
    /// <param name="toolName">
    /// The tool that produced the answer. It decides whether the model already knows which file the
    /// content belongs to: <c>read_files</c> carries the path in its arguments, <c>read_open_file</c>
    /// takes NO arguments (the path comes from the IDE), so its answer must name the file — a bare
    /// content block would reach the model with no way to attribute it, and a sub-agent has no
    /// "active file" block in its prompt either. <c>null</c> is treated as "not asked by path".
    /// </param>
    public static string Format(List<FileContent> files, string? toolName = null)
    {
        var sb = new StringBuilder();

        // More than one entry in the answer: the model needs to know which file each block belongs
        // to, and where a line sits in it.
        var multiple = files.Count > 1;

        // The model named the file itself, so the answer need not repeat the name.
        var askedByPath = string.Equals(toolName, BuiltInToolEnum.ReadFiles, StringComparison.OrdinalIgnoreCase);

        // How many entries each path has. Two entries of one file need a distinguishable header even
        // when neither carries a StartLine (both start at line 1), which is the case the old
        // `StartLine is not null` test could not see.
        var pathCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            var key = file.Path ?? string.Empty;
            pathCounts[key] = pathCounts.TryGetValue(key, out var count) ? count + 1 : 1;
        }

        for (var i = 0; i < files.Count; i++)
        {
            var fc = files[i];

            if (i > 0)
            {
                sb.AppendLine();
                sb.AppendLine("---");
                sb.AppendLine();
            }

            var hasError = !string.IsNullOrEmpty(fc.Error);
            var lines = fc.Lines;
            var hasLines = lines is { Count: > 0 };

            // A header NAMES the file. Needed when the answer carries more than one entry, when the
            // entry failed (the error text alone names no file), when there is nothing else to
            // show — an empty file would otherwise format to an empty string — and when the model
            // never asked for a path at all (`read_open_file`).
            if (multiple || hasError || !hasLines || !askedByPath)
            {
                sb.AppendLine($"### {fc.Path}{HeaderRange(fc, pathCounts)}");
            }

            if (hasError)
            {
                sb.AppendLine(fc.Error);
                continue;
            }

            if (!hasLines)
                continue;

            // A number is the ORDINAL of the line in what the model receives, starting from the
            // slice's `startLine` — NOT a coordinate in the file: the content filter strips lines
            // before this runs, so the ordinals close up over the survivors. A whole file read on
            // its own needs no ordinal; a SLICE does (its first line is not line 1), and so does any
            // answer with several entries — otherwise the model cannot tell which file a line came
            // from. `StartLine` is set by the host whenever the read was a SLICE, including a
            // `lineCount` read from the top of the file (it then carries 1, which is what makes such
            // a read distinguishable from a whole file); `TotalLines` means the read was TRUNCATED
            // at the 2000-line cap — a slice by another name.
            if (multiple || fc.StartLine is not null || fc.TotalLines is not null)
            {
                var startLine = fc.StartLine ?? 1;
                for (var j = 0; j < lines!.Count; j++)
                {
                    sb.Append(startLine + j);
                    sb.Append(':');
                    sb.AppendLine(lines[j]);
                }
            }
            else
            {
                foreach (var line in lines!)
                    sb.AppendLine(line);
            }

            // Одна ветка вместо двух: `StartLine ?? 1` сводит «начало файла» и «срез с N» к одной
            // арифметике. Эквивалентность проверена по краям: (null,5,10) → 1-5, (3,5,10) → 3-7,
            // а (null,10,10) и (3,8,10) → ничего, как и раньше.
            // A slice with no lines has no range to name, so an empty slice prints no notice either:
            // it used to offer "Showing lines 1-0".
            if (fc.TotalLines is { } total && SliceRange(fc) is { } slice && slice.To < total)
            {
                sb.AppendLine($"[... File has {total} lines total. Showing lines {slice.From}-{slice.To}. Use startLine={slice.To + 1} to read the rest ...]");
            }
        }

        return sb.ToString();
    }

    /// <summary>
    /// 1-based inclusive range of the slice, or <c>null</c> when there is nothing to number (an error
    /// entry, an empty file). ONE place for the arithmetic: the header and the truncation notice must
    /// never disagree about which lines a slice covers.
    /// </summary>
    private static (int From, int To)? SliceRange(FileContent fc)
    {
        if (fc.Lines is not { Count: > 0 } lines)
            return null;

        var from = fc.StartLine ?? 1;
        return (from, from + lines.Count - 1);
    }

    /// <summary>
    /// The <c> (lines X-Y)</c> suffix of the header, and ONLY a disambiguator: it appears when the
    /// same path has more than one entry, where two byte-identical <c>### path</c> headers read as a
    /// duplicate of that file rather than as two slices. The line numbers already say where a slice
    /// starts, so a unique path keeps the bare header.
    /// <para>
    /// An entry with no slice (an error, an empty file) has no range to name, so two FAILED reads of
    /// one file at different offsets still print two identical blocks. The hosts do not carry the
    /// requested range onto a failed read — <see cref="FileContent.StartLine"/> is the start of the
    /// returned SLICE, and a failure has none — so the ambiguity is accepted and written down in
    /// <c>docs/dev/edit-matching.md</c> rather than papered over with a field that would lie.
    /// </para>
    /// </summary>
    private static string HeaderRange(FileContent fc, Dictionary<string, int> pathCounts)
    {
        if (SliceRange(fc) is not { } slice)
            return string.Empty;

        var repeated = pathCounts.TryGetValue(fc.Path ?? string.Empty, out var count) && count > 1;
        return repeated ? $" (lines {slice.From}-{slice.To})" : string.Empty;
    }

    /// <summary>
    /// Formats content for display. If content is structured file JSON, deserializes and formats.
    /// Otherwise returns the original content (backward compatibility).
    /// </summary>
    public static string FormatContent(string content, string? toolName = null)
    {
        var files = TryDeserialize(content);
        return files is not null ? Format(files, toolName) : content;
    }
}
