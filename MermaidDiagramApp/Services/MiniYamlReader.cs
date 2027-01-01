using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

/// <summary>
/// A small, safe YAML → <see cref="JsonNode"/> reader for OpenAPI documents (no YamlDotNet).
/// Supports block mappings/sequences, flow <c>{}</c>/<c>[]</c>, plain/single/double-quoted scalars
/// (with escapes), <c>|</c>/<c>&gt;</c> block scalars with <c>-</c>/<c>+</c> chomping, comments,
/// <c>---</c> (first document only) and the YAML 1.2 core schema (<c>~</c>/null/true/false/ints/floats).
/// Anchors, aliases, tags and merge keys are refused with a warning and the node is dropped.
/// Caps: 2 MB, depth 64, 200k nodes (exceeding a cap returns null with a warning). Never throws.
/// </summary>
public static class MiniYamlReader
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public const int MaxDepth = 64;
    public const int MaxNodes = 200_000;
    private const int MaxWarnings = 100;

    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private static readonly Regex IntRegex = new(@"^[-+]?[0-9]+$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex FloatRegex = new(@"^[-+]?(?:\.[0-9]+|[0-9]+(?:\.[0-9]*)?)(?:[eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex JsonNumberRegex = new(@"^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][-+]?[0-9]+)?$", RegexOptions.CultureInvariant, RegexTimeout);

    /// <summary>Parses the first YAML document in <paramref name="text"/>. Returns null for an empty document, when a cap is hit, or on a fatal error.</summary>
    public static JsonNode? Read(string text, out IReadOnlyList<string> warnings)
    {
        var list = new List<string>();
        warnings = list;
        if (string.IsNullOrEmpty(text)) return null;
        try
        {
            if (text.Length > MaxBytes || Encoding.UTF8.GetByteCount(text) > MaxBytes)
            {
                list.Add("YAML input exceeds the 2 MB cap; not parsed");
                return null;
            }

            var parser = new Parser(text, list);
            return parser.ParseDocument();
        }
        catch (YamlAbortException ex)
        {
            AddWarning(list, ex.Message);
            return null;
        }
        catch (RegexMatchTimeoutException)
        {
            AddWarning(list, "YAML scalar resolution timed out; not parsed");
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AddWarning(list, "YAML could not be parsed: " + ex.GetType().Name);
            return null;
        }
    }

    private static void AddWarning(List<string> list, string message)
    {
        if (list.Count < MaxWarnings) list.Add(message);
        else if (list.Count == MaxWarnings) list.Add("Further YAML warnings suppressed");
    }

    private sealed class YamlAbortException : Exception
    {
        public YamlAbortException(string message) : base(message) { }
    }

    // ------------------------------------------------------------------ scalar resolution

    /// <summary>YAML 1.2 core schema resolution of a plain scalar.</summary>
    internal static JsonNode? ResolvePlain(string s)
    {
        switch (s)
        {
            case "":
            case "~":
            case "null":
            case "Null":
            case "NULL":
                return null;
            case "true":
            case "True":
            case "TRUE":
                return JsonValue.Create(true);
            case "false":
            case "False":
            case "FALSE":
                return JsonValue.Create(false);
        }

        var c0 = s[0];
        if (!(char.IsAsciiDigit(c0) || c0 == '-' || c0 == '+' || c0 == '.') || s.Length > 400) return JsonValue.Create(s);

        if (s.Length > 2 && s[0] == '0' && (s[1] == 'o' || s[1] == 'x'))
        {
            try
            {
                var digits = s.Substring(2);
                if (s[1] == 'o' && IsAll(digits, ch => ch >= '0' && ch <= '7') && digits.Length <= 21)
                {
                    return JsonValue.Create((long)Convert.ToUInt64(digits, 8));
                }

                if (s[1] == 'x' && IsAll(digits, char.IsAsciiHexDigit) && digits.Length <= 15)
                {
                    return JsonValue.Create(long.Parse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture));
                }
            }
            catch (Exception ex) when (ex is FormatException or OverflowException)
            {
                return JsonValue.Create(s);
            }

            return JsonValue.Create(s);
        }

        if (JsonNumberRegex.IsMatch(s))
        {
            // Keep the original text (e.g. "1.0", big integers) via a JsonElement-backed value.
            using var doc = JsonDocument.Parse(s);
            return JsonValue.Create(doc.RootElement.Clone());
        }

        if (IntRegex.IsMatch(s))
        {
            if (long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var l)) return JsonValue.Create(l);
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var big)) return JsonValue.Create(big);
            return JsonValue.Create(s);
        }

        if (FloatRegex.IsMatch(s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsInfinity(d))
        {
            return JsonValue.Create(d);
        }

        // .inf / .nan cannot be represented in JSON; they stay strings.
        return JsonValue.Create(s);
    }

    private static bool IsAll(string s, Func<char, bool> predicate)
    {
        if (s.Length == 0) return false;
        foreach (var c in s)
        {
            if (!predicate(c)) return false;
        }

        return true;
    }

    // ------------------------------------------------------------------ parser

    private sealed class Parser
    {
        private readonly List<string> _warnings;
        private readonly string[] _lines;
        private int _end;
        private int _line;
        private int _nodes;
        private long _steps;
        private readonly long _maxSteps;
        private bool _tabWarned;
        private int _muted;

        public Parser(string text, List<string> warnings)
        {
            _warnings = warnings;
            if (text.Length > 0 && text[0] == '\uFEFF') text = text.Substring(1);
            var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
            if (normalized.EndsWith('\n')) normalized = normalized.Substring(0, normalized.Length - 1);
            _lines = normalized.Split('\n');
            _end = _lines.Length;
            _maxSteps = ((long)_lines.Length + text.Length) * 16L + 10_000;
        }

        private void Warn(string message)
        {
            if (_muted == 0) AddWarning(_warnings, message);
        }

        private void WarnAt(int line, string message) =>
            Warn("Line " + (line + 1).ToString(CultureInfo.InvariantCulture) + ": " + message);

        private void Step()
        {
            if (++_steps > _maxSteps) throw new YamlAbortException("YAML parser made no progress; aborted");
        }

        private void CountNode()
        {
            if (++_nodes > MaxNodes) throw new YamlAbortException("YAML exceeds the 200000 node cap; not parsed");
        }

        private static void CheckDepth(int depth)
        {
            if (depth > MaxDepth) throw new YamlAbortException("YAML exceeds the nesting depth cap of 64; not parsed");
        }

        // ---------------------------------------------------------- document

        public JsonNode? ParseDocument()
        {
            var start = 0;
            while (start < _end)
            {
                var l = _lines[start];
                if (IsBlankOrCommentText(l) || l.StartsWith('%')) { start++; continue; }
                break;
            }

            if (start < _end && IsDocMarker(_lines[start], "---"))
            {
                _lines[start] = "   " + _lines[start].Substring(3);
            }

            // First document only: stop at the next "---" / "...".
            for (var i = start; i < _end; i++)
            {
                if (i == start && IsBlankOrCommentText(_lines[i])) continue;
                if (IsDocMarker(_lines[i], "---"))
                {
                    if (HasContentAfter(i + 1)) Warn("Only the first YAML document is read");
                    _end = i;
                    break;
                }

                if (IsDocMarker(_lines[i], "..."))
                {
                    _end = i;
                    break;
                }
            }

            _line = start;
            SkipBlank();
            if (_line >= _end) return null;
            var ind = Indent(_line);
            var root = ParseNodeAt(ind, -1, 1, true, out var dropped);
            SkipBlank();
            if (_line < _end) WarnAt(_line, "unexpected content after the document root; ignored");
            return dropped ? null : root;
        }

        private bool HasContentAfter(int from)
        {
            for (var i = from; i < _lines.Length; i++)
            {
                if (!IsBlankOrCommentText(_lines[i]) && !IsDocMarker(_lines[i], "---") && !IsDocMarker(_lines[i], "...")) return true;
            }

            return false;
        }

        private static bool IsDocMarker(string line, string marker) =>
            line.StartsWith(marker, StringComparison.Ordinal) && (line.Length == 3 || line[3] == ' ' || line[3] == '\t');

        // ---------------------------------------------------------- line helpers

        private static bool IsBlankOrCommentText(string l)
        {
            foreach (var c in l)
            {
                if (c == ' ' || c == '\t') continue;
                return c == '#';
            }

            return true;
        }

        private static bool IsBlankText(string l)
        {
            foreach (var c in l)
            {
                if (c != ' ' && c != '\t') return false;
            }

            return true;
        }

        private int Indent(int li)
        {
            var l = _lines[li];
            var i = 0;
            while (i < l.Length && (l[i] == ' ' || l[i] == '\t'))
            {
                if (l[i] == '\t' && !_tabWarned)
                {
                    _tabWarned = true;
                    WarnAt(li, "tab characters in indentation are not allowed; treated as spaces");
                }

                i++;
            }

            return i;
        }

        private void SkipBlank()
        {
            while (_line < _end && IsBlankOrCommentText(_lines[_line])) _line++;
        }

        /// <summary>Skips the current line and every following line that is blank or indented deeper than <paramref name="indent"/>.</summary>
        private void SkipLineAndChildren(int indent)
        {
            _line++;
            while (_line < _end && (IsBlankOrCommentText(_lines[_line]) || Indent(_line) > indent)) _line++;
        }

        private static bool IsSeqStart(string line, int col) =>
            col < line.Length && line[col] == '-' && (col + 1 == line.Length || line[col + 1] == ' ' || line[col + 1] == '\t');

        /// <summary>Index of the mapping ':' of a plain key starting at <paramref name="col"/>, or -1.</summary>
        private static int FindPlainKeyColon(string line, int col)
        {
            for (var i = col; i < line.Length; i++)
            {
                var c = line[i];
                if (c == '#' && i > col && (line[i - 1] == ' ' || line[i - 1] == '\t')) return -1;
                if (c == ':' && (i + 1 == line.Length || line[i + 1] == ' ' || line[i + 1] == '\t')) return i;
            }

            return -1;
        }

        /// <summary>Recognises <c>key:</c> at <paramref name="col"/> (plain or single-line quoted key).</summary>
        private bool TryParseKey(int li, int col, out string key, out int afterColon)
        {
            key = string.Empty;
            afterColon = -1;
            var line = _lines[li];
            if (col >= line.Length) return false;
            var c = line[col];
            if (c == '"' || c == '\'')
            {
                var l2 = li;
                var c2 = col;
                _muted++;
                string k;
                try
                {
                    k = c == '"' ? ReadDoubleQuoted(ref l2, ref c2, true) : ReadSingleQuoted(ref l2, ref c2, true);
                }
                finally
                {
                    _muted--;
                }

                if (l2 != li || c2 > line.Length) return false;
                while (c2 < line.Length && (line[c2] == ' ' || line[c2] == '\t')) c2++;
                if (c2 < line.Length && line[c2] == ':' && (c2 + 1 == line.Length || line[c2 + 1] == ' ' || line[c2 + 1] == '\t'))
                {
                    key = k;
                    afterColon = c2 + 1;
                    return true;
                }

                return false;
            }

            if (c == '[' || c == '{' || c == '#' || c == '|' || c == '>' || c == '*' || c == '&' || c == '!') return false;
            if (IsSeqStart(line, col)) return false;
            var colon = FindPlainKeyColon(line, col);
            if (colon < 0) return false;
            key = line.Substring(col, colon - col).TrimEnd(' ', '\t');
            afterColon = colon + 1;
            return true;
        }

        // ---------------------------------------------------------- block nodes

        /// <summary>Parses a value that starts on the next content line, which must be indented deeper than <paramref name="parentIndent"/>.</summary>
        private JsonNode? ParseBlockNode(int parentIndent, int depth, out bool dropped)
        {
            dropped = false;
            SkipBlank();
            if (_line >= _end) return null;
            var ind = Indent(_line);
            if (ind <= parentIndent) return null;
            return ParseNodeAt(ind, parentIndent, depth, true, out dropped);
        }

        /// <summary>Parses the node starting at column <paramref name="col"/> of the current line.</summary>
        private JsonNode? ParseNodeAt(int col, int parentIndent, int depth, bool allowCollections, out bool dropped)
        {
            Step();
            CheckDepth(depth);
            dropped = false;
            var line = _lines[_line];
            if (col >= line.Length)
            {
                _line++;
                return null;
            }

            var c = line[col];
            switch (c)
            {
                case '&':
                case '!':
                {
                    var end = col;
                    while (end < line.Length && line[end] != ' ' && line[end] != '\t') end++;
                    WarnAt(_line, (c == '&' ? "anchors (&) are not supported" : "tags (!) are not supported") + "; node dropped");
                    dropped = true;
                    var next = end;
                    while (next < line.Length && (line[next] == ' ' || line[next] == '\t')) next++;
                    if (next >= line.Length || line[next] == '#')
                    {
                        _line++;
                        SkipBlank();
                        if (_line < _end && Indent(_line) == parentIndent && parentIndent >= 0 && IsSeqStart(_lines[_line], parentIndent) && !allowCollections)
                        {
                            ParseBlockSeq(parentIndent, depth + 1);
                        }
                        else
                        {
                            ParseBlockNode(parentIndent, depth + 1, out _);
                        }
                    }
                    else
                    {
                        _lines[_line] = line.Substring(0, col) + new string(' ', next - col) + line.Substring(next);
                        ParseNodeAt(next, parentIndent, depth + 1, allowCollections, out _);
                    }

                    return null;
                }

                case '*':
                    WarnAt(_line, "aliases (*) are not supported; node dropped");
                    dropped = true;
                    _line++;
                    return null;

                case '[':
                case '{':
                    return ParseFlowInBlock(col, depth);

                case '"':
                case '\'':
                    if (allowCollections && TryParseKey(_line, col, out _, out _)) return ParseBlockMapping(col, depth);
                    return ParseQuotedInBlock(col, c);

                case '|':
                case '>':
                    return ParseBlockScalar(col, parentIndent);

                case '?':
                    if (col + 1 == line.Length || line[col + 1] == ' ' || line[col + 1] == '\t')
                    {
                        WarnAt(_line, "explicit keys (?) are not supported; node dropped");
                        dropped = true;
                        SkipLineAndChildren(col);
                        return null;
                    }

                    break;

                case '-':
                    if (allowCollections && IsSeqStart(line, col)) return ParseBlockSeq(col, depth);
                    break;
            }

            if (allowCollections && TryParseKey(_line, col, out _, out _)) return ParseBlockMapping(col, depth);
            return ParsePlainInBlock(col, parentIndent);
        }

        private JsonObject ParseBlockMapping(int n, int depth)
        {
            CheckDepth(depth);
            CountNode();
            var obj = new JsonObject();
            while (true)
            {
                Step();
                SkipBlank();
                if (_line >= _end) break;
                var ind = Indent(_line);
                if (ind < n) break;
                var line = _lines[_line];
                if (ind > n)
                {
                    WarnAt(_line, "unexpected indentation; line ignored");
                    SkipLineAndChildren(ind);
                    continue;
                }

                if (IsSeqStart(line, n))
                {
                    WarnAt(_line, "unexpected sequence item inside a mapping; ignored");
                    SkipLineAndChildren(n);
                    continue;
                }

                if (!TryParseKey(_line, n, out var key, out var after))
                {
                    if (line[n] == '?')
                    {
                        WarnAt(_line, "explicit keys (?) are not supported; node dropped");
                    }
                    else
                    {
                        WarnAt(_line, "expected 'key: value'; line ignored");
                    }

                    SkipLineAndChildren(n);
                    continue;
                }

                var isMerge = key == "<<" && line[n] != '"' && line[n] != '\'';
                if (isMerge) WarnAt(_line, "merge keys (<<) are not supported; node dropped");
                var keyLine = _line;

                var j = after;
                while (j < line.Length && (line[j] == ' ' || line[j] == '\t')) j++;
                JsonNode? value;
                bool dropped;
                if (j >= line.Length || line[j] == '#')
                {
                    _line++;
                    SkipBlank();
                    if (_line < _end && Indent(_line) == n && IsSeqStart(_lines[_line], n))
                    {
                        value = ParseBlockSeq(n, depth + 1);
                        dropped = false;
                    }
                    else
                    {
                        value = ParseBlockNode(n, depth + 1, out dropped);
                    }
                }
                else
                {
                    value = ParseNodeAt(j, n, depth + 1, false, out dropped);
                }

                if (isMerge || dropped) continue;
                if (obj.ContainsKey(key))
                {
                    WarnAt(keyLine, "duplicate key '" + Shorten(key) + "'; last value wins");
                    obj.Remove(key);
                }

                obj[key] = value;
            }

            return obj;
        }

        private JsonArray ParseBlockSeq(int n, int depth)
        {
            CheckDepth(depth);
            CountNode();
            var arr = new JsonArray();
            while (true)
            {
                Step();
                SkipBlank();
                if (_line >= _end) break;
                var ind = Indent(_line);
                if (ind < n) break;
                var line = _lines[_line];
                if (ind > n)
                {
                    WarnAt(_line, "unexpected indentation; line ignored");
                    SkipLineAndChildren(ind);
                    continue;
                }

                if (!IsSeqStart(line, n)) break;
                var j = n + 1;
                while (j < line.Length && (line[j] == ' ' || line[j] == '\t')) j++;
                JsonNode? item;
                bool dropped;
                if (j >= line.Length || line[j] == '#')
                {
                    _line++;
                    item = ParseBlockNode(n, depth + 1, out dropped);
                }
                else
                {
                    _lines[_line] = line.Substring(0, n) + " " + line.Substring(n + 1);
                    item = ParseNodeAt(j, n, depth + 1, true, out dropped);
                }

                if (!dropped) arr.Add(item);
            }

            return arr;
        }

        private JsonNode? ParsePlainInBlock(int col, int parentIndent)
        {
            var text = CutComment(_lines[_line], col).Trim(' ', '\t');
            _line++;
            while (_line < _end)
            {
                Step();
                var k = _line;
                var blanks = 0;
                while (k < _end && IsBlankText(_lines[k])) { blanks++; k++; }
                if (k >= _end) break;
                var next = _lines[k];
                if (IsBlankOrCommentText(next)) break;
                var ind = Indent(k);
                if (ind <= parentIndent) break;
                if (IsSeqStart(next, ind) || TryParseKey(k, ind, out _, out _)) break;
                var cont = CutComment(next, ind).Trim(' ', '\t');
                text += blanks == 0 ? " " + cont : new string('\n', blanks) + cont;
                _line = k + 1;
                if (CutComment(next, ind).Length < next.Length - ind) break;
            }

            CountNode();
            return ResolvePlain(text);
        }

        /// <summary>Text from <paramref name="col"/> up to a comment (<c>#</c> preceded by whitespace).</summary>
        private static string CutComment(string line, int col)
        {
            for (var i = col; i < line.Length; i++)
            {
                if (line[i] == '#' && (i == col || line[i - 1] == ' ' || line[i - 1] == '\t')) return line.Substring(col, i - col);
            }

            return col <= line.Length ? line.Substring(col) : string.Empty;
        }

        private void CheckRestOfLine(int li, int col)
        {
            if (li >= _end) return;
            var line = _lines[li];
            var i = col;
            while (i < line.Length && (line[i] == ' ' || line[i] == '\t')) i++;
            if (i < line.Length && line[i] != '#') WarnAt(li, "unexpected text after a value; ignored");
        }

        private JsonNode? ParseQuotedInBlock(int col, char quote)
        {
            var li = _line;
            var c = col;
            var s = quote == '"' ? ReadDoubleQuoted(ref li, ref c) : ReadSingleQuoted(ref li, ref c);
            CheckRestOfLine(li, c);
            _line = System.Math.Min(li + 1, _end);
            CountNode();
            return JsonValue.Create(s);
        }

        private JsonNode? ParseBlockScalar(int col, int parentIndent)
        {
            var line = _lines[_line];
            var folded = line[col] == '>';
            var chomp = ' ';
            var explicitIndent = 0;
            var i = col + 1;
            for (var k = 0; k < 2 && i < line.Length; k++, i++)
            {
                var ch = line[i];
                if ((ch == '-' || ch == '+') && chomp == ' ') chomp = ch;
                else if (ch >= '1' && ch <= '9' && explicitIndent == 0) explicitIndent = ch - '0';
                else break;
            }

            CheckRestOfLine(_line, i);
            _line++;

            int contentIndent;
            if (explicitIndent > 0)
            {
                contentIndent = System.Math.Max(parentIndent, 0) + explicitIndent;
            }
            else
            {
                contentIndent = -1;
                for (var k = _line; k < _end; k++)
                {
                    if (IsBlankText(_lines[k])) continue;
                    var ind = Indent(k);
                    if (ind > parentIndent) contentIndent = ind;
                    break;
                }
            }

            var content = new List<string>();
            if (contentIndent >= 0)
            {
                while (_line < _end)
                {
                    Step();
                    var l = _lines[_line];
                    if (IsBlankText(l))
                    {
                        content.Add(l.Length > contentIndent ? l.Substring(contentIndent) : string.Empty);
                    }
                    else if (Indent(_line) >= contentIndent)
                    {
                        content.Add(l.Substring(contentIndent));
                    }
                    else
                    {
                        break;
                    }

                    _line++;
                }
            }

            // Separate trailing blank lines (for chomping).
            var last = content.Count - 1;
            while (last >= 0 && IsBlankText(content[last])) last--;
            var trailing = content.Count - 1 - last;
            var body = content.GetRange(0, last + 1);

            string text;
            if (!folded)
            {
                text = string.Join("\n", body);
            }
            else
            {
                var sb = new StringBuilder();
                var first = true;
                var prevNormal = false;
                var pendingEmpty = 0;
                foreach (var l in body)
                {
                    if (IsBlankText(l))
                    {
                        pendingEmpty++;
                        continue;
                    }

                    var moreIndented = l.Length > 0 && (l[0] == ' ' || l[0] == '\t');
                    if (first) sb.Append('\n', pendingEmpty);
                    else if (prevNormal && !moreIndented) sb.Append(pendingEmpty == 0 ? " " : new string('\n', pendingEmpty));
                    else sb.Append('\n', pendingEmpty + 1);
                    sb.Append(l);
                    pendingEmpty = 0;
                    first = false;
                    prevNormal = !moreIndented;
                }

                text = sb.ToString();
            }

            if (body.Count > 0)
            {
                if (chomp == ' ') text += "\n";
                else if (chomp == '+') text += new string('\n', trailing + 1);
            }
            else if (chomp == '+')
            {
                text = new string('\n', trailing);
            }

            CountNode();
            return JsonValue.Create(text);
        }

        // ---------------------------------------------------------- quoted scalars (may span lines)

        private string ReadDoubleQuoted(ref int li, ref int col, bool singleLine = false)
        {
            var sb = new StringBuilder();
            col++;
            var trailWs = 0;
            var escapedBreak = false;
            while (true)
            {
                Step();
                if (li >= _end)
                {
                    WarnAt(System.Math.Max(0, _end - 1), "unterminated double-quoted string");
                    return sb.ToString();
                }

                var line = _lines[li];
                if (col >= line.Length && singleLine) return sb.ToString();
                if (col >= line.Length)
                {
                    if (!escapedBreak) sb.Length -= trailWs;
                    trailWs = 0;
                    li++;
                    var empties = 0;
                    while (li < _end && IsBlankText(_lines[li])) { empties++; li++; }
                    col = 0;
                    if (li < _end)
                    {
                        var nl = _lines[li];
                        while (col < nl.Length && (nl[col] == ' ' || nl[col] == '\t')) col++;
                    }

                    if (escapedBreak) sb.Append('\n', empties);
                    else sb.Append(empties == 0 ? " " : new string('\n', empties));
                    escapedBreak = false;
                    continue;
                }

                var ch = line[col];
                if (ch == '"')
                {
                    col++;
                    return sb.ToString();
                }

                if (ch != '\\')
                {
                    sb.Append(ch);
                    trailWs = ch == ' ' || ch == '\t' ? trailWs + 1 : 0;
                    col++;
                    continue;
                }

                trailWs = 0;
                if (col + 1 >= line.Length)
                {
                    escapedBreak = true;
                    col++;
                    continue;
                }

                var e = line[col + 1];
                col += 2;
                switch (e)
                {
                    case '0': sb.Append('\0'); break;
                    case 'a': sb.Append('\a'); break;
                    case 'b': sb.Append('\b'); break;
                    case 't':
                    case '\t': sb.Append('\t'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'v': sb.Append('\v'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'r': sb.Append('\r'); break;
                    case 'e': sb.Append('\u001B'); break;
                    case ' ': sb.Append(' '); break;
                    case '"': sb.Append('"'); break;
                    case '/': sb.Append('/'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'N': sb.Append('\u0085'); break;
                    case '_': sb.Append('\u00A0'); break;
                    case 'L': sb.Append('\u2028'); break;
                    case 'P': sb.Append('\u2029'); break;
                    case 'x': AppendHexEscape(sb, line, ref col, 2, li); break;
                    case 'u': AppendHexEscape(sb, line, ref col, 4, li); break;
                    case 'U': AppendHexEscape(sb, line, ref col, 8, li); break;
                    default:
                        WarnAt(li, "unknown escape '\\" + e + "' kept literally");
                        sb.Append('\\').Append(e);
                        break;
                }
            }
        }

        private void AppendHexEscape(StringBuilder sb, string line, ref int col, int digits, int li)
        {
            if (col + digits > line.Length
                || !int.TryParse(line.AsSpan(col, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var cp)
                || cp < 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF && digits != 4))
            {
                WarnAt(li, "invalid hex escape kept literally");
                sb.Append('\\').Append(digits == 2 ? 'x' : digits == 4 ? 'u' : 'U');
                return;
            }

            if (cp <= 0xFFFF) sb.Append((char)cp);
            else sb.Append(char.ConvertFromUtf32(cp));
            col += digits;
        }

        private string ReadSingleQuoted(ref int li, ref int col, bool singleLine = false)
        {
            var sb = new StringBuilder();
            col++;
            var trailWs = 0;
            while (true)
            {
                Step();
                if (li >= _end)
                {
                    WarnAt(System.Math.Max(0, _end - 1), "unterminated single-quoted string");
                    return sb.ToString();
                }

                var line = _lines[li];
                if (col >= line.Length && singleLine) return sb.ToString();
                if (col >= line.Length)
                {
                    sb.Length -= trailWs;
                    trailWs = 0;
                    li++;
                    var empties = 0;
                    while (li < _end && IsBlankText(_lines[li])) { empties++; li++; }
                    col = 0;
                    if (li < _end)
                    {
                        var nl = _lines[li];
                        while (col < nl.Length && (nl[col] == ' ' || nl[col] == '\t')) col++;
                    }

                    sb.Append(empties == 0 ? " " : new string('\n', empties));
                    continue;
                }

                var ch = line[col];
                if (ch == '\'')
                {
                    if (col + 1 < line.Length && line[col + 1] == '\'')
                    {
                        sb.Append('\'');
                        trailWs = 0;
                        col += 2;
                        continue;
                    }

                    col++;
                    return sb.ToString();
                }

                sb.Append(ch);
                trailWs = ch == ' ' || ch == '\t' ? trailWs + 1 : 0;
                col++;
            }
        }

        // ---------------------------------------------------------- flow collections

        private JsonNode? ParseFlowInBlock(int col, int depth)
        {
            var li = _line;
            var c = col;
            var node = ParseFlowNode(ref li, ref c, depth, out var dropped);
            CheckRestOfLine(li, c);
            _line = System.Math.Min(li + 1, _end);
            return dropped ? null : node;
        }

        private char Peek(int li, int col)
        {
            if (li >= _end) return '\0';
            var line = _lines[li];
            return col < line.Length ? line[col] : '\n';
        }

        private void SkipFlowWs(ref int li, ref int col)
        {
            while (li < _end)
            {
                Step();
                var line = _lines[li];
                if (col >= line.Length) { li++; col = 0; continue; }
                var ch = line[col];
                if (ch == ' ' || ch == '\t') { col++; continue; }
                if (ch == '#' && (col == 0 || line[col - 1] == ' ' || line[col - 1] == '\t')) { li++; col = 0; continue; }
                return;
            }
        }

        private JsonNode? ParseFlowNode(ref int li, ref int col, int depth, out bool dropped)
        {
            Step();
            CheckDepth(depth);
            dropped = false;
            SkipFlowWs(ref li, ref col);
            var ch = Peek(li, col);
            switch (ch)
            {
                case '\0':
                    return null;
                case '[':
                    return ParseFlowSeq(ref li, ref col, depth);
                case '{':
                    return ParseFlowMap(ref li, ref col, depth);
                case '"':
                    CountNode();
                    return JsonValue.Create(ReadDoubleQuoted(ref li, ref col));
                case '\'':
                    CountNode();
                    return JsonValue.Create(ReadSingleQuoted(ref li, ref col));
                case '&':
                case '!':
                case '*':
                {
                    WarnAt(li, ch switch
                    {
                        '&' => "anchors (&) are not supported; node dropped",
                        '!' => "tags (!) are not supported; node dropped",
                        _ => "aliases (*) are not supported; node dropped",
                    });
                    dropped = true;
                    var line = _lines[li];
                    while (col < line.Length && line[col] != ' ' && line[col] != '\t' && line[col] != ',' && line[col] != ']' && line[col] != '}') col++;
                    if (ch != '*')
                    {
                        SkipFlowWs(ref li, ref col);
                        var next = Peek(li, col);
                        if (next != ',' && next != ']' && next != '}' && next != '\0') ParseFlowNode(ref li, ref col, depth + 1, out _);
                    }

                    return null;
                }

                default:
                {
                    var s = ReadFlowPlain(ref li, ref col);
                    CountNode();
                    return ResolvePlain(s);
                }
            }
        }

        private string ReadFlowPlain(ref int li, ref int col)
        {
            var sb = new StringBuilder();
            while (li < _end)
            {
                Step();
                var line = _lines[li];
                if (col >= line.Length)
                {
                    // Multi-line plain scalar inside a flow collection: fold the break to a space.
                    var l2 = li + 1;
                    var c2 = 0;
                    SkipFlowWs(ref l2, ref c2);
                    var next = Peek(l2, c2);
                    if (next == '\0' || next == ',' || next == ']' || next == '}' || next == ':' || next == '[' || next == '{') { li = l2; col = c2; break; }
                    sb.Append(' ');
                    li = l2;
                    col = c2;
                    continue;
                }

                var ch = line[col];
                if (ch == ',' || ch == '[' || ch == ']' || ch == '{' || ch == '}') break;
                if (ch == ':' && (col + 1 >= line.Length || line[col + 1] is ' ' or '\t' or ',' or ']' or '}' or '[' or '{')) break;
                if (ch == '#' && col > 0 && (line[col - 1] == ' ' || line[col - 1] == '\t')) { li++; col = 0; break; }
                sb.Append(ch);
                col++;
            }

            return sb.ToString().Trim(' ', '\t');
        }

        private JsonArray ParseFlowSeq(ref int li, ref int col, int depth)
        {
            CountNode();
            var arr = new JsonArray();
            var startLine = li;
            col++;
            while (true)
            {
                Step();
                SkipFlowWs(ref li, ref col);
                var ch = Peek(li, col);
                if (ch == '\0') { WarnAt(startLine, "unterminated flow sequence"); return arr; }
                if (ch == ']') { col++; return arr; }
                if (ch == ',') { col++; continue; }
                if (ch == '}') { WarnAt(li, "unexpected '}' in a flow sequence; ignored"); col++; continue; }
                var item = ParseFlowNode(ref li, ref col, depth + 1, out var dropped);
                SkipFlowWs(ref li, ref col);
                if (Peek(li, col) == ':')
                {
                    // Single-pair mapping inside a flow sequence: [a: b]
                    col++;
                    SkipFlowWs(ref li, ref col);
                    var n = Peek(li, col);
                    JsonNode? value = null;
                    var valueDropped = false;
                    if (n != ',' && n != ']' && n != '\0') value = ParseFlowNode(ref li, ref col, depth + 2, out valueDropped);
                    if (!dropped && !valueDropped)
                    {
                        CountNode();
                        arr.Add(new JsonObject { [KeyText(item)] = value });
                    }
                }
                else if (!dropped)
                {
                    arr.Add(item);
                }

                SkipFlowWs(ref li, ref col);
                var after = Peek(li, col);
                if (after == ',') col++;
                else if (after != ']' && after != '\0') { WarnAt(li, "expected ',' or ']' in a flow sequence"); col++; }
            }
        }

        private JsonObject ParseFlowMap(ref int li, ref int col, int depth)
        {
            CountNode();
            var obj = new JsonObject();
            var startLine = li;
            col++;
            while (true)
            {
                Step();
                SkipFlowWs(ref li, ref col);
                var ch = Peek(li, col);
                if (ch == '\0') { WarnAt(startLine, "unterminated flow mapping"); return obj; }
                if (ch == '}') { col++; return obj; }
                if (ch == ',') { col++; continue; }
                if (ch == ']') { WarnAt(li, "unexpected ']' in a flow mapping; ignored"); col++; continue; }
                var keyLine = li;
                var isMerge = false;
                string key;
                var keyDropped = false;
                if (ch == '[' || ch == '{')
                {
                    WarnAt(li, "complex keys are not supported; node dropped");
                    ParseFlowNode(ref li, ref col, depth + 1, out _);
                    key = string.Empty;
                    keyDropped = true;
                }
                else
                {
                    var keyNode = ParseFlowNode(ref li, ref col, depth + 1, out keyDropped);
                    key = KeyText(keyNode);
                    isMerge = key == "<<" && ch != '"' && ch != '\'';
                }

                SkipFlowWs(ref li, ref col);
                JsonNode? value = null;
                var valueDropped = false;
                if (Peek(li, col) == ':')
                {
                    col++;
                    SkipFlowWs(ref li, ref col);
                    var n = Peek(li, col);
                    if (n != ',' && n != '}' && n != '\0') value = ParseFlowNode(ref li, ref col, depth + 1, out valueDropped);
                }

                if (isMerge) WarnAt(keyLine, "merge keys (<<) are not supported; node dropped");
                if (!keyDropped && !valueDropped && !isMerge)
                {
                    if (obj.ContainsKey(key))
                    {
                        WarnAt(keyLine, "duplicate key '" + Shorten(key) + "'; last value wins");
                        obj.Remove(key);
                    }

                    obj[key] = value;
                }

                SkipFlowWs(ref li, ref col);
                var after = Peek(li, col);
                if (after == ',') col++;
                else if (after != '}' && after != '\0') { WarnAt(li, "expected ',' or '}' in a flow mapping"); col++; }
            }
        }

        private static string KeyText(JsonNode? node)
        {
            if (node is null) return string.Empty;
            if (node is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            return node.ToJsonString();
        }

        private static string Shorten(string s) => s.Length <= 40 ? s : s.Substring(0, 40) + "...";
    }
}
