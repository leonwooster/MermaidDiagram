using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MermaidDiagramApp.Models;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// PlantUML → Mermaid (spec §7.4 mapping table): sequence, class, activity (new syntax), use case / component,
    /// state and ER (IE notation). The preprocessor, styling and sprites are refused or dropped with warnings (C21).
    /// Pure and deterministic: no file system, no network, no clock; ordinal comparisons, invariant culture.
    /// Never throws for any input; failures are results.
    /// </summary>
    internal static class PlantUmlToMermaidConverter
    {
        public const string EmptyMessage = "There is no PlantUML diagram to import.";
        public const string NotRecognizedMessage = "This text isn't a PlantUML diagram this app can convert (sequence, class, activity, use case, component, state or ER).";
        public const string NoPageMessage = "There is no PlantUML diagram with that page number.";
        public const string FailedMessage = "The PlantUML diagram couldn't be converted.";
        public const string NothingConvertedMessage = "Nothing in this PlantUML diagram could be converted.";

        private const string Indent = "    ";

        /// <summary>Converts page <see cref="PlantUmlImportOptions.PageIndex"/> (or all pages) of <paramref name="text"/>.</summary>
        public static PlantUmlImportResult Convert(string? text, PlantUmlImportOptions? options = null)
        {
            options ??= new PlantUmlImportOptions();
            var warnings = new List<PlantUmlWarning>();
            try
            {
                if (string.IsNullOrWhiteSpace(text)) return PlantUmlImportResult.Fail(EmptyMessage);
                if (text.Length > PlantUmlLexer.MaxInputChars) return PlantUmlImportResult.Fail(PlantUmlLexer.TooLargeMessage);

                var blocks = PlantUmlLexer.SplitBlocks(text, warnings);
                if (blocks.Count == 0) return PlantUmlImportResult.Fail(EmptyMessage, Cap(warnings));
                var names = blocks.Select(b => b.Name).ToList();

                if (options.AllPages)
                {
                    var sb = new StringBuilder();
                    var converted = 0;
                    var firstKind = PlantUmlDiagramKind.Unknown;
                    foreach (var block in blocks)
                    {
                        var pageWarnings = new List<PlantUmlWarning>();
                        var mermaid = ConvertPage(block, pageWarnings, out var kind, out var error);
                        warnings.AddRange(pageWarnings);
                        if (sb.Length > 0) sb.Append('\n');
                        sb.Append("## ").Append(block.Name.Replace('\n', ' ')).Append("\n\n");
                        if (mermaid == null)
                        {
                            sb.Append("> This page couldn't be converted: ").Append(error ?? FailedMessage).Append('\n');
                            warnings.Add(new PlantUmlWarning(PlantUmlWarningCodes.Dropped, block.StartLine, $"'{block.Name}': {error ?? FailedMessage}"));
                            continue;
                        }
                        if (converted == 0) firstKind = kind;
                        converted++;
                        sb.Append("```mermaid\n").Append(mermaid).Append("```\n");
                    }
                    if (converted == 0) return PlantUmlImportResult.Fail(NothingConvertedMessage, Cap(warnings));
                    return new PlantUmlImportResult
                    {
                        Success = true, Mermaid = sb.ToString(), Kind = firstKind, PageCount = blocks.Count, PageIndex = 0,
                        PageNames = names, Warnings = Cap(warnings)
                    };
                }

                if (options.PageIndex < 0 || options.PageIndex >= blocks.Count) return PlantUmlImportResult.Fail(NoPageMessage, Cap(warnings));
                var page = blocks[options.PageIndex];
                var result = ConvertPage(page, warnings, out var pageKind, out var pageError);
                if (result == null) return PlantUmlImportResult.Fail(pageError ?? FailedMessage, Cap(warnings));
                return new PlantUmlImportResult
                {
                    Success = true, Mermaid = result, Kind = pageKind, PageCount = blocks.Count, PageIndex = options.PageIndex,
                    PageNames = names, Warnings = Cap(warnings)
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                return PlantUmlImportResult.Fail(FailedMessage, Cap(warnings));
            }
        }

        /// <summary>Converts one page; null (with <paramref name="error"/>) when it can't be converted. Mermaid ends with a newline.</summary>
        internal static string? ConvertPage(PlantUmlBlock block, List<PlantUmlWarning> warnings, out PlantUmlDiagramKind kind, out string? error)
        {
            kind = PlantUmlDiagramKind.Unknown;
            error = null;
            if (block.StartTag.Length > 0 && block.StartTag != "uml")
            {
                error = $"@start{block.StartTag} diagrams have no Mermaid equivalent.";
                return null;
            }
            if (block.StartTag.Length == 0 && PlantUmlDetector.StartsLikeMermaid(block))
            {
                error = NotRecognizedMessage;
                return null;
            }
            var lines = PlantUmlLexer.Tokenize(block, warnings);
            if (lines.Count > PlantUmlLexer.MaxStatements)
            {
                error = PlantUmlLexer.TooManyStatementsMessage;
                return null;
            }
            kind = PlantUmlDetector.DetectKind(lines);
            var ctx = new Ctx(warnings);
            List<string>? output = kind switch
            {
                PlantUmlDiagramKind.Sequence => new SequenceConverter(ctx).Convert(lines),
                PlantUmlDiagramKind.Class => new ClassConverter(ctx).Convert(lines),
                PlantUmlDiagramKind.Activity => new ActivityConverter(ctx).Convert(lines),
                PlantUmlDiagramKind.UseCase or PlantUmlDiagramKind.Component => new UseCaseConverter(ctx).Convert(lines),
                PlantUmlDiagramKind.State => new StateConverter(ctx).Convert(lines),
                PlantUmlDiagramKind.Er => new ErConverter(ctx).Convert(lines),
                _ => null
            };
            if (output == null)
            {
                error = kind == PlantUmlDiagramKind.Unknown ? NotRecognizedMessage : NothingConvertedMessage;
                return null;
            }
            return string.Join("\n", output) + "\n";
        }

        private static IReadOnlyList<PlantUmlWarning> Cap(List<PlantUmlWarning> warnings)
        {
            if (warnings.Count <= PlantUmlLexer.MaxWarnings) return warnings.ToList();
            var kept = warnings.Take(PlantUmlLexer.MaxWarnings).ToList();
            kept.Add(new PlantUmlWarning(PlantUmlWarningCodes.Cap, 0,
                $"{(warnings.Count - PlantUmlLexer.MaxWarnings).ToString(CultureInfo.InvariantCulture)} more warnings were not shown."));
            return kept;
        }

        #region Shared

        private sealed class Ctx
        {
            public Ctx(List<PlantUmlWarning> warnings) => Warnings = warnings;

            public List<PlantUmlWarning> Warnings { get; }

            public void Warn(string code, int line, string message) =>
                Warnings.Add(new PlantUmlWarning(code, line, $"Line {line.ToString(CultureInfo.InvariantCulture)}: {message}"));

            public void Timeout(int line) => Warn(PlantUmlWarningCodes.Timeout, line, "the line is too complex and was skipped.");

            public void Unrecognized(PlantUmlLine line) =>
                Warn(PlantUmlWarningCodes.Unrecognized, line.Number, "'" + PlantUmlLexer.Shorten(line.Text) + "' wasn't understood and was skipped.");
        }

        /// <summary>PlantUML name → Mermaid id (kept when it is a simple id, otherwise <c>prefix</c>N). Deterministic.</summary>
        private sealed class IdMap
        {
            private readonly Dictionary<string, string> _byName = new(StringComparer.Ordinal);
            private readonly HashSet<string> _used = new(StringComparer.Ordinal);
            private readonly string _prefix;
            private int _counter;

            public IdMap(string prefix) => _prefix = prefix;

            public bool TryGet(string name, out string id) => _byName.TryGetValue(name, out id!);

            public string Get(string name) => Get(name, out _);

            public string Get(string name, out bool created)
            {
                created = false;
                if (_byName.TryGetValue(name, out var id)) return id;
                created = true;
                id = PlantUmlLexer.IsSimpleId(name) && !_used.Contains(name) ? name : Next();
                _byName[name] = id;
                _used.Add(id);
                return id;
            }

            /// <summary>Registers <paramref name="alias"/> as another name of <paramref name="id"/>.</summary>
            public void Alias(string alias, string id)
            {
                if (!_byName.ContainsKey(alias)) _byName[alias] = id;
                _used.Add(id);
            }

            /// <summary>Reserves a specific id (alias declarations): returns it when simple and free, else a generated one.</summary>
            public string Declare(string code)
            {
                if (_byName.TryGetValue(code, out var existing)) return existing;
                return Get(code);
            }

            public void Reserve(string id) => _used.Add(id);

            private string Next()
            {
                string id;
                do
                {
                    id = _prefix + (++_counter).ToString(CultureInfo.InvariantCulture);
                } while (_used.Contains(id));
                return id;
            }
        }

        private static readonly Regex ColorTail = PlantUmlLexer.Create(@"\s*#{1,2}(?:\[[^\]]*\])?[A-Za-z0-9]+(?:[/\\-][A-Za-z0-9]+)?(?:;\S*)?");
        private static readonly Regex StereoTail = PlantUmlLexer.Create(@"<<(?<st>[^>]*)>>");
        private static readonly Regex TitleLine = PlantUmlLexer.Create(@"^title\s+(?<t>.+)$", RegexOptions.IgnoreCase);
        private static readonly Regex DirectionLine = PlantUmlLexer.Create(@"^(?<d>left\s+to\s+right|top\s+to\s+bottom)\s+direction$", RegexOptions.IgnoreCase);
        private static readonly Regex NoteStart = PlantUmlLexer.Create(@"^(?:floating\s+)?[hr]?note\b", RegexOptions.IgnoreCase);
        private static readonly Regex NoteEnd = PlantUmlLexer.Create(@"^end\s*[hr]?note\b", RegexOptions.IgnoreCase);

        /// <summary>A name with optional alias: <c>"L" as X</c>, <c>X as "L"</c>, <c>L as X</c>, <c>"L"</c>, <c>X</c>; tail = stereotype/colour/rest.</summary>
        private static bool TryParseNamed(string rest, out string code, out string label, out string tail)
        {
            code = label = tail = string.Empty;
            var r = rest.Trim();
            var m = NamedQuotedFirst.Match(r);
            if (m.Success)
            {
                label = m.Groups["label"].Value;
                code = m.Groups["code"].Value;
                tail = m.Groups["tail"].Value.Trim();
                return true;
            }
            m = NamedQuotedLast.Match(r);
            if (m.Success)
            {
                code = m.Groups["code"].Value;
                label = m.Groups["label"].Value;
                tail = m.Groups["tail"].Value.Trim();
                return true;
            }
            m = NamedPlainAlias.Match(r);
            if (m.Success)
            {
                label = m.Groups["label"].Value;
                code = m.Groups["code"].Value;
                tail = m.Groups["tail"].Value.Trim();
                return true;
            }
            m = NamedQuotedOnly.Match(r);
            if (m.Success)
            {
                label = m.Groups["label"].Value;
                code = label;
                tail = m.Groups["tail"].Value.Trim();
                return true;
            }
            m = NamedPlain.Match(r);
            if (m.Success)
            {
                code = m.Groups["code"].Value;
                label = code;
                tail = m.Groups["tail"].Value.Trim();
                return true;
            }
            return false;
        }

        private static readonly Regex NamedQuotedFirst = PlantUmlLexer.Create(@"^""(?<label>[^""]*)""\s+as\s+(?<code>[^\s""<#{:]+)(?<tail>.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex NamedQuotedLast = PlantUmlLexer.Create(@"^(?<code>[^\s""<#{:]+)\s+as\s+""(?<label>[^""]*)""(?<tail>.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex NamedPlainAlias = PlantUmlLexer.Create(@"^(?<label>[^\s""<#{:]+)\s+as\s+(?<code>[^\s""<#{:]+)(?<tail>.*)$", RegexOptions.IgnoreCase);
        private static readonly Regex NamedQuotedOnly = PlantUmlLexer.Create(@"^""(?<label>[^""]*)""(?<tail>.*)$");
        private static readonly Regex NamedPlain = PlantUmlLexer.Create(@"^(?<code>[^\s""<#{:]+)(?<tail>.*)$");

        /// <summary>Removes colours and stereotypes from a tail; returns the stereotypes found.</summary>
        private static List<string> CleanTail(ref string tail, out bool hadColor)
        {
            var stereotypes = new List<string>();
            foreach (Match m in StereoTail.Matches(tail)) stereotypes.Add(m.Groups["st"].Value.Trim());
            tail = StereoTail.Replace(tail, " ");
            var before = tail;
            tail = ColorTail.Replace(tail, " ").Trim();
            hadColor = before.Trim() != tail;
            return stereotypes;
        }

        private static string Pad(int depth) => string.Concat(Enumerable.Repeat(Indent, System.Math.Max(0, depth) + 1));

        private static string FrontMatterTitle(string title) => "title: " + EscapeYaml(title);

        private static string EscapeYaml(string value)
        {
            var v = value.Replace("\\n", " ", StringComparison.Ordinal).Trim();
            return "\"" + v.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        private static List<string> WithTitle(string? title, List<string> body)
        {
            if (string.IsNullOrWhiteSpace(title)) return body;
            var result = new List<string> { "---", FrontMatterTitle(PlantUmlLexer.Unquote(title)), "---" };
            result.AddRange(body);
            return result;
        }

        /// <summary>Sequence / text labels: <c>\n</c> → <c>&lt;br/&gt;</c>, <c>#</c> and <c>;</c> as entity codes.</summary>
        private static string SeqText(string? value)
        {
            var text = (value ?? string.Empty).Trim().Replace("\\n", "<br/>", StringComparison.Ordinal);
            return text.Replace("#", "#35;", StringComparison.Ordinal).Replace(";", "#59;", StringComparison.Ordinal);
        }

        #endregion

        #region Sequence

        private sealed class SequenceConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private static readonly Regex Declaration = PlantUmlLexer.Create(
                @"^(?:create\s+)?(?<kw>participant|actor|boundary|control|entity|database|collections|queue)\s+(?<rest>.+)$", I);
            private static readonly Regex CreateBare = PlantUmlLexer.Create(@"^create\s+(?<rest>[^\s]+)$", I);
            private static readonly Regex Message = PlantUmlLexer.Create(
                @"^(?<from>""[^""]+""|[^\s\-<>""\[\]:]+|\[)?\s*(?<lh><<?|o<<?|x<|[\\/]{1,2})?(?<line>-{1,2}(?:\[[^\]]*\])?-{0,2})(?<rh>>>?[ox]?|[\\/]{1,2}[ox]?|x|o)?\s*(?<to>""[^""]+""|[^\s\-<>""\[\]:+*!]+|\])?\s*(?<act>\+\+|--|\*\*|!!)?\s*(?::\s*(?<label>.*))?$");
            private static readonly Regex Note = PlantUmlLexer.Create(
                @"^(?<kw>note|hnote|rnote)\s+(?<pos>left|right|over|across)(?:\s+of)?\s*(?<targets>[^:#]*?)\s*(?:#\w+\s*)?(?::\s*(?<text>.*))?$", I);
            private static readonly Regex BlockStart = PlantUmlLexer.Create(@"^(?<kw>alt|opt|loop|par|par2|break|critical|group)\b\s*(?<label>.*)$", I);
            private static readonly Regex Else = PlantUmlLexer.Create(@"^else\b\s*(?<label>.*)$", I);
            private static readonly Regex End = PlantUmlLexer.Create(@"^end(?:\s+(?:alt|opt|loop|par|group|critical|break))?$", I);
            private static readonly Regex BoxStart = PlantUmlLexer.Create(@"^box\b\s*(?<label>.*)$", I);
            private static readonly Regex BoxEnd = PlantUmlLexer.Create(@"^end\s*box$", I);
            private static readonly Regex Activate = PlantUmlLexer.Create(@"^(?<kw>activate|deactivate)\s+(?<id>""[^""]+""|[^\s#]+)", I);
            private static readonly Regex Destroy = PlantUmlLexer.Create(@"^destroy\s+(?<id>\S+)", I);
            private static readonly Regex Autonumber = PlantUmlLexer.Create(@"^autonumber\b(?<args>.*)$", I);
            private static readonly Regex Separator = PlantUmlLexer.Create(@"^==\s*(?<text>.*?)\s*==$");
            private static readonly Regex Delay = PlantUmlLexer.Create(@"^(?:\.\.\..*|\|\|\d*\|\|?|\|\|\|)$");
            private static readonly Regex Return = PlantUmlLexer.Create(@"^return\b\s*(?<label>.*)$", I);
            private static readonly Regex Ref = PlantUmlLexer.Create(@"^ref\s+over\s+(?<targets>[^:]+?)\s*(?::\s*(?<text>.*))?$", I);
            private static readonly Regex RefEnd = PlantUmlLexer.Create(@"^end\s*ref$", I);
            private static readonly Regex Autoactivate = PlantUmlLexer.Create(@"^autoactivate\b", I);

            private readonly Ctx _ctx;
            private readonly IdMap _ids = new("p");
            private readonly List<string> _order = new();
            private readonly List<(string Text, bool Separator, string SepText)> _out = new();
            private readonly Stack<string> _blocks = new();
            private (string From, string To)? _last;
            private readonly Stack<(string From, string To)> _calls = new();
            private string? _title;

            public SequenceConverter(Ctx ctx) => _ctx = ctx;

            private string Id(string raw)
            {
                var name = PlantUmlLexer.Unquote(raw);
                var id = _ids.Get(name, out var created);
                if (created && id != name) Emit($"participant {id} as {SeqText(name)}", 0);
                if (!_order.Contains(id)) _order.Add(id);
                return id;
            }

            private void Emit(string text, int extra = 0) => _out.Add((Pad(_blocks.Count + extra) + text, false, string.Empty));

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                var statements = 0;
                for (var i = 0; i < lines.Count; i++)
                {
                    var line = lines[i];
                    try
                    {
                        if (Handle(lines, ref i)) statements++;
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(line.Number);
                    }
                }
                while (_blocks.Count > 0)
                {
                    _blocks.Pop();
                    Emit("end");
                }
                if (statements == 0 && _order.Count == 0) return null;

                var result = new List<string> { "sequenceDiagram" };
                if (!string.IsNullOrWhiteSpace(_title)) result.Add(Indent + "title " + SeqText(PlantUmlLexer.Unquote(_title)));
                foreach (var (text, separator, sepText) in _out)
                {
                    if (!separator)
                    {
                        result.Add(text);
                        continue;
                    }
                    if (_order.Count == 0) continue;
                    var over = _order.Count == 1 ? _order[0] : _order[0] + "," + _order[^1];
                    result.Add(text + "Note over " + over + ": " + sepText);
                }
                return result;
            }

            private bool Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success)
                {
                    _title = title.Groups["t"].Value;
                    return true;
                }

                var decl = Declaration.Match(t);
                if (decl.Success && TryParseNamed(decl.Groups["rest"].Value, out var code, out var label, out var tail))
                {
                    var kw = decl.Groups["kw"].Value.ToLowerInvariant();
                    var stereos = CleanTail(ref tail, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    if (stereos.Count > 0) _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "stereotypes are dropped.");
                    if (t.StartsWith("create", StringComparison.OrdinalIgnoreCase))
                        _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'create' became a plain declaration.");
                    var mermaidKw = kw == "actor" ? "actor" : "participant";
                    if (kw != "actor" && kw != "participant")
                        _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, $"'{kw}' became a participant.");
                    var name = PlantUmlLexer.Unquote(code);
                    string id;
                    if (_ids.TryGet(name, out var existing))
                    {
                        id = existing;
                    }
                    else
                    {
                        id = _ids.Get(name);
                        if (label != code) _ids.Alias(label, id);
                    }
                    if (!_order.Contains(id)) _order.Add(id);
                    var display = PlantUmlLexer.Unquote(label);
                    Emit(display == id ? $"{mermaidKw} {id}" : $"{mermaidKw} {id} as {SeqText(display)}");
                    return true;
                }
                var createBare = CreateBare.Match(t);
                if (createBare.Success)
                {
                    var id = Id(createBare.Groups["rest"].Value);
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'create' became a plain declaration.");
                    Emit("participant " + id);
                    return true;
                }

                var note = Note.Match(t);
                if (note.Success)
                {
                    var pos = note.Groups["pos"].Value.ToLowerInvariant();
                    var text = note.Groups["text"].Success ? note.Groups["text"].Value : null;
                    if (text == null)
                    {
                        var body = new List<string>();
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) body.Add(lines[++i].Text);
                        if (i + 1 < lines.Count) i++;
                        text = string.Join("\\n", body);
                    }
                    var targets = note.Groups["targets"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(Id).ToList();
                    if (pos == "across")
                    {
                        if (_order.Count == 0) return false;
                        targets = _order.Count == 1 ? new List<string> { _order[0] } : new List<string> { _order[0], _order[^1] };
                        pos = "over";
                    }
                    if (targets.Count == 0)
                    {
                        if (_last != null) targets.Add(pos == "left" ? _last.Value.From : pos == "right" ? _last.Value.To : _last.Value.From);
                        else if (_order.Count > 0) targets.Add(_order[0]);
                        else
                        {
                            _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "a note without a participant was dropped.");
                            return false;
                        }
                    }
                    var placement = pos == "over" ? "over " + string.Join(",", targets.Take(2)) : pos + " of " + targets[0];
                    Emit($"Note {placement}: {SeqText(text)}");
                    return true;
                }

                var refMatch = Ref.Match(t);
                if (refMatch.Success)
                {
                    var text = refMatch.Groups["text"].Success ? refMatch.Groups["text"].Value : null;
                    if (text == null)
                    {
                        var body = new List<string>();
                        while (i + 1 < lines.Count && !RefEnd.IsMatch(lines[i + 1].Text)) body.Add(lines[++i].Text);
                        if (i + 1 < lines.Count) i++;
                        text = string.Join("\\n", body);
                    }
                    var targets = refMatch.Groups["targets"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Id).Take(2).ToList();
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'ref over' became a note.");
                    if (targets.Count > 0) Emit($"Note over {string.Join(",", targets)}: ref: {SeqText(text)}");
                    return true;
                }

                if (BoxEnd.IsMatch(t))
                {
                    if (_blocks.Count > 0 && _blocks.Peek() == "box")
                    {
                        _blocks.Pop();
                        Emit("end");
                    }
                    return true;
                }
                if (End.IsMatch(t))
                {
                    if (_blocks.Count == 0)
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Unrecognized, line.Number, "'end' without a block was skipped.");
                        return false;
                    }
                    _blocks.Pop();
                    Emit("end");
                    return true;
                }
                var box = BoxStart.Match(t);
                if (box.Success)
                {
                    var tailBox = box.Groups["label"].Value;
                    CleanTail(ref tailBox, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    var boxLabel = PlantUmlLexer.Unquote(tailBox);
                    Emit(boxLabel.Length == 0 ? "box" : "box " + SeqText(boxLabel));
                    _blocks.Push("box");
                    return true;
                }
                var block = BlockStart.Match(t);
                if (block.Success)
                {
                    var kw = block.Groups["kw"].Value.ToLowerInvariant();
                    var blockLabel = block.Groups["label"].Value;
                    CleanTail(ref blockLabel, out _);
                    if (kw == "group")
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'group' became 'opt'.");
                        kw = "opt";
                        var bracket = blockLabel.IndexOf('[');
                        if (bracket > 0) blockLabel = blockLabel.Substring(0, bracket);
                    }
                    if (kw == "par2") kw = "par";
                    Emit(blockLabel.Trim().Length == 0 ? kw : kw + " " + SeqText(blockLabel));
                    _blocks.Push(kw);
                    return true;
                }
                var elseMatch = Else.Match(t);
                if (elseMatch.Success)
                {
                    var owner = _blocks.Count > 0 ? _blocks.Peek() : null;
                    var word = owner switch { "alt" => "else", "par" => "and", "critical" => "option", _ => null };
                    if (word == null)
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'else' outside alt/par/critical was dropped.");
                        return false;
                    }
                    var elseLabel = elseMatch.Groups["label"].Value;
                    CleanTail(ref elseLabel, out _);
                    Emit(elseLabel.Trim().Length == 0 ? word : word + " " + SeqText(elseLabel), -1);
                    return true;
                }

                var activate = Activate.Match(t);
                if (activate.Success)
                {
                    Emit(activate.Groups["kw"].Value.ToLowerInvariant() + " " + Id(activate.Groups["id"].Value));
                    return true;
                }
                if (Destroy.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'destroy' was dropped.");
                    return false;
                }
                var autonumber = Autonumber.Match(t);
                if (autonumber.Success)
                {
                    var args = autonumber.Groups["args"].Value.Trim();
                    if (args.Equals("stop", StringComparison.OrdinalIgnoreCase) || args.StartsWith("resume", StringComparison.OrdinalIgnoreCase))
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'autonumber " + args + "' was dropped.");
                        return false;
                    }
                    if (args.Length > 0) _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "autonumber options are dropped.");
                    Emit("autonumber");
                    return true;
                }
                var separator = Separator.Match(t);
                if (separator.Success)
                {
                    _out.Add((Pad(_blocks.Count), true, SeqText(separator.Groups["text"].Value)));
                    return true;
                }
                if (Delay.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "delays and spacing have no Mermaid equivalent.");
                    return false;
                }
                if (Autoactivate.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'autoactivate' was dropped.");
                    return false;
                }
                var ret = Return.Match(t);
                if (ret.Success)
                {
                    var call = _calls.Count > 0 ? _calls.Pop() : _last;
                    if (call == null)
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'return' without a call was dropped.");
                        return false;
                    }
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'return' became a reply message.");
                    Emit($"{call.Value.To}-->>{call.Value.From}: {SeqText(ret.Groups["label"].Value)}".TrimEnd());
                    return true;
                }

                var message = Message.Match(t);
                if (message.Success && (message.Groups["lh"].Success || message.Groups["rh"].Success))
                {
                    if (!message.Groups["from"].Success || !message.Groups["to"].Success
                        || message.Groups["from"].Value == "[" || message.Groups["to"].Value == "]")
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "incoming/outgoing messages ([-> / ->]) were dropped.");
                        return false;
                    }
                    var from = Id(message.Groups["from"].Value);
                    var to = Id(message.Groups["to"].Value);
                    var lineToken = message.Groups["line"].Value;
                    if (lineToken.Contains('[')) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "arrow colours are dropped.");
                    var dashed = Regex.Replace(lineToken, @"\[[^\]]*\]", string.Empty, RegexOptions.None, PlantUmlLexer.RegexTimeout).Length >= 2;
                    var lh = message.Groups["lh"].Value;
                    var rh = message.Groups["rh"].Value;
                    string head;
                    var dash = dashed ? "--" : "-";
                    if (lh.Length > 0 && rh.Length > 0)
                    {
                        head = "bi";
                    }
                    else if (lh.Length > 0)
                    {
                        (from, to) = (to, from);
                        head = HeadOf(lh.Replace('<', '>'), line.Number);
                    }
                    else
                    {
                        head = HeadOf(rh, line.Number);
                    }
                    var arrow = head == "bi" ? (dashed ? "<<-->>" : "<<->>") : dash + head;
                    var act = message.Groups["act"].Value switch { "++" => "+", "--" => "-", _ => string.Empty };
                    if (message.Groups["act"].Value is "**" or "!!")
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "create/destroy markers on messages were dropped.");
                    var msgLabel = message.Groups["label"].Success ? SeqText(message.Groups["label"].Value) : string.Empty;
                    Emit($"{from}{arrow}{act}{to}: {msgLabel}".TrimEnd());
                    _last = (from, to);
                    if (act == "+") _calls.Push((from, to));
                    return true;
                }

                _ctx.Unrecognized(line);
                return false;
            }

            private string HeadOf(string token, int line)
            {
                if (token.EndsWith("o", StringComparison.Ordinal) && token.Length > 1)
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line, "circle arrow heads are dropped.");
                    token = token.Substring(0, token.Length - 1);
                }
                if (token.Contains('x')) return "x";
                if (token == ">>") return ")";
                if (token.Contains('\\') || token.Contains('/'))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line, "half arrow heads became full arrows.");
                    return ">>";
                }
                if (token == "o")
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line, "circle arrow heads are dropped.");
                }
                return ">>";
            }
        }

        #endregion

        #region Class

        private sealed class ClassConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private static readonly Regex ClassDecl = PlantUmlLexer.Create(
                @"^(?<kw>abstract\s+class|abstract|class|interface|enum|annotation|protocol|struct|exception|metaclass|stereotype|circle|diamond)\s+(?<rest>.+?)\s*(?<brace>\{)?\s*(?<close>\})?$", I);
            private static readonly Regex Generic = PlantUmlLexer.Create(@"^(?<name>[^<\s]+)\s*<(?<g>[^>]*(?:<[^>]*>[^>]*)*)>\s*(?<tail>.*)$");
            private static readonly Regex ExtendsImplements = PlantUmlLexer.Create(@"\b(?<kw>extends|implements)\s+(?<list>[\w.,\s<>]+?)(?=\s+(?:extends|implements)\b|$)", I);
            private static readonly Regex Package = PlantUmlLexer.Create(@"^(?<kw>package|namespace)\s+(?<rest>.+?)\s*\{\s*$", I);
            private static readonly Regex Together = PlantUmlLexer.Create(@"^together\s*\{\s*$", I);
            private static readonly Regex Separator = PlantUmlLexer.Create(@"^(?:--|\.\.|==|__)(?:.*(?:--|\.\.|==|__))?$");
            private static readonly Regex Relation = PlantUmlLexer.Create(
                @"^(?<l>""[^""]+""|[\w.$]+)(?:\s*<[^>]*>)?\s*(?:""(?<lc>[^""]*)""\s*)?(?<lh><\||[<*o#x}+^])?(?<line>[-.]+(?:\[[^\]]*\]|(?:up|down|left|right|u|d|l|r)(?=[-.]))?[-.]*)(?<rh>\|>|[>*o#x{+^])?\s*(?:""(?<rc>[^""]*)""\s*)?(?<r>""[^""]+""|[\w.$]+)(?:\s*<[^>]*>)?\s*(?::\s*(?<label>.*))?$");
            private static readonly Regex MemberOneLiner = PlantUmlLexer.Create(@"^(?<name>""[^""]+""|[\w.$]+)\s*:\s*(?<member>.+)$");
            private static readonly Regex NoteOf = PlantUmlLexer.Create(@"^note\s+(?<pos>left|right|top|bottom)(?:\s+of\s+(?<target>""[^""]+""|[\w.$]+))?\s*(?:#\w+\s*)?(?::\s*(?<text>.*))?$", I);
            private static readonly Regex NoteFloating = PlantUmlLexer.Create(@"^note\s+""(?<text>[^""]*)""\s+as\s+(?<alias>\w+)", I);
            private static readonly Regex NoteAs = PlantUmlLexer.Create(@"^note\s+as\s+(?<alias>\w+)\s*$", I);
            private static readonly Regex MemberModifier = PlantUmlLexer.Create(@"\{(?<m>static|classifier|abstract|field|method)\}\s*", I);
            private static readonly Regex MethodWithReturn = PlantUmlLexer.Create(@"^(?<vis>[+\-#~])?\s*(?<sig>[^\s:(]+\s*\(.*\))\s*:\s*(?<ret>.+)$");
            private static readonly Regex FieldWithType = PlantUmlLexer.Create(@"^(?<vis>[+\-#~])?\s*(?<name>[^\s:(]+)\s*:\s*(?<type>.+)$");

            private sealed class ClassEntry
            {
                public string Id = string.Empty;
                public string? Label;
                public string? Generic;
                public string? Namespace;
                public readonly List<string> Annotations = new();
                public readonly List<string> Members = new();
                public bool Explicit;
            }

            private readonly Ctx _ctx;
            private readonly IdMap _ids = new("C");
            private readonly List<ClassEntry> _classes = new();
            private readonly Dictionary<string, ClassEntry> _byId = new(StringComparer.Ordinal);
            private readonly List<string> _relations = new();
            private readonly List<string> _notes = new();
            private readonly HashSet<string> _noteAliases = new(StringComparer.Ordinal);
            private readonly List<string?> _scopes = new(); // package names (null = together)
            private string? _title;

            public ClassConverter(Ctx ctx) => _ctx = ctx;

            private string? CurrentNamespace
            {
                get
                {
                    var names = _scopes.Where(s => s != null).ToList();
                    return names.Count == 0 ? null : string.Join(".", names);
                }
            }

            private ClassEntry See(string rawName, bool fromDeclaration)
            {
                var name = PlantUmlLexer.Unquote(rawName);
                var key = name.Replace(".", "_", StringComparison.Ordinal).Replace("$", "_", StringComparison.Ordinal);
                if (!_ids.TryGet(name, out var id))
                {
                    id = PlantUmlLexer.IsSimpleId(key) ? _ids.Get(key) : _ids.Get(name);
                    _ids.Alias(name, id);
                }
                if (!_byId.TryGetValue(id, out var entry))
                {
                    entry = new ClassEntry { Id = id, Namespace = CurrentNamespace };
                    if (id != name) entry.Label = name;
                    _byId[id] = entry;
                    _classes.Add(entry);
                }
                if (fromDeclaration && !entry.Explicit)
                {
                    entry.Explicit = true;
                    entry.Namespace ??= CurrentNamespace;
                }
                return entry;
            }

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    try
                    {
                        Handle(lines, ref i);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(lines[i].Number);
                    }
                }
                if (_classes.Count == 0) return null;

                var body = new List<string> { "classDiagram" };
                var emittedNamespaces = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in _classes)
                {
                    if (entry.Namespace == null)
                    {
                        EmitClass(body, entry, 0);
                        continue;
                    }
                    if (!emittedNamespaces.Add(entry.Namespace)) continue;
                    body.Add(Indent + "namespace " + SafeNamespace(entry.Namespace) + " {");
                    foreach (var member in _classes.Where(c => c.Namespace == entry.Namespace)) EmitClass(body, member, 1, force: true);
                    body.Add(Indent + "}");
                }
                foreach (var relation in _relations) body.Add(Indent + relation);
                foreach (var note in _notes) body.Add(Indent + note);
                return WithTitle(_title, body);
            }

            private static string SafeNamespace(string name)
            {
                var sb = new StringBuilder();
                foreach (var c in name) sb.Append(char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-' ? c : '_');
                var s = sb.ToString().Trim('.');
                return s.Length == 0 ? "ns" : s;
            }

            private static void EmitClass(List<string> body, ClassEntry entry, int depth, bool force = false)
            {
                var pad = Pad(depth);
                var head = "class " + entry.Id + (entry.Generic != null ? "~" + entry.Generic + "~" : string.Empty)
                    + (entry.Label != null ? $"[\"{entry.Label.Replace("\"", "'", StringComparison.Ordinal)}\"]" : string.Empty);
                if (entry.Annotations.Count == 0 && entry.Members.Count == 0)
                {
                    if (entry.Explicit || entry.Label != null || entry.Generic != null || force) body.Add(pad + head);
                    return;
                }
                body.Add(pad + head + " {");
                foreach (var a in entry.Annotations) body.Add(pad + Indent + "<<" + a + ">>");
                foreach (var m in entry.Members) body.Add(pad + Indent + m);
                body.Add(pad + "}");
            }

            private void Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success) { _title = title.Groups["t"].Value; return; }
                if (DirectionLine.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "the layout direction was dropped.");
                    return;
                }

                var pkg = Package.Match(t);
                if (pkg.Success)
                {
                    var rest = pkg.Groups["rest"].Value;
                    if (!TryParseNamed(rest, out var code, out var label, out var tail)) { code = rest; label = rest; tail = string.Empty; }
                    CleanTail(ref tail, out _);
                    _scopes.Add(PlantUmlLexer.Unquote(code == label ? label : code));
                    return;
                }
                if (Together.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'together' grouping was dropped.");
                    _scopes.Add(null);
                    return;
                }
                if (t == "}")
                {
                    if (_scopes.Count > 0) _scopes.RemoveAt(_scopes.Count - 1);
                    return;
                }

                var decl = ClassDecl.Match(t);
                if (decl.Success)
                {
                    DeclareClass(lines, ref i, decl);
                    return;
                }

                var floating = NoteFloating.Match(t);
                if (floating.Success)
                {
                    _noteAliases.Add(floating.Groups["alias"].Value);
                    _notes.Add("note \"" + NoteText(floating.Groups["text"].Value) + "\"");
                    return;
                }
                var noteAs = NoteAs.Match(t);
                if (noteAs.Success)
                {
                    _noteAliases.Add(noteAs.Groups["alias"].Value);
                    var text = ReadUntilNoteEnd(lines, ref i);
                    _notes.Add("note \"" + NoteText(text) + "\"");
                    return;
                }
                var noteOf = NoteOf.Match(t);
                if (noteOf.Success)
                {
                    var text = noteOf.Groups["text"].Success ? noteOf.Groups["text"].Value : ReadUntilNoteEnd(lines, ref i);
                    if (noteOf.Groups["target"].Success)
                    {
                        var target = See(noteOf.Groups["target"].Value, false);
                        _notes.Add($"note for {target.Id} \"{NoteText(text)}\"");
                    }
                    else
                    {
                        _notes.Add("note \"" + NoteText(text) + "\"");
                    }
                    return;
                }
                if (NoteStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "this note form was dropped.");
                    if (!t.Contains(':')) ReadUntilNoteEnd(lines, ref i);
                    return;
                }

                var relation = Relation.Match(t);
                if (relation.Success && (relation.Groups["lh"].Success || relation.Groups["rh"].Success || relation.Groups["line"].Value.Length >= 1))
                {
                    AddRelation(relation, line);
                    return;
                }

                var oneLiner = MemberOneLiner.Match(t);
                if (oneLiner.Success)
                {
                    var entry = See(oneLiner.Groups["name"].Value, false);
                    entry.Members.Add(ConvertMember(oneLiner.Groups["member"].Value, line.Number));
                    return;
                }

                _ctx.Unrecognized(line);
            }

            private static string NoteText(string text) =>
                text.Replace("\\n", "<br/>", StringComparison.Ordinal).Replace("\"", "'", StringComparison.Ordinal).Trim();

            private static string ReadUntilNoteEnd(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var body = new List<string>();
                while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) body.Add(lines[++i].Text);
                if (i + 1 < lines.Count) i++;
                return string.Join("\\n", body);
            }

            private void DeclareClass(IReadOnlyList<PlantUmlLine> lines, ref int i, Match decl)
            {
                var line = lines[i];
                var kw = Regex.Replace(decl.Groups["kw"].Value.ToLowerInvariant(), @"\s+", " ", RegexOptions.None, PlantUmlLexer.RegexTimeout);
                var rest = decl.Groups["rest"].Value.Trim();

                // extends / implements
                var inherits = new List<(string Kind, string Name)>();
                foreach (Match m in ExtendsImplements.Matches(rest))
                {
                    foreach (var name in m.Groups["list"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        inherits.Add((m.Groups["kw"].Value.ToLowerInvariant(), name));
                }
                if (inherits.Count > 0) rest = ExtendsImplements.Replace(rest, string.Empty).Trim();

                string? generic = null;
                if (!rest.StartsWith("\"", StringComparison.Ordinal))
                {
                    var g = Generic.Match(rest);
                    if (g.Success)
                    {
                        generic = g.Groups["g"].Value.Trim();
                        rest = (g.Groups["name"].Value + " " + g.Groups["tail"].Value).Trim();
                    }
                }
                if (!TryParseNamed(rest, out var code, out var label, out var tail))
                {
                    _ctx.Unrecognized(line);
                    return;
                }
                var stereos = CleanTail(ref tail, out var color);
                if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                var entry = See(code, true);
                var display = PlantUmlLexer.Unquote(label);
                if (display != entry.Id && display != PlantUmlLexer.Unquote(code)) entry.Label = display;
                if (generic != null) entry.Generic = generic.Replace("<", "~", StringComparison.Ordinal).Replace(">", "~", StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal);

                var annotation = kw switch
                {
                    "interface" => "interface",
                    "abstract" or "abstract class" => "abstract",
                    "enum" => "enumeration",
                    "annotation" => "annotation",
                    "class" => null,
                    _ => kw
                };
                if (annotation != null && kw is not ("interface" or "abstract" or "abstract class" or "enum" or "annotation"))
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, $"'{kw}' became a class with a <<{kw}>> annotation.");
                if (annotation != null && !entry.Annotations.Contains(annotation)) entry.Annotations.Add(annotation);
                foreach (var st in stereos)
                {
                    var clean = st.Split(',')[0].Trim();
                    if (clean.StartsWith("(", StringComparison.Ordinal)) continue; // spot like <<(S,#FF7700)>>
                    if (clean.Length > 0 && !entry.Annotations.Contains(clean)) entry.Annotations.Add(clean);
                }

                foreach (var (kind, name) in inherits)
                {
                    var parent = See(name, false);
                    _relations.Add($"{parent.Id} {(kind == "extends" ? "<|--" : "<|..")} {entry.Id}");
                }

                if (decl.Groups["brace"].Success && !decl.Groups["close"].Success)
                {
                    while (i + 1 < lines.Count)
                    {
                        var next = lines[++i];
                        if (next.Text == "}") break;
                        if (Separator.IsMatch(next.Text)) continue;
                        if (next.Text.StartsWith("}", StringComparison.Ordinal)) break;
                        entry.Members.Add(kw == "enum" ? EnumValue(next.Text) : ConvertMember(next.Text, next.Number));
                    }
                }
            }

            private static string EnumValue(string text)
            {
                var t = text.Trim().TrimEnd(',', ';');
                var paren = t.IndexOf('(');
                return paren > 0 ? t.Substring(0, paren).Trim() : t;
            }

            /// <summary>PlantUML member → Mermaid: <c>{static}</c> → <c>$</c>, <c>{abstract}</c> → <c>*</c>, <c>name : Type</c> → <c>Type name</c>, <c>f(x) : R</c> → <c>f(x) R</c>, generics → <c>~T~</c>.</summary>
            internal static string ConvertMember(string text, int line)
            {
                var t = text.Trim();
                var suffix = string.Empty;
                var modifier = MemberModifier.Match(t);
                if (modifier.Success)
                {
                    var m = modifier.Groups["m"].Value.ToLowerInvariant();
                    suffix = m is "static" or "classifier" ? "$" : m == "abstract" ? "*" : string.Empty;
                    t = MemberModifier.Replace(t, string.Empty).Trim();
                }
                var method = MethodWithReturn.Match(t);
                if (method.Success)
                {
                    t = method.Groups["vis"].Value + method.Groups["sig"].Value.Trim() + suffix + " " + method.Groups["ret"].Value.Trim();
                    suffix = string.Empty;
                }
                else if (!t.Contains('('))
                {
                    var field = FieldWithType.Match(t);
                    if (field.Success) t = field.Groups["vis"].Value + field.Groups["type"].Value.Trim() + " " + field.Groups["name"].Value;
                }
                else
                {
                    // "R f(x)" Java style: the suffix goes after the parameter list
                    var close = t.LastIndexOf(')');
                    if (close >= 0 && suffix.Length > 0)
                    {
                        t = t.Substring(0, close + 1) + suffix + t.Substring(close + 1);
                        suffix = string.Empty;
                    }
                }
                t = ToTilde(t) + suffix;
                return t.Replace("\"", "'", StringComparison.Ordinal);
            }

            private static string ToTilde(string t)
            {
                // List<String> → List~String~ (one nesting level at a time, innermost first)
                for (var guard = 0; guard < 8 && t.Contains('<'); guard++)
                {
                    var replaced = Regex.Replace(t, @"<([^<>]*)>", "~$1~", RegexOptions.None, PlantUmlLexer.RegexTimeout);
                    if (replaced == t) break;
                    t = replaced;
                }
                return t;
            }

            private void AddRelation(Match m, PlantUmlLine line)
            {
                var leftName = PlantUmlLexer.Unquote(m.Groups["l"].Value);
                var rightName = PlantUmlLexer.Unquote(m.Groups["r"].Value);
                if (_noteAliases.Contains(leftName) || _noteAliases.Contains(rightName))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "links to notes were dropped.");
                    return;
                }
                var lineToken = m.Groups["line"].Value;
                if (lineToken.Contains('[')) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "link styles are dropped.");
                var dotted = Regex.Replace(lineToken, @"\[[^\]]*\]|up|down|left|right|[udlr]", string.Empty, RegexOptions.None, PlantUmlLexer.RegexTimeout).Contains('.');
                var lh = m.Groups["lh"].Value;
                var rh = m.Groups["rh"].Value;
                var left = See(leftName, false);
                var right = See(rightName, false);
                string? leftHead = lh switch { "<|" => "<|", "*" => "*", "o" => "o", "<" => "<", "" => null, _ => "?" };
                string? rightHead = rh switch { "|>" => "|>", "*" => "*", "o" => "o", ">" => ">", "" => null, _ => "?" };
                if (leftHead == "?" || rightHead == "?")
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "this arrow head has no Mermaid equivalent and was dropped.");
                    if (leftHead == "?") leftHead = null;
                    if (rightHead == "?") rightHead = null;
                }
                if (leftHead != null && rightHead != null)
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "two-headed relations keep only the left head.");
                    rightHead = null;
                }
                var core = dotted ? ".." : "--";
                string arrow;
                if (leftHead != null) arrow = leftHead + core;
                else if (rightHead != null) arrow = core + rightHead;
                else arrow = core;
                // Mermaid has no "*.." / "o.." forms: use the solid line
                if (dotted && (arrow.Contains('*') || arrow.Contains('o')))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "dotted composition/aggregation became solid.");
                    arrow = arrow.Replace("..", "--", StringComparison.Ordinal);
                }
                var sb = new StringBuilder();
                sb.Append(left.Id).Append(' ');
                if (m.Groups["lc"].Success) sb.Append('"').Append(m.Groups["lc"].Value).Append("\" ");
                sb.Append(arrow).Append(' ');
                if (m.Groups["rc"].Success) sb.Append('"').Append(m.Groups["rc"].Value).Append("\" ");
                sb.Append(right.Id);
                if (m.Groups["label"].Success)
                {
                    var label = m.Groups["label"].Value.Trim().Trim('<', '>').Trim();
                    if (label.Length > 0) sb.Append(" : ").Append(label.Replace("\\n", " ", StringComparison.Ordinal));
                }
                _relations.Add(sb.ToString());
            }
        }

        #endregion

        #region Activity

        private sealed class ActivityConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private static readonly Regex If = PlantUmlLexer.Create(@"^if\s*\((?<c>.*?)\)\s*(?:is\s*\((?<is>.*?)\)\s*)?then\b\s*(?:\((?<y>.*)\))?\s*$", I);
            private static readonly Regex ElseIf = PlantUmlLexer.Create(@"^else\s*if\s*\((?<c>.*?)\)\s*(?:is\s*\((?<is>.*?)\)\s*)?(?:then\b\s*(?:\((?<y>.*)\))?)?\s*$", I);
            private static readonly Regex Else = PlantUmlLexer.Create(@"^else\b\s*(?:\((?<n>.*)\))?\s*$", I);
            private static readonly Regex EndIf = PlantUmlLexer.Create(@"^end\s*if$", I);
            private static readonly Regex Switch = PlantUmlLexer.Create(@"^switch\s*\((?<c>.*)\)\s*$", I);
            private static readonly Regex Case = PlantUmlLexer.Create(@"^case\s*\((?<c>.*)\)\s*$", I);
            private static readonly Regex EndSwitch = PlantUmlLexer.Create(@"^end\s*switch$", I);
            private static readonly Regex While = PlantUmlLexer.Create(@"^while\s*\((?<c>.*?)\)\s*(?:is\s*\((?<y>.*)\))?\s*$", I);
            private static readonly Regex EndWhile = PlantUmlLexer.Create(@"^end\s*while\b\s*(?:\((?<n>.*)\))?\s*$", I);
            private static readonly Regex Repeat = PlantUmlLexer.Create(@"^repeat\b\s*(?<action>:.*)?$", I);
            private static readonly Regex RepeatWhile = PlantUmlLexer.Create(@"^repeat\s*while\s*(?:\((?<c>.*?)\))?\s*(?:is\s*\((?<y>.*?)\))?\s*(?:not\s*\((?<n>.*)\))?\s*$", I);
            private static readonly Regex Fork = PlantUmlLexer.Create(@"^(?<kw>fork|split)$", I);
            private static readonly Regex ForkAgain = PlantUmlLexer.Create(@"^(?:fork|split)\s+again$", I);
            private static readonly Regex EndFork = PlantUmlLexer.Create(@"^(?:end\s*fork|end\s*merge|end\s*split|join)\b.*$", I);
            private static readonly Regex Partition = PlantUmlLexer.Create(@"^(?<kw>partition|group|package|rectangle|card)\s+(?<name>.+?)\s*(?<brace>\{)?\s*$", I);
            private static readonly Regex EndGroup = PlantUmlLexer.Create(@"^(?:\}|end\s*(?:partition|group|package|rectangle|card))$", I);
            private static readonly Regex Lane = PlantUmlLexer.Create(@"^\|(?:#?[\w]+\|)?(?<name>[^|]+)\|\s*$");
            private static readonly Regex Arrow = PlantUmlLexer.Create(@"^-+(?:\[[^\]]*\])?-*>\s*(?<label>[^;]*?)\s*;?\s*$");
            private static readonly Regex ColorPrefix = PlantUmlLexer.Create(@"^#[\w]+(?:[/\\-][\w]+)?\s*(?=:)");
            private static readonly Regex Backward = PlantUmlLexer.Create(@"^backward\s*:", I);
            private static readonly Regex Goto = PlantUmlLexer.Create(@"^(?:goto|label)\s+\w+;?$", I);

            private sealed record Node(string Id, string Shape, string Label, string? Container);
            private sealed record Container(string Id, string Title, string? Parent, bool IsLane);

            private sealed class Frame
            {
                public string Kind = string.Empty;        // if, switch, while, repeat, fork
                public string? Decision;
                public bool HasElse;
                public List<(string Id, string? Label)> Ends = new();
                public List<(string Id, string? Label)> Origin = new();
                public string? RepeatStart;
                public bool CaseOpen;
            }

            private readonly Ctx _ctx;
            private readonly List<Node> _nodes = new();
            private readonly List<(string From, string To, string? Label)> _edges = new();
            private readonly List<Container> _containers = new();
            private readonly Stack<Frame> _frames = new();
            private readonly List<string> _groupStack = new();
            private string? _lane;
            private List<(string Id, string? Label)> _frontier = new();
            private string? _pendingLabel;
            private string? _title;
            private string _direction = "TD";
            private int _nextNode;

            public ActivityConverter(Ctx ctx) => _ctx = ctx;

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    try
                    {
                        Handle(lines, ref i);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(lines[i].Number);
                    }
                }
                if (_frames.Count > 0) _ctx.Warn(PlantUmlWarningCodes.Unrecognized, lines.Count > 0 ? lines[^1].Number : 0, "a block (if/while/repeat/fork/switch) is never closed.");
                if (_nodes.Count == 0) return null;

                var body = new List<string> { "flowchart " + _direction };
                foreach (var node in _nodes.Where(n => n.Container == null)) body.Add(Indent + NodeText(node));
                foreach (var container in _containers.Where(c => c.Parent == null)) EmitContainer(body, container, 0);
                foreach (var (from, to, label) in _edges)
                {
                    var l = string.IsNullOrWhiteSpace(label) ? string.Empty : "|" + EdgeLabel(label!) + "|";
                    body.Add($"{Indent}{from} -->{l} {to}");
                }
                return WithTitle(_title, body);
            }

            private void EmitContainer(List<string> body, Container container, int depth)
            {
                var pad = Pad(depth);
                body.Add($"{pad}subgraph {container.Id}[\"{PlantUmlLexer.ToMermaidText(container.Title)}\"]");
                foreach (var node in _nodes.Where(n => n.Container == container.Id)) body.Add(pad + Indent + NodeText(node));
                foreach (var child in _containers.Where(c => c.Parent == container.Id)) EmitContainer(body, child, depth + 1);
                body.Add(pad + "end");
            }

            private static string EdgeLabel(string label) => PlantUmlLexer.ToMermaidText(label).Replace("|", "#124;", StringComparison.Ordinal);

            private static string NodeText(Node node) => node.Shape switch
            {
                "start" => node.Id + "((start))",
                "end" => node.Id + "((end))",
                "decision" => node.Id + "{\"" + PlantUmlLexer.ToMermaidText(node.Label) + "\"}",
                _ => node.Id + "[\"" + PlantUmlLexer.ToMermaidText(node.Label) + "\"]"
            };

            private string CurrentContainer => _groupStack.Count > 0 ? _groupStack[^1] : _lane ?? string.Empty;

            private string AddNode(string shape, string label, bool connect = true)
            {
                var id = "n" + (_nextNode++).ToString(CultureInfo.InvariantCulture);
                var container = CurrentContainer;
                _nodes.Add(new Node(id, shape, label, container.Length == 0 ? null : container));
                if (connect)
                {
                    foreach (var (from, label2) in _frontier) _edges.Add((from, id, _pendingLabel ?? label2));
                }
                _pendingLabel = null;
                _frontier = new List<(string, string?)> { (id, null) };
                foreach (var frame in _frames)
                {
                    if (frame.Kind == "repeat" && frame.RepeatStart == null) frame.RepeatStart = id;
                }
                return id;
            }

            private void Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success) { _title = title.Groups["t"].Value; return; }
                var direction = DirectionLine.Match(t);
                if (direction.Success)
                {
                    _direction = direction.Groups["d"].Value.StartsWith("left", StringComparison.OrdinalIgnoreCase) ? "LR" : "TD";
                    return;
                }
                if (t.Contains("(*)", StringComparison.Ordinal))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Unrecognized, line.Number, "the legacy activity syntax isn't supported; use the new syntax (start, :action;, stop).");
                    return;
                }

                var lower = t.ToLowerInvariant();
                if (lower == "start")
                {
                    AddNode("start", "start");
                    return;
                }
                if (lower is "stop" or "end" or "kill")
                {
                    AddNode("end", "end");
                    _frontier = new List<(string, string?)>();
                    return;
                }
                if (lower == "detach")
                {
                    _frontier = new List<(string, string?)>();
                    return;
                }
                if (lower == "break")
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "'break' ends the branch.");
                    _frontier = new List<(string, string?)>();
                    return;
                }

                var colorPrefix = ColorPrefix.Match(t);
                if (colorPrefix.Success)
                {
                    _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    t = t.Substring(colorPrefix.Length).TrimStart();
                }
                if (t.StartsWith(":", StringComparison.Ordinal))
                {
                    AddNode("action", ReadAction(lines, ref i, t));
                    return;
                }

                var arrow = Arrow.Match(t);
                if (arrow.Success)
                {
                    var label = arrow.Groups["label"].Value.Trim();
                    if (t.Contains('[')) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "arrow styles are dropped.");
                    _pendingLabel = label.Length == 0 ? null : label;
                    return;
                }

                var ifMatch = If.Match(t);
                if (ifMatch.Success)
                {
                    var condition = ifMatch.Groups["c"].Value.Trim();
                    if (ifMatch.Groups["is"].Success) condition += " " + ifMatch.Groups["is"].Value.Trim();
                    var decision = AddNode("decision", condition);
                    var frame = new Frame { Kind = "if", Decision = decision };
                    _frames.Push(frame);
                    _frontier = new List<(string, string?)> { (decision, Opt(ifMatch.Groups["y"])) };
                    return;
                }
                var elseIf = ElseIf.Match(t);
                if (elseIf.Success && TopIs("if"))
                {
                    var frame = _frames.Peek();
                    frame.Ends.AddRange(_frontier);
                    var condition = elseIf.Groups["c"].Value.Trim();
                    _frontier = new List<(string, string?)> { (frame.Decision!, null) };
                    var decision = AddNode("decision", condition);
                    frame.Decision = decision;
                    _frontier = new List<(string, string?)> { (decision, Opt(elseIf.Groups["y"])) };
                    return;
                }
                var elseMatch = Else.Match(t);
                if (elseMatch.Success && TopIs("if"))
                {
                    var frame = _frames.Peek();
                    frame.Ends.AddRange(_frontier);
                    frame.HasElse = true;
                    _frontier = new List<(string, string?)> { (frame.Decision!, Opt(elseMatch.Groups["n"])) };
                    return;
                }
                if (EndIf.IsMatch(t) && TopIs("if"))
                {
                    var frame = _frames.Pop();
                    frame.Ends.AddRange(_frontier);
                    if (!frame.HasElse) frame.Ends.Add((frame.Decision!, null));
                    _frontier = Distinct(frame.Ends);
                    return;
                }

                var switchMatch = Switch.Match(t);
                if (switchMatch.Success)
                {
                    var decision = AddNode("decision", switchMatch.Groups["c"].Value.Trim());
                    _frames.Push(new Frame { Kind = "switch", Decision = decision });
                    _frontier = new List<(string, string?)>();
                    return;
                }
                var caseMatch = Case.Match(t);
                if (caseMatch.Success && TopIs("switch"))
                {
                    var frame = _frames.Peek();
                    if (frame.CaseOpen) frame.Ends.AddRange(_frontier);
                    frame.CaseOpen = true;
                    _frontier = new List<(string, string?)> { (frame.Decision!, caseMatch.Groups["c"].Value.Trim()) };
                    return;
                }
                if (EndSwitch.IsMatch(t) && TopIs("switch"))
                {
                    var frame = _frames.Pop();
                    if (frame.CaseOpen) frame.Ends.AddRange(_frontier);
                    _frontier = Distinct(frame.Ends);
                    return;
                }

                var whileMatch = While.Match(t);
                if (whileMatch.Success)
                {
                    var decision = AddNode("decision", whileMatch.Groups["c"].Value.Trim());
                    _frames.Push(new Frame { Kind = "while", Decision = decision });
                    _frontier = new List<(string, string?)> { (decision, Opt(whileMatch.Groups["y"])) };
                    return;
                }
                var endWhile = EndWhile.Match(t);
                if (endWhile.Success && TopIs("while"))
                {
                    var frame = _frames.Pop();
                    foreach (var (from, label) in _frontier) _edges.Add((from, frame.Decision!, _pendingLabel ?? label));
                    _pendingLabel = null;
                    _frontier = new List<(string, string?)> { (frame.Decision!, Opt(endWhile.Groups["n"])) };
                    return;
                }

                var repeatWhile = RepeatWhile.Match(t);
                if (repeatWhile.Success && TopIs("repeat"))
                {
                    var frame = _frames.Pop();
                    var condition = repeatWhile.Groups["c"].Success ? repeatWhile.Groups["c"].Value.Trim() : "repeat?";
                    var decision = AddNode("decision", condition);
                    if (frame.RepeatStart != null) _edges.Add((decision, frame.RepeatStart, Opt(repeatWhile.Groups["y"])));
                    else _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "an empty repeat loop has no back edge.");
                    _frontier = new List<(string, string?)> { (decision, Opt(repeatWhile.Groups["n"])) };
                    return;
                }
                var repeat = Repeat.Match(t);
                if (repeat.Success && !t.StartsWith("repeat while", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("repeatwhile", StringComparison.OrdinalIgnoreCase))
                {
                    _frames.Push(new Frame { Kind = "repeat" });
                    if (repeat.Groups["action"].Success) AddNode("action", ReadAction(lines, ref i, repeat.Groups["action"].Value));
                    return;
                }
                if (Backward.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "'backward' actions are dropped.");
                    return;
                }

                if (Fork.IsMatch(t))
                {
                    _frames.Push(new Frame { Kind = "fork", Origin = _frontier.ToList() });
                    return;
                }
                if (ForkAgain.IsMatch(t) && TopIs("fork"))
                {
                    var frame = _frames.Peek();
                    frame.Ends.AddRange(_frontier);
                    _frontier = frame.Origin.ToList();
                    return;
                }
                if (EndFork.IsMatch(t) && TopIs("fork"))
                {
                    var frame = _frames.Pop();
                    frame.Ends.AddRange(_frontier);
                    _frontier = Distinct(frame.Ends);
                    return;
                }

                var lane = Lane.Match(t);
                if (lane.Success)
                {
                    var name = lane.Groups["name"].Value.Trim();
                    var existing = _containers.FirstOrDefault(c => c.IsLane && c.Title == name);
                    if (existing == null)
                    {
                        existing = new Container("lane" + (_containers.Count(c => c.IsLane) + 1).ToString(CultureInfo.InvariantCulture), name, null, true);
                        _containers.Add(existing);
                    }
                    _lane = existing.Id;
                    return;
                }
                if (EndGroup.IsMatch(t))
                {
                    if (_groupStack.Count > 0) _groupStack.RemoveAt(_groupStack.Count - 1);
                    return;
                }
                var partition = Partition.Match(t);
                if (partition.Success)
                {
                    var rawName = partition.Groups["name"].Value;
                    CleanTail(ref rawName, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    var parent = CurrentContainer;
                    var container = new Container("p" + (_containers.Count(c => !c.IsLane) + 1).ToString(CultureInfo.InvariantCulture),
                        PlantUmlLexer.Unquote(rawName), parent.Length == 0 ? null : parent, false);
                    _containers.Add(container);
                    _groupStack.Add(container.Id);
                    return;
                }

                if (NoteStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "notes are dropped in activity diagrams.");
                    if (!t.Contains(':'))
                    {
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) i++;
                        if (i + 1 < lines.Count) i++;
                    }
                    return;
                }
                if (Goto.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "goto/label are dropped.");
                    return;
                }

                _ctx.Unrecognized(line);
            }

            private bool TopIs(string kind) => _frames.Count > 0 && _frames.Peek().Kind == kind;

            private static string? Opt(Group group)
            {
                if (!group.Success) return null;
                var v = group.Value.Trim();
                return v.Length == 0 ? null : v;
            }

            private static List<(string Id, string? Label)> Distinct(List<(string Id, string? Label)> items)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var result = new List<(string, string?)>();
                foreach (var item in items)
                {
                    if (seen.Add(item.Id + "\u0001" + (item.Label ?? string.Empty))) result.Add(item);
                }
                return result;
            }

            private static readonly char[] Terminators = { ';', '|', '<', '>', '/', ']', '}' };

            /// <summary>Reads <c>:text;</c>, possibly over several lines; returns the label (lines joined with <c>\n</c>).</summary>
            private static string ReadAction(IReadOnlyList<PlantUmlLine> lines, ref int i, string first)
            {
                var text = first.Substring(1);
                var parts = new List<string>();
                var current = text;
                var guard = 0;
                while (true)
                {
                    var trimmed = current.TrimEnd();
                    if (trimmed.Length > 0 && Terminators.Contains(trimmed[^1]))
                    {
                        parts.Add(trimmed.Substring(0, trimmed.Length - 1));
                        break;
                    }
                    parts.Add(trimmed);
                    if (i + 1 >= lines.Count || ++guard > PlantUmlLexer.MaxStatements) break;
                    current = lines[++i].Text;
                }
                return string.Join("\\n", parts.Select(p => p.Trim()).Where(p => p.Length > 0));
            }
        }

        #endregion

        #region Use case / component

        private sealed class UseCaseConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private const string Elem = @"\[[^\]]+\]|\([^)]+\)|:[^:]+:|""[^""]+""|[\w.]+";
            private static readonly Regex Declaration = PlantUmlLexer.Create(
                @"^(?<kw>actor|usecase|component|node|database|cloud|artifact|frame|folder|storage|card|agent|stack|file|queue|boundary|control|entity|collections|interface|rectangle|package|hexagon|person|circle|label|port|portin|portout|action|process|business)\s*/?\s+(?<rest>.+?)\s*(?<brace>\{)?\s*$", I);
            private static readonly Regex InlineDecl = PlantUmlLexer.Create(@"^(?<elem>\[[^\]]+\]|\([^)]+\)|:[^:]+:)\s*(?:as\s+(?<alias>[\w.]+))?(?<tail>.*)$", I);
            private static readonly Regex Relation = PlantUmlLexer.Create(
                @"^(?<l>" + Elem + @")\s*(?<lh><\||[<*o#x}+^]|\(0\)?|0\)?)?(?<line>[-.=]+(?:\[[^\]]*\]|(?:up|down|left|right|u|d|l|r)(?=[-.=]))?[-.=]*)(?<rh>\|>|[>*o#x{+^]|\(0\)?|0\)?)?\s*(?<r>" + Elem + @")\s*(?::\s*(?<label>.*))?$");
            private static readonly Regex ContainerLine = PlantUmlLexer.Create(
                @"^(?<kw>package|rectangle|node|frame|folder|cloud|database|card|component|namespace|stack|storage|together)\b\s*(?<rest>.*?)\s*\{\s*$", I);

            private sealed record Node(string Id, string Shape, string Label, string? Container);
            private sealed record Group(string Id, string Title, string? Parent);

            private readonly Ctx _ctx;
            private readonly IdMap _ids = new("e");
            private readonly List<Node> _nodes = new();
            private readonly Dictionary<string, Node> _byId = new(StringComparer.Ordinal);
            private readonly List<Group> _groups = new();
            private readonly Dictionary<string, string> _groupByName = new(StringComparer.Ordinal);
            private readonly List<string?> _stack = new();
            private readonly List<string> _edges = new();
            private string _direction = "LR";
            private string? _title;

            public UseCaseConverter(Ctx ctx) => _ctx = ctx;

            private string? CurrentGroup
            {
                get
                {
                    for (var k = _stack.Count - 1; k >= 0; k--) if (_stack[k] != null) return _stack[k];
                    return null;
                }
            }

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    try
                    {
                        Handle(lines, ref i);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(lines[i].Number);
                    }
                }
                if (_nodes.Count == 0 && _groups.Count == 0) return null;
                var body = new List<string> { "flowchart " + _direction };
                foreach (var node in _nodes.Where(n => n.Container == null)) body.Add(Indent + NodeText(node));
                foreach (var group in _groups.Where(g => g.Parent == null)) EmitGroup(body, group, 0);
                foreach (var edge in _edges) body.Add(Indent + edge);
                return WithTitle(_title, body);
            }

            private void EmitGroup(List<string> body, Group group, int depth)
            {
                var pad = Pad(depth);
                body.Add($"{pad}subgraph {group.Id}[\"{PlantUmlLexer.ToMermaidText(group.Title)}\"]");
                foreach (var node in _nodes.Where(n => n.Container == group.Id)) body.Add(pad + Indent + NodeText(node));
                foreach (var child in _groups.Where(g => g.Parent == group.Id)) EmitGroup(body, child, depth + 1);
                body.Add(pad + "end");
            }

            private static string NodeText(Node node)
            {
                var label = PlantUmlLexer.ToMermaidText(node.Label);
                return node.Shape switch
                {
                    "actor" => $"{node.Id}((\"{label}\"))",
                    "usecase" => $"{node.Id}([\"{label}\"])",
                    "database" => $"{node.Id}[(\"{label}\")]",
                    "interface" => $"{node.Id}((\"{label}\"))",
                    _ => $"{node.Id}[\"{label}\"]"
                };
            }

            private static string ShapeOf(string kw) => kw.ToLowerInvariant() switch
            {
                "actor" or "person" or "business" => "actor",
                "usecase" => "usecase",
                "database" => "database",
                "interface" or "circle" => "interface",
                _ => "component"
            };

            private string Define(string code, string label, string shape)
            {
                var name = PlantUmlLexer.Unquote(code);
                if (_groupByName.TryGetValue(name, out var groupId)) return groupId;
                var id = _ids.Get(name, out var created);
                var display = PlantUmlLexer.Unquote(label);
                if (created || !_byId.ContainsKey(id))
                {
                    var node = new Node(id, shape, display, CurrentGroup);
                    _nodes.Add(node);
                    _byId[id] = node;
                    if (display != name) _ids.Alias(display, id);
                }
                return id;
            }

            /// <summary>An element token: <c>[C]</c>, <c>(U)</c>, <c>:A:</c>, <c>"x"</c> or a name (existing alias or new component).</summary>
            private string Resolve(string token)
            {
                var t = token.Trim();
                if (t.StartsWith("[", StringComparison.Ordinal)) return ResolveInline(t.Substring(1, t.Length - 2).Trim(), "component");
                if (t.StartsWith("(", StringComparison.Ordinal)) return ResolveInline(t.Substring(1, t.Length - 2).Trim(), "usecase");
                if (t.StartsWith(":", StringComparison.Ordinal)) return ResolveInline(t.Substring(1, t.Length - 2).Trim(), "actor");
                var name = PlantUmlLexer.Unquote(t);
                if (_groupByName.TryGetValue(name, out var groupId)) return groupId;
                if (_ids.TryGet(name, out var id)) return id;
                return Define(name, name, "component");
            }

            private string ResolveInline(string name, string shape)
            {
                if (_groupByName.TryGetValue(name, out var groupId)) return groupId;
                return _ids.TryGet(name, out var id) ? id : Define(name, name, shape);
            }

            private void Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success) { _title = title.Groups["t"].Value; return; }
                var direction = DirectionLine.Match(t);
                if (direction.Success)
                {
                    _direction = direction.Groups["d"].Value.StartsWith("left", StringComparison.OrdinalIgnoreCase) ? "LR" : "TD";
                    return;
                }
                if (t == "}")
                {
                    if (_stack.Count > 0) _stack.RemoveAt(_stack.Count - 1);
                    return;
                }
                if (NoteStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "notes are dropped.");
                    if (!t.Contains(':') && !Regex.IsMatch(t, @"^note\s+""", RegexOptions.IgnoreCase, PlantUmlLexer.RegexTimeout))
                    {
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) i++;
                        if (i + 1 < lines.Count) i++;
                    }
                    return;
                }

                var container = ContainerLine.Match(t);
                if (container.Success)
                {
                    var kw = container.Groups["kw"].Value.ToLowerInvariant();
                    if (kw == "together")
                    {
                        _stack.Add(null);
                        return;
                    }
                    var rest = container.Groups["rest"].Value;
                    if (!TryParseNamed(rest, out var code, out var label, out var tail)) { code = label = rest.Length == 0 ? kw : rest; tail = string.Empty; }
                    CleanTail(ref tail, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    var name = PlantUmlLexer.Unquote(code);
                    var id = PlantUmlLexer.IsSimpleId(name) && !_ids.TryGet(name, out _) && !_groupByName.ContainsValue(name) ? name : "g" + (_groups.Count + 1).ToString(CultureInfo.InvariantCulture);
                    _ids.Reserve(id);
                    var group = new Group(id, PlantUmlLexer.Unquote(label), CurrentGroup);
                    _groups.Add(group);
                    _groupByName[name] = id;
                    _stack.Add(id);
                    return;
                }

                var decl = Declaration.Match(t);
                if (decl.Success && !Relation.IsMatch(t))
                {
                    var kw = decl.Groups["kw"].Value;
                    var rest = decl.Groups["rest"].Value.Trim();
                    // "component [Label] as C", "usecase (Label) as U", "actor :Label: as A"
                    var bracketed = Regex.Match(rest, @"^(?:\[(?<l>[^\]]+)\]|\((?<l>[^)]+)\)|:(?<l>[^:]+):)\s*(?:as\s+(?<c>[\w.]+))?(?<tail>.*)$", RegexOptions.None, PlantUmlLexer.RegexTimeout);
                    string code, label, tail;
                    if (bracketed.Success)
                    {
                        label = bracketed.Groups["l"].Value.Trim();
                        code = bracketed.Groups["c"].Success ? bracketed.Groups["c"].Value : label;
                        tail = bracketed.Groups["tail"].Value;
                    }
                    else if (!TryParseNamed(rest, out code, out label, out tail))
                    {
                        _ctx.Unrecognized(line);
                        return;
                    }
                    var stereos = CleanTail(ref tail, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    if (stereos.Count > 0) _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "stereotypes are dropped.");
                    Define(code, label, ShapeOf(kw));
                    if (decl.Groups["brace"].Success) _stack.Add(null);
                    return;
                }

                var relation = Relation.Match(t);
                if (relation.Success)
                {
                    AddEdge(relation, line);
                    return;
                }

                var inline = InlineDecl.Match(t);
                if (inline.Success)
                {
                    var elem = inline.Groups["elem"].Value;
                    var shape = elem[0] switch { '[' => "component", '(' => "usecase", _ => "actor" };
                    var label = elem.Substring(1, elem.Length - 2).Trim();
                    var code = inline.Groups["alias"].Success ? inline.Groups["alias"].Value : label;
                    Define(code, label, shape);
                    return;
                }

                _ctx.Unrecognized(line);
            }

            private void AddEdge(Match m, PlantUmlLine line)
            {
                var from = Resolve(m.Groups["l"].Value);
                var to = Resolve(m.Groups["r"].Value);
                var lineToken = m.Groups["line"].Value;
                if (lineToken.Contains('[')) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "link styles are dropped.");
                var core = Regex.Replace(lineToken, @"\[[^\]]*\]|up|down|left|right|[udlr]", string.Empty, RegexOptions.None, PlantUmlLexer.RegexTimeout);
                var dotted = core.Contains('.');
                var lh = m.Groups["lh"].Value;
                var rh = m.Groups["rh"].Value;
                var leftArrow = lh.Length > 0;
                var rightArrow = rh.Length > 0;
                if ((leftArrow && lh is not ("<" or "<|")) || (rightArrow && rh is not (">" or "|>")))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "this arrow head became a plain arrow.");
                }
                string arrow;
                if (leftArrow && rightArrow) arrow = dotted ? "<-.->" : "<-->";
                else if (leftArrow)
                {
                    (from, to) = (to, from);
                    arrow = dotted ? "-.->" : "-->";
                }
                else if (rightArrow) arrow = dotted ? "-.->" : "-->";
                else arrow = dotted ? "-.-" : "---";
                var label = m.Groups["label"].Success ? m.Groups["label"].Value.Trim().Trim('<', '>').Trim() : string.Empty;
                var labelText = label.Length == 0 ? string.Empty : "|" + PlantUmlLexer.ToMermaidText(label).Replace("|", "#124;", StringComparison.Ordinal) + "|";
                _edges.Add($"{from} {arrow}{labelText} {to}");
            }
        }

        #endregion

        #region State

        private sealed class StateConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private const string StateRef = @"\[\*\]|\[H\*?\]|""[^""]+""|[\w.]+(?:\[H\*?\])?";
            private static readonly Regex Transition = PlantUmlLexer.Create(
                @"^(?<a>" + StateRef + @")\s*(?<lh><)?(?<line>-+(?:\[[^\]]*\]|(?:up|down|left|right|u|d|l|r)(?=-))?-*)(?<rh>>)?\s*(?<b>" + StateRef + @")\s*(?::\s*(?<label>.*))?$");
            private static readonly Regex StateDecl = PlantUmlLexer.Create(@"^state\s+(?<rest>.+?)\s*(?<brace>\{)?\s*$", I);
            private static readonly Regex Description = PlantUmlLexer.Create(@"^(?<id>""[^""]+""|[\w.]+)\s*:\s*(?<d>.*)$");
            private static readonly Regex NoteOf = PlantUmlLexer.Create(@"^note\s+(?<pos>left|right|top|bottom)\s+of\s+(?<target>""[^""]+""|[\w.]+)\s*(?:#\w+\s*)?(?::\s*(?<text>.*))?$", I);

            private readonly Ctx _ctx;
            private readonly IdMap _ids = new("s");
            private readonly List<string> _out = new();
            private readonly HashSet<string> _declared = new(StringComparer.Ordinal);
            private int _depth;
            private string? _title;
            private string? _direction;
            private int _statements;

            public StateConverter(Ctx ctx) => _ctx = ctx;

            private string Id(string raw)
            {
                var name = PlantUmlLexer.Unquote(raw);
                var id = _ids.Get(name, out var created);
                if (created && id != name && _declared.Add(id)) _out.Add(Pad(_depth) + $"state \"{name.Replace("\"", "'", StringComparison.Ordinal)}\" as {id}");
                return id;
            }

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    try
                    {
                        Handle(lines, ref i);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(lines[i].Number);
                    }
                }
                while (_depth > 0)
                {
                    _depth--;
                    _out.Add(Pad(_depth) + "}");
                }
                if (_statements == 0) return null;
                var body = new List<string> { "stateDiagram-v2" };
                if (_direction != null) body.Add(Indent + "direction " + _direction);
                body.AddRange(_out);
                return WithTitle(_title, body);
            }

            private void Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success) { _title = title.Groups["t"].Value; return; }
                var direction = DirectionLine.Match(t);
                if (direction.Success)
                {
                    _direction = direction.Groups["d"].Value.StartsWith("left", StringComparison.OrdinalIgnoreCase) ? "LR" : "TB";
                    return;
                }
                if (t == "}")
                {
                    if (_depth > 0)
                    {
                        _depth--;
                        _out.Add(Pad(_depth) + "}");
                    }
                    return;
                }
                if (t == "--" || t == "||")
                {
                    if (_depth == 0)
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "a concurrency separator outside a composite state was dropped.");
                        return;
                    }
                    _out.Add(Pad(_depth - 1) + "--");
                    return;
                }

                var noteOf = NoteOf.Match(t);
                if (noteOf.Success)
                {
                    var pos = noteOf.Groups["pos"].Value.ToLowerInvariant();
                    if (pos is "top" or "bottom")
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, $"'note {pos}' became 'note right'.");
                        pos = "right";
                    }
                    var target = Id(noteOf.Groups["target"].Value);
                    if (noteOf.Groups["text"].Success)
                    {
                        _out.Add(Pad(_depth) + $"note {pos} of {target} : {noteOf.Groups["text"].Value.Trim()}");
                    }
                    else
                    {
                        _out.Add(Pad(_depth) + $"note {pos} of {target}");
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) _out.Add(Pad(_depth + 1) + lines[++i].Text);
                        if (i + 1 < lines.Count) i++;
                        _out.Add(Pad(_depth) + "end note");
                    }
                    _statements++;
                    return;
                }
                if (NoteStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "floating notes and notes on links are dropped.");
                    if (!t.Contains(':') && !Regex.IsMatch(t, @"^note\s+""", RegexOptions.IgnoreCase, PlantUmlLexer.RegexTimeout))
                    {
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) i++;
                        if (i + 1 < lines.Count) i++;
                    }
                    return;
                }

                var decl = StateDecl.Match(t);
                if (decl.Success)
                {
                    DeclareState(decl, line);
                    return;
                }

                var transition = Transition.Match(t);
                if (transition.Success)
                {
                    var a = transition.Groups["a"].Value;
                    var b = transition.Groups["b"].Value;
                    if (a.Contains("[H", StringComparison.Ordinal) || b.Contains("[H", StringComparison.Ordinal))
                    {
                        _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "history states ([H]) have no Mermaid equivalent.");
                        return;
                    }
                    var lineToken = transition.Groups["line"].Value;
                    if (lineToken.Contains('[')) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "arrow styles are dropped.");
                    var from = a == "[*]" ? "[*]" : Id(a);
                    var to = b == "[*]" ? "[*]" : Id(b);
                    if (transition.Groups["lh"].Success && !transition.Groups["rh"].Success) (from, to) = (to, from);
                    var label = transition.Groups["label"].Success ? transition.Groups["label"].Value.Trim().Replace("\\n", "<br/>", StringComparison.Ordinal) : string.Empty;
                    _out.Add(Pad(_depth) + $"{from} --> {to}" + (label.Length > 0 ? " : " + label : string.Empty));
                    _statements++;
                    return;
                }

                var description = Description.Match(t);
                if (description.Success)
                {
                    var id = Id(description.Groups["id"].Value);
                    var d = description.Groups["d"].Value.Trim().Replace("\\n", "<br/>", StringComparison.Ordinal);
                    _out.Add(Pad(_depth) + (d.Length > 0 ? $"{id} : {d}" : id));
                    _statements++;
                    return;
                }

                _ctx.Unrecognized(line);
            }

            private void DeclareState(Match decl, PlantUmlLine line)
            {
                var rest = decl.Groups["rest"].Value.Trim();
                string? description = null;
                if (!rest.StartsWith("\"", StringComparison.Ordinal) || rest.IndexOf('"', 1) > 0)
                {
                    // "state X : desc" (the colon outside quotes)
                    var colon = IndexOutsideQuotes(rest, ':');
                    if (colon > 0)
                    {
                        description = rest.Substring(colon + 1).Trim();
                        rest = rest.Substring(0, colon).Trim();
                    }
                }
                if (!TryParseNamed(rest, out var code, out var label, out var tail))
                {
                    _ctx.Unrecognized(line);
                    return;
                }
                var stereos = CleanTail(ref tail, out var color);
                if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                var name = PlantUmlLexer.Unquote(code);
                var display = PlantUmlLexer.Unquote(label);
                string id;
                if (_ids.TryGet(name, out var existing))
                {
                    id = existing;
                }
                else
                {
                    id = _ids.Get(name);
                    if (display != name) _ids.Alias(display, id);
                }
                if (display != id && _declared.Add(id)) _out.Add(Pad(_depth) + $"state \"{display.Replace("\"", "'", StringComparison.Ordinal)}\" as {id}");
                else if (display == id) _declared.Add(id);

                var stereo = stereos.Select(s => s.ToLowerInvariant()).FirstOrDefault();
                if (stereo is "choice" or "fork" or "join")
                {
                    _out.Add(Pad(_depth) + $"state {id} <<{stereo}>>");
                }
                else if (stereo != null)
                {
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, $"<<{stereo}>> became a plain state.");
                    if (!decl.Groups["brace"].Success && description == null && display == id) _out.Add(Pad(_depth) + id);
                }
                else if (!decl.Groups["brace"].Success && description == null && display == id)
                {
                    _out.Add(Pad(_depth) + id);
                }
                if (description != null && description.Length > 0) _out.Add(Pad(_depth) + $"{id} : {description.Replace("\\n", "<br/>", StringComparison.Ordinal)}");
                if (decl.Groups["brace"].Success)
                {
                    _out.Add(Pad(_depth) + $"state {id} {{");
                    _depth++;
                }
                _statements++;
            }

            private static int IndexOutsideQuotes(string text, char c)
            {
                var inQuote = false;
                for (var k = 0; k < text.Length; k++)
                {
                    if (text[k] == '"') inQuote = !inQuote;
                    else if (!inQuote && text[k] == c) return k;
                }
                return -1;
            }
        }

        #endregion

        #region ER

        private sealed class ErConverter
        {
            private static readonly RegexOptions I = RegexOptions.IgnoreCase;
            private static readonly Regex EntityDecl = PlantUmlLexer.Create(@"^(?<kw>entity|table|class|object)\s+(?<rest>.+?)\s*(?<brace>\{)?\s*(?<close>\})?$", I);
            private static readonly Regex Relation = PlantUmlLexer.Create(
                @"^(?<l>""[^""]+""|[\w.]+)\s*(?<lc>\|o|\|\||\}o|\}\||\||\})?(?<line>[-.]+(?:\[[^\]]*\]|(?:up|down|left|right|u|d|l|r)(?=[-.]))?[-.]*)(?<rc>o\||\|\||o\{|\|\{|\||\{)?\s*(?<r>""[^""]+""|[\w.]+)\s*(?::\s*(?<label>.*))?$");
            private static readonly Regex Field = PlantUmlLexer.Create(@"^(?<mand>\*)?\s*(?<name>[^:<]+?)\s*(?::\s*(?<type>[^<]+?))?\s*(?<keys>(?:<<\s*[^>]*>>\s*)*)$");
            private static readonly Regex Separator = PlantUmlLexer.Create(@"^(?:--+|\.\.+|==+|__+)(?:.*(?:--|\.\.|==|__))?$");
            private static readonly Regex Key = PlantUmlLexer.Create(@"<<\s*(?<k>[^>]*?)\s*>>");
            private static readonly Regex PackageStart = PlantUmlLexer.Create(@"^(?:package|namespace|rectangle|frame|together)\b.*\{\s*$", I);

            private sealed class Entity
            {
                public string Id = string.Empty;
                public string? Label;
                public readonly List<string> Attributes = new();
                public bool Explicit;
            }

            private readonly Ctx _ctx;
            private readonly IdMap _ids = new("E");
            private readonly List<Entity> _entities = new();
            private readonly Dictionary<string, Entity> _byId = new(StringComparer.Ordinal);
            private readonly List<string> _relations = new();
            private int _packages;
            private string? _title;

            public ErConverter(Ctx ctx) => _ctx = ctx;

            private Entity See(string raw)
            {
                var name = PlantUmlLexer.Unquote(raw);
                var key = name.Replace(".", "_", StringComparison.Ordinal);
                if (!_ids.TryGet(name, out var id))
                {
                    id = PlantUmlLexer.IsSimpleId(key) ? _ids.Get(key) : _ids.Get(name);
                    _ids.Alias(name, id);
                }
                if (!_byId.TryGetValue(id, out var entity))
                {
                    entity = new Entity { Id = id, Label = id != name ? name : null };
                    _byId[id] = entity;
                    _entities.Add(entity);
                }
                return entity;
            }

            public List<string>? Convert(IReadOnlyList<PlantUmlLine> lines)
            {
                for (var i = 0; i < lines.Count; i++)
                {
                    try
                    {
                        Handle(lines, ref i);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        _ctx.Timeout(lines[i].Number);
                    }
                }
                if (_entities.Count == 0) return null;
                var body = new List<string> { "erDiagram" };
                foreach (var entity in _entities)
                {
                    var head = entity.Label != null ? $"{entity.Id}[\"{entity.Label.Replace("\"", "'", StringComparison.Ordinal)}\"]" : entity.Id;
                    if (entity.Attributes.Count == 0)
                    {
                        if (entity.Explicit || entity.Label != null) body.Add(Indent + head);
                        continue;
                    }
                    body.Add(Indent + head + " {");
                    foreach (var attribute in entity.Attributes) body.Add(Indent + Indent + attribute);
                    body.Add(Indent + "}");
                }
                foreach (var relation in _relations) body.Add(Indent + relation);
                return WithTitle(_title, body);
            }

            private void Handle(IReadOnlyList<PlantUmlLine> lines, ref int i)
            {
                var line = lines[i];
                var t = line.Text;

                var title = TitleLine.Match(t);
                if (title.Success) { _title = title.Groups["t"].Value; return; }
                if (DirectionLine.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "the layout direction was dropped.");
                    return;
                }
                if (PackageStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "packages are dropped in ER diagrams.");
                    _packages++;
                    return;
                }
                if (t == "}")
                {
                    if (_packages > 0) _packages--;
                    return;
                }
                if (NoteStart.IsMatch(t))
                {
                    _ctx.Warn(PlantUmlWarningCodes.Dropped, line.Number, "notes are dropped in ER diagrams.");
                    if (!t.Contains(':') && !Regex.IsMatch(t, @"^note\s+""", RegexOptions.IgnoreCase, PlantUmlLexer.RegexTimeout))
                    {
                        while (i + 1 < lines.Count && !NoteEnd.IsMatch(lines[i + 1].Text)) i++;
                        if (i + 1 < lines.Count) i++;
                    }
                    return;
                }

                var decl = EntityDecl.Match(t);
                if (decl.Success)
                {
                    if (!TryParseNamed(decl.Groups["rest"].Value, out var code, out var label, out var tail))
                    {
                        _ctx.Unrecognized(line);
                        return;
                    }
                    var stereos = CleanTail(ref tail, out var color);
                    if (color) _ctx.Warn(PlantUmlWarningCodes.Styling, line.Number, "colours are dropped.");
                    if (stereos.Count > 0) _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "stereotypes are dropped.");
                    var entity = See(code);
                    entity.Explicit = true;
                    var display = PlantUmlLexer.Unquote(label);
                    if (display != entity.Id && display != PlantUmlLexer.Unquote(code)) entity.Label = display;
                    if (decl.Groups["brace"].Success && !decl.Groups["close"].Success)
                    {
                        while (i + 1 < lines.Count)
                        {
                            var next = lines[++i];
                            if (next.Text.StartsWith("}", StringComparison.Ordinal)) break;
                            if (Separator.IsMatch(next.Text)) continue;
                            var attribute = ConvertField(next);
                            if (attribute != null) entity.Attributes.Add(attribute);
                        }
                    }
                    return;
                }

                var relation = Relation.Match(t);
                if (relation.Success && (relation.Groups["lc"].Success || relation.Groups["rc"].Success))
                {
                    AddRelation(relation, line);
                    return;
                }

                _ctx.Unrecognized(line);
            }

            private string? ConvertField(PlantUmlLine line)
            {
                var m = Field.Match(line.Text);
                if (!m.Success)
                {
                    _ctx.Unrecognized(line);
                    return null;
                }
                var name = SafeToken(m.Groups["name"].Value);
                string type;
                if (m.Groups["type"].Success && m.Groups["type"].Value.Trim().Length > 0)
                {
                    type = SafeToken(m.Groups["type"].Value);
                }
                else
                {
                    type = "string";
                    _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, $"'{name}' has no type; 'string' was used.");
                }
                var keys = new List<string>();
                foreach (Match k in Key.Matches(m.Groups["keys"].Value))
                {
                    var key = k.Groups["k"].Value.Trim().ToUpperInvariant();
                    var mapped = key switch { "PK" or "PRIMARY KEY" => "PK", "FK" or "FOREIGN KEY" => "FK", "UK" or "UNIQUE" or "UQ" => "UK", _ => null };
                    if (mapped != null && !keys.Contains(mapped)) keys.Add(mapped);
                }
                return type + " " + name + (keys.Count > 0 ? " " + string.Join(", ", keys) : string.Empty);
            }

            private static string SafeToken(string value)
            {
                var sb = new StringBuilder();
                foreach (var c in value.Trim())
                {
                    if (char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '(' or ')' or '[' or ']') sb.Append(c);
                    else sb.Append('_');
                }
                var s = sb.ToString().Trim('_');
                if (s.Length == 0) return "field";
                if (char.IsAsciiDigit(s[0]) || s[0] == '-' || s[0] == '(' || s[0] == '[') s = "_" + s;
                return s;
            }

            private void AddRelation(Match m, PlantUmlLine line)
            {
                var left = See(m.Groups["l"].Value);
                var right = See(m.Groups["r"].Value);
                var lineToken = Regex.Replace(m.Groups["line"].Value, @"\[[^\]]*\]|up|down|left|right|[udlr]", string.Empty, RegexOptions.None, PlantUmlLexer.RegexTimeout);
                var dotted = lineToken.Contains('.');
                var lc = m.Groups["lc"].Success ? m.Groups["lc"].Value : string.Empty;
                var rc = m.Groups["rc"].Success ? m.Groups["rc"].Value : string.Empty;
                var approx = false;
                string L(string s) { switch (s) { case "|o": case "||": case "}o": case "}|": return s; case "|": approx = true; return "||"; case "}": approx = true; return "}|"; default: approx = true; return "||"; } }
                string R(string s) { switch (s) { case "o|": case "||": case "o{": case "|{": return s; case "|": approx = true; return "||"; case "{": approx = true; return "|{"; default: approx = true; return "||"; } }
                var symbol = L(lc) + (dotted ? ".." : "--") + R(rc);
                if (approx) _ctx.Warn(PlantUmlWarningCodes.Approximated, line.Number, "an incomplete cardinality became 'exactly one'.");
                var label = m.Groups["label"].Success ? m.Groups["label"].Value.Trim().Trim('<', '>').Trim().Replace("\"", "'", StringComparison.Ordinal) : string.Empty;
                _relations.Add($"{left.Id} {symbol} {right.Id} : \"{label}\"");
            }
        }

        #endregion
    }
}
