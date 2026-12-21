namespace UIBlazor.Models;

/// <summary>
/// The ONE place that knows the shape of the plan marker: <c>&lt;implementPlan /&gt;</c>.
/// <para>
/// The marker is the only thing the UI reads to know that a message proposes a plan. The plan
/// itself is ordinary markdown - there is no tag around it and no second render of the same text,
/// which is what the old <c>&lt;plan&gt;...&lt;/plan&gt;</c> pair did (a regex extracted the body
/// into a separate bubble while the parser cut the stream into segments).
/// </para>
/// <para>
/// The marker stays in <see cref="VisualChatMessage.Content"/>: it is part of what the model said,
/// so the wire history carries it and the model sees its own convention on the next turn. Only the
/// RENDER strips it.
/// </para>
/// <para>
/// Known limitation: the scan is context-free, so a marker quoted inside a fenced code block or in
/// prose is treated like a real one. The prompt asks for the marker on its own line at the end of
/// the message, and a message that documents the marker is rarer than a model that forgets the
/// line break - hence the tolerance.
/// </para>
/// </summary>
public static class PlanMarker
{
    /// <summary>Prefix that must be present before any scanning is attempted.</summary>
    public const string Open = "<implementPlan";

    /// <summary>The canonical spelling the system prompt asks the model for.</summary>
    public const string Canonical = "<implementPlan />";

    /// <summary>
    /// Shortest trailing fragment that <c>dropIncompleteTail</c> is allowed to drop. Without a
    /// floor a lone <c>&lt;</c> at the end of a streaming line (real text) would vanish until the
    /// next chunk.
    /// </summary>
    private const int MinPartialLength = 4;

    /// <summary>True when the text carries the marker (complete or not).</summary>
    public static bool IsPresent(string? content)
        => !string.IsNullOrEmpty(content) && content.Contains(Open, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Removes every complete marker from <paramref name="content"/>. A message without a marker
    /// returns the SAME string instance - the common case must not allocate on every render.
    /// <para>
    /// A marker that occupies its own line takes the whole line with it, indentation included:
    /// leaving an empty line (or gluing the indentation onto the next line) would be a visible
    /// artifact of a UI signal.
    /// </para>
    /// </summary>
    /// <param name="content">Message text.</param>
    /// <param name="dropIncompleteTail">
    /// True while the text is still streaming: a marker cut by the chunk boundary is dropped
    /// instead of being rendered as text for the few tokens it takes to arrive. After the stream
    /// the same half-written text IS what the model sent, so it is shown.
    /// </param>
    public static string Strip(string? content, bool dropIncompleteTail = false)
    {
        if (string.IsNullOrEmpty(content))
            return string.Empty;

        var sb = new StringBuilder(content.Length);
        var i = 0;
        var changed = false;

        while (i < content.Length)
        {
            var start = content.IndexOf(Open, i, StringComparison.OrdinalIgnoreCase);
            if (start < 0)
            {
                sb.Append(content, i, content.Length - i);
                break;
            }

            if (!TryMatch(content, start, out var end, out var complete))
            {
                // Not a marker after all - prose that happens to start with the prefix. Keep the
                // prefix and scan on, instead of eating the text up to the next '>'.
                sb.Append(content, i, start - i + Open.Length);
                i = start + Open.Length;
                continue;
            }

            sb.Append(content, i, start - i);

            if (!complete)
            {
                // The text ends inside the marker. While streaming it may be cut by the chunk
                // boundary, so it is dropped; after the stream it is what the model sent, so it
                // stays.
                if (!dropIncompleteTail)
                    sb.Append(content, start, content.Length - start);
                else
                    changed = true;
                break;
            }

            // Indentation of the marker's own line, if the marker is alone on it.
            var lineStart = start;
            while (lineStart > i && content[lineStart - 1] is ' ' or '\t')
                lineStart--;

            var wholeLine = (lineStart == 0 || content[lineStart - 1] is '\n' or '\r')
                            && IsRestOfLineBlank(content, end);

            if (wholeLine)
            {
                sb.Length -= start - lineStart;
                i = SkipLineBreak(content, end);
            }
            else
            {
                i = end;
            }

            changed = true;
        }

        if (dropIncompleteTail)
        {
            // A marker cut before even its prefix arrived ("<impl", "<implementPlan /"): the main
            // scan cannot see it, so the tail is checked separately. This runs even when a complete
            // marker was already removed - the partial one is still at the very end.
            var partial = TrailingPartialMarkerStart(sb);
            if (partial >= 0)
            {
                sb.Length = partial;
                changed = true;
            }
        }

        return changed ? sb.ToString().TrimEnd() : content;
    }

    /// <summary>
    /// Matches a marker starting at <paramref name="start"/>: <c>&lt;implementPlan</c>, optional
    /// whitespace and <c>/</c>, then <c>&gt;</c>.
    /// </summary>
    /// <returns>
    /// False when the text at <paramref name="start"/> is NOT a marker (prose that merely starts
    /// with the prefix). True otherwise, with <paramref name="complete"/> telling whether the
    /// closing <c>&gt;</c> was reached or the text ended inside the marker.
    /// </returns>
    private static bool TryMatch(string content, int start, out int end, out bool complete)
    {
        var i = start + Open.Length;

        while (i < content.Length)
        {
            var c = content[i];
            if (c is ' ' or '\t' or '/')
            {
                i++;
                continue;
            }

            if (c == '>')
            {
                end = i + 1;
                complete = true;
                return true;
            }

            break;
        }

        // Either the text ended inside the marker, or a character that cannot be part of it.
        complete = false;
        end = content.Length;
        return i == content.Length;
    }

    /// <summary>True when nothing but whitespace follows <paramref name="end"/> up to the line break.</summary>
    private static bool IsRestOfLineBlank(string content, int end)
    {
        var i = end;
        while (i < content.Length && content[i] is ' ' or '\t')
            i++;

        return i == content.Length || content[i] is '\n' or '\r';
    }

    /// <summary>Index just past the line break that ends the line at <paramref name="index"/>.</summary>
    private static int SkipLineBreak(string content, int index)
    {
        while (index < content.Length && content[index] is ' ' or '\t')
            index++;

        if (index < content.Length && content[index] is '\r')
            index++;

        if (index < content.Length && content[index] is '\n')
            index++;

        return index;
    }

    /// <summary>
    /// Start index of a marker that has begun but is not complete yet at the END of the buffer
    /// (a chunk boundary cut it), or <c>-1</c>.
    /// </summary>
    private static int TrailingPartialMarkerStart(StringBuilder sb)
    {
        var last = sb.Length - 1;
        if (last < 0 || sb[last] == '>')
            return -1;

        var lt = last;
        while (lt >= 0 && sb[lt] != '<')
            lt--;

        if (lt < 0)
            return -1;

        var length = sb.Length - lt;
        if (length < MinPartialLength || length >= Open.Length)
            return -1;

        for (var k = 0; k < length; k++)
        {
            if (char.ToUpperInvariant(sb[lt + k]) != char.ToUpperInvariant(Open[k]))
                return -1;
        }

        return lt;
    }
}
