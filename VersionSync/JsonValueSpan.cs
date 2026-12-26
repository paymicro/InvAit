using System.Text;

namespace VersionSync;

/// <summary>
/// Locates the source span of a STRING value at a JSON path, so a caller can splice a new value in
/// without re-serialising the document.
///
/// Why not <c>JsonDocument</c>: it hands back the value but not its position, and writing the
/// document back out reformats the whole file — indentation, key order, trailing newline. On
/// <c>package-lock.json</c> that is a 5 000-line diff for a one-character change, and npm rewrites
/// the file back on the next install, so the churn never settles.
///
/// Why not a regex: <c>"version"</c> appears in every dependency entry of the lock file. A pattern
/// anchored on indentation would be a rule about npm's formatting rather than about the document —
/// the day npm changes its indent width, the rule silently edits a DEPENDENCY's version instead of
/// the project's, and the build stays green.
/// </summary>
internal static class JsonValueSpan
{
    /// <summary>
    /// Finds the first string value at <paramref name="path"/> (object keys, root first). The
    /// returned span covers the characters BETWEEN the quotes, escapes included verbatim.
    /// </summary>
    public static bool TryFind(string json, string[] path, out int start, out int length)
    {
        var walker = new Walker(json, path);
        walker.ParseValue(depth: 0, onPath: true);
        start = walker.FoundStart;
        length = walker.FoundLength;
        return walker.Found;
    }

    private sealed class Walker
    {
        private readonly string _text;
        private readonly string[] _path;
        private int _pos;

        public Walker(string text, string[] path)
        {
            _text = text;
            _path = path;
        }

        public bool Found { get; private set; }

        public int FoundStart { get; private set; }

        public int FoundLength { get; private set; }

        /// <summary>
        /// Parses one value. <paramref name="depth"/> is the nesting level of THIS value (the root
        /// value is 0, a property of the root object is 1), which is also the index into the path
        /// of the key that would have to name it — so a match needs both the right depth and every
        /// ancestor key agreeing.
        /// </summary>
        public void ParseValue(int depth, bool onPath)
        {
            if (Found)
            {
                return;
            }

            SkipWhitespace();
            if (_pos >= _text.Length)
            {
                return;
            }

            switch (_text[_pos])
            {
                case '{':
                    ParseObject(depth, onPath);
                    return;

                case '[':
                    ParseArray(depth);
                    return;

                case '"':
                    var (start, length, _, terminated) = ReadString();
                    // An unterminated literal means the document is truncated. Reporting a span
                    // there would splice the new version over the rest of the file.
                    if (terminated && onPath && depth == _path.Length)
                    {
                        Found = true;
                        FoundStart = start;
                        FoundLength = length;
                    }
                    return;

                default:
                    SkipScalar();
                    return;
            }
        }

        private void ParseObject(int depth, bool onPath)
        {
            _pos++; // '{'
            while (!Found)
            {
                SkipWhitespace();
                if (_pos >= _text.Length)
                {
                    return;
                }
                if (_text[_pos] == '}')
                {
                    _pos++;
                    return;
                }
                if (_text[_pos] == ',')
                {
                    _pos++;
                    continue;
                }
                if (_text[_pos] != '"')
                {
                    return; // not an object after all; leave the rest alone
                }

                var (_, _, key, _) = ReadString();
                SkipWhitespace();
                if (_pos < _text.Length && _text[_pos] == ':')
                {
                    _pos++;
                }

                var childOnPath = onPath && depth < _path.Length && key == _path[depth];
                ParseValue(depth + 1, childOnPath);
            }
        }

        private void ParseArray(int depth)
        {
            _pos++; // '['
            while (!Found)
            {
                SkipWhitespace();
                if (_pos >= _text.Length)
                {
                    return;
                }
                if (_text[_pos] == ']')
                {
                    _pos++;
                    return;
                }
                if (_text[_pos] == ',')
                {
                    _pos++;
                    continue;
                }

                // No target path addresses an array index, so nothing inside an array is on the path.
                ParseValue(depth + 1, onPath: false);
            }
        }

        private (int Start, int Length, string Value, bool Terminated) ReadString()
        {
            _pos++; // opening quote
            var start = _pos;
            var value = new StringBuilder();
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (c == '\\' && _pos + 1 < _text.Length)
                {
                    _pos++;
                    value.Append(_text[_pos]);
                    _pos++;
                    continue;
                }
                if (c == '"')
                {
                    var length = _pos - start;
                    _pos++;
                    return (start, length, value.ToString(), true);
                }
                value.Append(c);
                _pos++;
            }

            return (start, _text.Length - start, value.ToString(), false);
        }

        private void SkipScalar()
        {
            var start = _pos;
            while (_pos < _text.Length)
            {
                var c = _text[_pos];
                if (c == ',' || c == '}' || c == ']' || char.IsWhiteSpace(c))
                {
                    break;
                }
                _pos++;
            }

            // A scalar that starts with a structural character would not advance the cursor, and the
            // caller's loop would spin forever on a document that is not the JSON we expect.
            if (_pos == start)
            {
                _pos++;
            }
        }

        private void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }
    }
}
