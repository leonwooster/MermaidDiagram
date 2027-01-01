using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace MermaidDiagramApp.Services;

internal enum CodeTypeKind { Class, Interface, Record, Struct, Enum, TypeAlias }

internal enum CodeMemberKind { Field, Property, Method, EnumValue }

/// <summary>A member as written: <paramref name="Visibility"/> is the Mermaid marker (+ - # ~), or '\0' for enum values.</summary>
internal sealed record ParsedMember(char Visibility, string Name, string? Type, CodeMemberKind Kind, string? Parameters = null);

/// <summary>A base type by simple name. <paramref name="IsImplements"/>: true/false when the syntax says so (TS), null when unknown (C#, Python).</summary>
internal sealed record ParsedBase(string Name, bool? IsImplements);

/// <summary>A type declaration found in one file.</summary>
internal sealed class ParsedType
{
    public string Language { get; init; } = string.Empty;
    public string File { get; init; } = string.Empty;
    public string Namespace { get; init; } = string.Empty;
    /// <summary>Nested types are "Outer.Inner"; the namespace is not included.</summary>
    public string FullName { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public CodeTypeKind Kind { get; set; }
    public bool IsAbstract { get; set; }
    public bool IsPartial { get; init; }
    public List<string> GenericParameters { get; } = new();
    public List<ParsedBase> Bases { get; } = new();
    public List<ParsedMember> Members { get; } = new();
}

internal enum TypeRelationKind { Inheritance, Realization, Association, CollectionAssociation }

/// <summary>One drawable type: a scanned declaration (partials merged) or an external base type.</summary>
internal sealed class TypeNode
{
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public CodeTypeKind Kind { get; init; }
    public bool IsAbstract { get; init; }
    public bool IsExternal { get; init; }
    public string Language { get; init; } = string.Empty;
    public IReadOnlyList<string> GenericParameters { get; init; } = Array.Empty<string>();
    public IReadOnlyList<ParsedMember> Members { get; init; } = Array.Empty<ParsedMember>();
}

/// <summary>A relation between two <see cref="TypeNode"/> keys; for inheritance <paramref name="From"/> is the base.</summary>
internal sealed record TypeRelation(string From, string To, TypeRelationKind Kind, string? Label);

/// <summary>Every type across the scan with resolved relations.</summary>
internal sealed class TypeModel
{
    public List<TypeNode> Types { get; } = new();
    public List<TypeNode> ExternalTypes { get; } = new();
    public List<TypeRelation> Relations { get; } = new();
    public int InheritanceCount => Relations.Count(r => r.Kind is TypeRelationKind.Inheritance or TypeRelationKind.Realization);
}

/// <summary>
/// Comment- and string-blanking lexers. Each returns text of the same length where comments and
/// literal contents are spaces (line breaks kept, string delimiters kept), so parsers can run
/// regexes on code only and still map positions back to the original text.
/// </summary>
internal static class CodebaseLexers
{
    /// <summary>C#: //, /* */, "…" with escapes, @"…" (""), $"…{hole}…", $@/@$, raw """…""" (any $ count), 'c'.</summary>
    public static string BlankCSharp(string text)
    {
        var chars = text.ToCharArray();
        ScanCSharpCode(text, chars, 0, untilCloseBrace: false);
        return new string(chars);
    }

    /// <summary>JS/TS: //, /* */, '…', "…", `…${hole}…` (nested), and regex literals (heuristic).</summary>
    public static string BlankJavaScript(string text)
    {
        var chars = text.ToCharArray();
        ScanJavaScriptCode(text, chars, 0, untilCloseBrace: false);
        return new string(chars);
    }

    /// <summary>Python: # comments, '…', "…", triple-quoted strings and r/b/f/u prefixes.</summary>
    public static string BlankPython(string text)
    {
        var chars = text.ToCharArray();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == '#')
            {
                i = BlankToLineEnd(text, chars, i);
            }
            else if (c == '"' || c == '\'')
            {
                i = SkipPythonString(text, chars, i);
            }
            else if (IsPythonStringPrefixStart(text, i, out var quoteIndex))
            {
                i = SkipPythonString(text, chars, quoteIndex);
            }
            else
            {
                i++;
            }
        }

        return new string(chars);
    }

    /// <summary>SQL: -- and /* */ comments, '…' ('' escape) and $tag$…$tag$ bodies. Quoted identifiers ("x", `x`, [x]) are kept.</summary>
    public static string BlankSql(string text)
    {
        var chars = text.ToCharArray();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                i = BlankToLineEnd(text, chars, i);
            }
            else if (c == '/' && next == '*')
            {
                i = BlankBlockComment(text, chars, i);
            }
            else if (c == '\'')
            {
                var k = i + 1;
                while (k < text.Length)
                {
                    if (text[k] == '\'')
                    {
                        if (k + 1 < text.Length && text[k + 1] == '\'') { k += 2; continue; }
                        break;
                    }

                    k++;
                }

                Blank(chars, i + 1, k);
                i = System.Math.Min(k + 1, text.Length);
            }
            else if (c is '"' or '`' or '[')
            {
                var close = c == '[' ? ']' : c;
                var k = text.IndexOf(close, i + 1);
                i = k < 0 ? text.Length : k + 1;
            }
            else if (c == '$' && TryReadDollarTag(text, i, out var tag))
            {
                var end = text.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                var stop = end < 0 ? text.Length : end;
                Blank(chars, i + tag.Length, stop);
                i = end < 0 ? text.Length : end + tag.Length;
            }
            else
            {
                i++;
            }
        }

        return new string(chars);
    }

    /// <summary>Prisma (and other C-like formats): //, /* */ and "…" with backslash escapes.</summary>
    public static string BlankCLike(string text)
    {
        var chars = text.ToCharArray();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') i = BlankToLineEnd(text, chars, i);
            else if (c == '/' && next == '*') i = BlankBlockComment(text, chars, i);
            else if (c == '"') i = SkipQuoted(text, chars, i, '"');
            else i++;
        }

        return new string(chars);
    }

    /// <summary>Matching '}' index for every '{' (-1 when unbalanced); other positions are -1.</summary>
    public static int[] MatchBraces(string blanked)
    {
        var match = new int[blanked.Length];
        Array.Fill(match, -1);
        var stack = new Stack<int>();
        for (var i = 0; i < blanked.Length; i++)
        {
            if (blanked[i] == '{') stack.Push(i);
            else if (blanked[i] == '}' && stack.Count > 0) match[stack.Pop()] = i;
        }

        return match;
    }

    internal static void Blank(char[] chars, int start, int endExclusive)
    {
        var end = System.Math.Min(endExclusive, chars.Length);
        for (var k = System.Math.Max(0, start); k < end; k++)
        {
            if (chars[k] != '\n' && chars[k] != '\r') chars[k] = ' ';
        }
    }

    private static int BlankToLineEnd(string text, char[] chars, int start)
    {
        var end = text.IndexOf('\n', start);
        if (end < 0) end = text.Length;
        Blank(chars, start, end);
        return end;
    }

    private static int BlankBlockComment(string text, char[] chars, int start)
    {
        var close = text.IndexOf("*/", start + 2, StringComparison.Ordinal);
        var end = close < 0 ? text.Length : close + 2;
        Blank(chars, start, end);
        return end;
    }

    /// <summary>A "…" or '…' literal with backslash escapes that ends at the quote or the line end.</summary>
    private static int SkipQuoted(string text, char[] chars, int start, char quote)
    {
        var k = start + 1;
        while (k < text.Length && text[k] != quote && text[k] != '\n')
        {
            if (text[k] == '\\') k++;
            k++;
        }

        k = System.Math.Min(k, text.Length);
        Blank(chars, start + 1, k);
        return k < text.Length && text[k] == quote ? k + 1 : k;
    }

    private static int ScanCSharpCode(string text, char[] chars, int i, bool untilCloseBrace)
    {
        var depth = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') { i = BlankToLineEnd(text, chars, i); continue; }
            if (c == '/' && next == '*') { i = BlankBlockComment(text, chars, i); continue; }
            if (c == '"' || ((c == '$' || c == '@') && IsCSharpStringStart(text, i))) { i = SkipCSharpString(text, chars, i); continue; }
            if (c == '\'') { i = SkipQuoted(text, chars, i, '\''); continue; }
            if (untilCloseBrace)
            {
                if (c == '{') depth++;
                else if (c == '}')
                {
                    if (depth == 0) return i;
                    depth--;
                }
            }

            i++;
        }

        return i;
    }

    private static bool IsCSharpStringStart(string text, int i)
    {
        var j = i;
        while (j < text.Length && (text[j] == '$' || text[j] == '@') && j - i < 4) j++;
        return j > i && j < text.Length && text[j] == '"';
    }

    private static int SkipCSharpString(string text, char[] chars, int start)
    {
        var n = text.Length;
        var j = start;
        var dollars = 0;
        var verbatim = false;
        while (j < n && (text[j] == '$' || text[j] == '@'))
        {
            if (text[j] == '$') dollars++;
            else verbatim = true;
            j++;
        }

        var quotes = 0;
        while (j + quotes < n && text[j + quotes] == '"') quotes++;

        if (!verbatim && quotes >= 3)
        {
            // Raw string literal: ends at a run of at least as many quotes.
            var contentStart = j + quotes;
            var k = contentStart;
            while (k < n)
            {
                if (text[k] != '"') { k++; continue; }
                var run = 0;
                while (k + run < n && text[k + run] == '"') run++;
                if (run >= quotes)
                {
                    Blank(chars, contentStart, k);
                    return k + run;
                }

                k += run;
            }

            Blank(chars, contentStart, n);
            return n;
        }

        if (!verbatim && quotes == 2) return j + 2; // ""

        var p = j + 1;
        while (p < n)
        {
            var c = text[p];
            if (verbatim)
            {
                if (c == '"')
                {
                    if (p + 1 < n && text[p + 1] == '"') { p += 2; continue; }
                    break;
                }
            }
            else
            {
                if (c == '\\') { p += 2; continue; }
                if (c == '"' || c == '\n') break;
            }

            if (dollars > 0 && c == '{')
            {
                if (p + 1 < n && text[p + 1] == '{') { p += 2; continue; }
                p = ScanCSharpCode(text, chars, p + 1, untilCloseBrace: true);
                if (p < n) p++;
                continue;
            }

            p++;
        }

        p = System.Math.Min(p, n);
        Blank(chars, j + 1, p);
        return p < n && text[p] == '"' ? p + 1 : p;
    }

    private static int ScanJavaScriptCode(string text, char[] chars, int i, bool untilCloseBrace)
    {
        var depth = 0;
        var previous = '\0';
        var previousWordEnd = -1;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            if (c == '/' && next == '/') { i = BlankToLineEnd(text, chars, i); continue; }
            if (c == '/' && next == '*') { i = BlankBlockComment(text, chars, i); continue; }
            if (c == '"' || c == '\'') { i = SkipQuoted(text, chars, i, c); previous = c; continue; }
            if (c == '`') { i = SkipTemplate(text, chars, i); previous = '`'; continue; }
            if (c == '/' && IsRegexContext(text, previous, previousWordEnd))
            {
                var k = i + 1;
                var inClass = false;
                while (k < text.Length && text[k] != '\n')
                {
                    if (text[k] == '\\') { k += 2; continue; }
                    if (text[k] == '[') inClass = true;
                    else if (text[k] == ']') inClass = false;
                    else if (text[k] == '/' && !inClass) break;
                    k++;
                }

                if (k < text.Length && text[k] == '/')
                {
                    Blank(chars, i + 1, k);
                    i = k + 1;
                    previous = '/';
                    continue;
                }
            }

            if (untilCloseBrace)
            {
                if (c == '{') depth++;
                else if (c == '}')
                {
                    if (depth == 0) return i;
                    depth--;
                }
            }

            if (!char.IsWhiteSpace(c))
            {
                previous = c;
                if (char.IsLetterOrDigit(c) || c == '_' || c == '$') previousWordEnd = i;
            }

            i++;
        }

        return i;
    }

    private static readonly HashSet<string> RegexPrecedingKeywords = new(StringComparer.Ordinal)
    {
        "return", "typeof", "case", "do", "else", "in", "of", "new", "delete", "void", "throw", "yield", "await"
    };

    private static bool IsRegexContext(string text, char previous, int previousWordEnd)
    {
        if (previous == '\0') return true;
        if ("(,=:[!&|?{};+-*%<>~^".IndexOf(previous) >= 0) return true;
        if (!(char.IsLetter(previous) || previous == '_' || previous == '$')) return false;

        var start = previousWordEnd;
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_' || text[start - 1] == '$')) start--;
        return previousWordEnd >= start && RegexPrecedingKeywords.Contains(text.Substring(start, previousWordEnd - start + 1));
    }

    private static int SkipTemplate(string text, char[] chars, int start)
    {
        var k = start + 1;
        while (k < text.Length)
        {
            var c = text[k];
            if (c == '\\') { k += 2; continue; }
            if (c == '`') break;
            if (c == '$' && k + 1 < text.Length && text[k + 1] == '{')
            {
                k = ScanJavaScriptCode(text, chars, k + 2, untilCloseBrace: true);
                if (k < text.Length) k++;
                continue;
            }

            k++;
        }

        k = System.Math.Min(k, text.Length);
        Blank(chars, start + 1, k);
        return k < text.Length ? k + 1 : k;
    }

    private static bool IsPythonStringPrefixStart(string text, int i, out int quoteIndex)
    {
        quoteIndex = -1;
        if (i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == '_')) return false;
        var j = i;
        while (j < text.Length && j - i < 2 && "rRbBuUfF".IndexOf(text[j]) >= 0) j++;
        if (j == i || j >= text.Length || (text[j] != '"' && text[j] != '\'')) return false;
        quoteIndex = j;
        return true;
    }

    private static int SkipPythonString(string text, char[] chars, int quoteIndex)
    {
        var quote = text[quoteIndex];
        var triple = quoteIndex + 2 < text.Length && text[quoteIndex + 1] == quote && text[quoteIndex + 2] == quote;
        if (triple)
        {
            var k = quoteIndex + 3;
            while (k < text.Length)
            {
                if (text[k] == '\\') { k += 2; continue; }
                if (text[k] == quote && k + 2 < text.Length && text[k + 1] == quote && text[k + 2] == quote) break;
                k++;
            }

            k = System.Math.Min(k, text.Length);
            Blank(chars, quoteIndex + 3, k);
            return System.Math.Min(k + 3, text.Length);
        }

        return SkipQuoted(text, chars, quoteIndex, quote);
    }

    private static bool TryReadDollarTag(string text, int i, out string tag)
    {
        tag = string.Empty;
        var j = i + 1;
        while (j < text.Length && (char.IsLetterOrDigit(text[j]) || text[j] == '_')) j++;
        if (j >= text.Length || text[j] != '$') return false;
        if (j > i + 1 && char.IsDigit(text[i + 1])) return false; // $1 parameters
        tag = text.Substring(i, j - i + 1);
        return true;
    }
}

/// <summary>
/// C#, TypeScript/JavaScript and Python type extraction for the class diagram, on blanked text
/// (<see cref="CodebaseLexers"/>). Heuristic, line/brace based; anything unrecognised is skipped.
/// </summary>
internal static class CodebaseTypeParsers
{
    private const string CSharpModifierPattern = @"(?:(?:public|private|protected|internal|static|abstract|sealed|partial|readonly|ref|unsafe|new|file)\s+)*";

    private static readonly Regex CSharpTypeRegex = new(
        @"(?<![\w@.])(?<mods>" + CSharpModifierPattern + @")(?<kind>record\s+struct|record\s+class|class|interface|struct|enum|record)\s+(?<name>[A-Za-z_]\w*)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex CSharpNamespaceRegex = new(
        @"(?<![\w.])namespace\s+(?<name>[A-Za-z_][\w.]*)\s*(?<term>[{;])",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> CSharpKeywordNames = new(StringComparer.Ordinal)
    {
        "in", "where", "new", "is", "as", "out", "ref", "when", "var", "default", "static", "this", "base", "get", "set",
        "init", "value", "await", "return", "class", "struct", "interface", "enum", "record", "public", "private", "with"
    };

    private static readonly HashSet<string> CSharpMemberModifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "internal", "static", "readonly", "const", "virtual", "override", "abstract",
        "sealed", "new", "async", "extern", "unsafe", "volatile", "partial", "required", "event", "fixed", "file", "ref"
    };

    private static readonly HashSet<string> CSharpSkipKeywords = new(StringComparer.Ordinal)
    {
        "class", "struct", "interface", "enum", "record", "delegate", "namespace", "using", "return", "if", "else", "for", "foreach", "while"
    };

    private static readonly Regex TsClassRegex = new(
        @"(?<![\w$.])(?<prefix>(?:export\s+)?(?:default\s+)?(?:declare\s+)?(?<abstract>abstract\s+)?)(?<kind>class|interface|(?:const\s+)?enum)\s+(?<name>[A-Za-z_$][\w$]*)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>v2.0: <c>type X = { … }</c> / <c>export type X&lt;T&gt; = { … }</c> (object-literal aliases only).</summary>
    private static readonly Regex TsTypeAliasRegex = new(
        @"(?<![\w$.])(?:export\s+)?(?:declare\s+)?type\s+(?<name>[A-Za-z_$][\w$]*)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromMilliseconds(250));

    private static readonly HashSet<string> TsMemberModifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "static", "readonly", "abstract", "async", "override", "declare", "accessor", "get", "set"
    };

    private static readonly HashSet<string> TsSkipNames = new(StringComparer.Ordinal)
    {
        "if", "for", "while", "switch", "return", "const", "let", "var", "function", "import", "export", "static", "super", "this"
    };

    // ------------------------------------------------------------------ C#

    /// <summary>Classes, interfaces, records, structs and enums (nested as Outer.Inner) with members and bases.</summary>
    public static IReadOnlyList<ParsedType> ParseCSharp(string text, string file)
    {
        var blanked = CodebaseLexers.BlankCSharp(text ?? string.Empty);
        var braces = CodebaseLexers.MatchBraces(blanked);

        var namespaces = new List<(int Start, int End, string Name)>();
        string? fileScopedNamespace = null;
        var fileScopedStart = int.MaxValue;
        foreach (Match m in CSharpNamespaceRegex.Matches(blanked))
        {
            var term = m.Groups["term"];
            if (term.Value == ";")
            {
                fileScopedNamespace ??= m.Groups["name"].Value;
                fileScopedStart = System.Math.Min(fileScopedStart, m.Index);
            }
            else
            {
                var end = braces[term.Index];
                namespaces.Add((term.Index, end < 0 ? blanked.Length : end, m.Groups["name"].Value));
            }
        }

        var declarations = new List<(ParsedType Type, int BodyStart, int BodyEnd, int Index)>();
        foreach (Match m in CSharpTypeRegex.Matches(blanked))
        {
            var name = m.Groups["name"].Value;
            if (CSharpKeywordNames.Contains(name)) continue;

            var mods = m.Groups["mods"].Value;
            var kindText = Regex.Replace(m.Groups["kind"].Value, @"\s+", " ");
            var kind = kindText switch
            {
                "interface" => CodeTypeKind.Interface,
                "struct" or "record struct" => kindText == "struct" ? CodeTypeKind.Struct : CodeTypeKind.Record,
                "enum" => CodeTypeKind.Enum,
                "record" or "record class" => CodeTypeKind.Record,
                _ => CodeTypeKind.Class
            };

            var p = m.Index + m.Length;
            var generics = new List<string>();
            p = SkipSpaces(blanked, p);
            if (p < blanked.Length && blanked[p] == '<')
            {
                var close = FindClosing(blanked, p, '<', '>');
                if (close < 0) continue;
                generics.AddRange(SplitTopLevel(blanked.Substring(p + 1, close - p - 1), ',')
                    .Select(g => Regex.Replace(g, @"\[[^\]]*\]", " ").Trim())
                    .Select(g => Regex.Replace(g, @"^(?:in|out)\s+", string.Empty))
                    .Where(g => g.Length > 0));
                p = close + 1;
            }

            string? primaryParameters = null;
            p = SkipSpaces(blanked, p);
            if (p < blanked.Length && blanked[p] == '(')
            {
                var close = FindClosing(blanked, p, '(', ')');
                if (close < 0) continue;
                primaryParameters = blanked.Substring(p + 1, close - p - 1);
                p = close + 1;
            }

            // Header ends at the body brace or ';' (positional records, forward declarations).
            var terminator = FindHeaderTerminator(blanked, p);
            if (terminator < 0) continue;
            var header = blanked.Substring(p, terminator - p);
            if (!IsValidTypeHeaderTail(header)) continue;

            var type = new ParsedType
            {
                Language = "cs",
                File = file,
                Name = name,
                FullName = name,
                Kind = kind,
                IsAbstract = Regex.IsMatch(mods, @"\babstract\b"),
                IsPartial = Regex.IsMatch(mods, @"\bpartial\b")
            };
            type.GenericParameters.AddRange(generics);

            // "where T : X" is a constraint, not a base list; only a leading ':' starts bases.
            var trimmedHeader = header.TrimStart();
            if (trimmedHeader.StartsWith(":", StringComparison.Ordinal))
            {
                var baseList = trimmedHeader.Substring(1);
                var where = Regex.Match(baseList, @"\bwhere\b");
                if (where.Success) baseList = baseList.Substring(0, where.Index);
                foreach (var item in SplitTopLevel(baseList, ','))
                {
                    var baseName = SimpleTypeName(StripParenthesised(item));
                    if (baseName.Length > 0) type.Bases.Add(new ParsedBase(baseName, null));
                }
            }

            if (kind == CodeTypeKind.Record && primaryParameters != null)
            {
                foreach (var parameter in SplitTopLevel(primaryParameters, ','))
                {
                    var member = ParseCSharpParameterAsProperty(parameter);
                    if (member != null) type.Members.Add(member);
                }
            }

            var bodyStart = blanked[terminator] == '{' ? terminator : -1;
            var bodyEnd = bodyStart >= 0 ? braces[bodyStart] : -1;
            if (bodyStart >= 0 && bodyEnd < 0) bodyEnd = blanked.Length;
            declarations.Add((type, bodyStart, bodyEnd, m.Index));
        }

        // Nesting and namespaces from body spans.
        var results = new List<ParsedType>();
        foreach (var declaration in declarations)
        {
            var path = new List<string>();
            foreach (var outer in declarations.Where(o => o.BodyStart >= 0 && o.BodyStart < declaration.Index && declaration.Index < o.BodyEnd).OrderBy(o => o.BodyStart))
            {
                path.Add(outer.Type.Name);
            }

            var ns = namespaces.Where(n => n.Start < declaration.Index && declaration.Index < n.End).OrderBy(n => n.Start).Select(n => n.Name).ToList();
            var namespaceName = ns.Count > 0 ? string.Join(".", ns) : declaration.Index > fileScopedStart ? fileScopedNamespace ?? string.Empty : string.Empty;

            var type = declaration.Type;
            var resolved = new ParsedType
            {
                Language = type.Language,
                File = type.File,
                Name = type.Name,
                FullName = path.Count > 0 ? string.Join(".", path) + "." + type.Name : type.Name,
                Namespace = namespaceName,
                Kind = type.Kind,
                IsAbstract = type.IsAbstract,
                IsPartial = type.IsPartial
            };
            resolved.GenericParameters.AddRange(type.GenericParameters);
            resolved.Bases.AddRange(type.Bases);
            resolved.Members.AddRange(type.Members);

            if (declaration.BodyStart >= 0)
            {
                if (type.Kind == CodeTypeKind.Enum)
                {
                    foreach (var item in SplitTopLevel(blanked.Substring(declaration.BodyStart + 1, declaration.BodyEnd - declaration.BodyStart - 1), ','))
                    {
                        var valueName = Regex.Match(StripLeadingAttributes(item.Trim()), @"^[A-Za-z_]\w*");
                        if (valueName.Success) resolved.Members.Add(new ParsedMember('\0', valueName.Value, null, CodeMemberKind.EnumValue));
                    }
                }
                else
                {
                    var defaultVisibility = type.Kind == CodeTypeKind.Interface ? '+' : '-';
                    foreach (var (statement, isBlock) in TopLevelStatements(blanked, declaration.BodyStart + 1, declaration.BodyEnd, braces, newlineEnds: false))
                    {
                        var member = ParseCSharpMember(statement, isBlock, type.Name, defaultVisibility);
                        if (member != null) resolved.Members.Add(member);
                    }
                }
            }

            results.Add(resolved);
        }

        return results;
    }

    private static bool IsValidTypeHeaderTail(string header)
    {
        // Only base lists and constraints may follow the name; anything else means the match was not a declaration.
        var trimmed = header.Trim();
        return trimmed.Length == 0 || trimmed[0] == ':' || trimmed.StartsWith("where", StringComparison.Ordinal);
    }

    private static int FindHeaderTerminator(string s, int start)
    {
        var depth = 0;
        for (var i = start; i < s.Length; i++)
        {
            var c = s[i];
            if (c == '(' || c == '<' || c == '[') depth++;
            else if (c == ')' || c == '>' || c == ']') depth = System.Math.Max(0, depth - 1);
            else if (depth == 0 && (c == '{' || c == ';')) return i;
            else if (depth == 0 && c == '}') return -1;
        }

        return -1;
    }

    private static ParsedMember? ParseCSharpParameterAsProperty(string parameter)
    {
        var p = Regex.Replace(StripLeadingAttributes(parameter.Trim()), @"\s*=.*$", string.Empty, RegexOptions.Singleline).Trim();
        if (p.Length == 0) return null;
        var pos = 0;
        if (!TryReadCSharpType(p, ref pos, out var type)) return null;
        pos = SkipSpaces(p, pos);
        var name = Regex.Match(p.Substring(pos), @"^@?[A-Za-z_]\w*");
        return name.Success ? new ParsedMember('+', name.Value.TrimStart('@'), type, CodeMemberKind.Property) : null;
    }

    private static ParsedMember? ParseCSharpMember(string statement, bool isBlock, string typeName, char defaultVisibility)
    {
        var h = StripLeadingAttributes(CollapseWhitespace(statement));
        if (h.Length == 0 || h[0] == '~' || h[0] == '=' || h[0] == '#') return null;
        if (Regex.IsMatch(h, @"\boperator\b")) return null;

        var pos = 0;
        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var word = Regex.Match(h.Substring(pos), @"^([A-Za-z_]\w*)\s+");
            if (!word.Success) break;
            var w = word.Groups[1].Value;
            if (CSharpSkipKeywords.Contains(w)) return null;
            if (!CSharpMemberModifiers.Contains(w)) break;
            modifiers.Add(w);
            pos += word.Length;
        }

        if (!TryReadCSharpType(h, ref pos, out var type)) return null;
        if (CSharpSkipKeywords.Contains(type)) return null;
        pos = SkipSpaces(h, pos);
        if (pos < h.Length && h[pos] == '(') return null; // Constructor.

        var nameMatch = Regex.Match(h.Substring(pos), @"^@?[A-Za-z_][\w.]*");
        if (!nameMatch.Success) return null;
        var name = nameMatch.Value.TrimStart('@');
        if (name.Contains('.')) name = name.Substring(name.LastIndexOf('.') + 1);
        if (name.Length == 0 || name == "this" || name == typeName && type == typeName) return null;
        pos = SkipSpaces(h, pos + nameMatch.Length);

        if (pos < h.Length && h[pos] == '<')
        {
            var close = FindClosing(h, pos, '<', '>');
            if (close < 0) return null;
            pos = SkipSpaces(h, close + 1);
        }

        var visibility = VisibilityFor(modifiers, defaultVisibility);
        if (pos < h.Length && h[pos] == '(')
        {
            var close = FindClosing(h, pos, '(', ')');
            var parameters = close < 0 ? string.Empty : h.Substring(pos + 1, close - pos - 1);
            return new ParsedMember(visibility, name, type, CodeMemberKind.Method, FormatParameters(parameters, CSharpParameter));
        }

        var rest = h.Substring(pos);
        if (rest.Length > 0 && rest[0] != '=' && rest[0] != ',' && !rest.StartsWith("=>", StringComparison.Ordinal)) return null;
        var kind = isBlock || rest.StartsWith("=>", StringComparison.Ordinal) ? CodeMemberKind.Property : CodeMemberKind.Field;
        return new ParsedMember(visibility, name, type, kind);
    }

    private static char VisibilityFor(HashSet<string> modifiers, char fallback)
    {
        if (modifiers.Contains("public")) return '+';
        if (modifiers.Contains("protected")) return '#';
        if (modifiers.Contains("private")) return '-';
        if (modifiers.Contains("internal")) return '~';
        return fallback;
    }

    private static string? CSharpParameter(string parameter)
    {
        var p = Regex.Replace(StripLeadingAttributes(parameter.Trim()), @"\s*=.*$", string.Empty, RegexOptions.Singleline).Trim();
        p = Regex.Replace(p, @"^(?:(?:this|ref|out|in|params|scoped|readonly)\s+)+", string.Empty);
        return p.Length == 0 ? null : p;
    }

    /// <summary>Reads a C# type: identifiers with dots/::, generic args, tuples, arrays, nullable and pointers.</summary>
    internal static bool TryReadCSharpType(string s, ref int pos, out string type)
    {
        type = string.Empty;
        var start = pos;
        if (pos < s.Length && s[pos] == '(')
        {
            var close = FindClosing(s, pos, '(', ')');
            if (close < 0) return false;
            pos = close + 1;
        }
        else
        {
            var name = Regex.Match(s.Substring(pos), @"^@?[A-Za-z_]\w*(?:\s*(?:\.|::)\s*[A-Za-z_]\w*)*");
            if (!name.Success) return false;
            pos += name.Length;
            if (pos < s.Length && s[pos] == '<')
            {
                var close = FindClosing(s, pos, '<', '>');
                if (close < 0) return false;
                pos = close + 1;
            }
        }

        while (pos < s.Length)
        {
            if (s[pos] == '?' || s[pos] == '*') { pos++; continue; }
            if (s[pos] == '[')
            {
                var close = s.IndexOf(']', pos);
                if (close < 0 || s.Substring(pos + 1, close - pos - 1).Trim(',', ' ').Length > 0) break;
                pos = close + 1;
                continue;
            }

            break;
        }

        type = NormalizeTypeText(s.Substring(start, pos - start));
        return type.Length > 0;
    }

    // ------------------------------------------------------------------ TypeScript / JavaScript

    /// <summary>Classes (incl. export default / abstract), interfaces and enums with members, extends/implements.</summary>
    public static IReadOnlyList<ParsedType> ParseTypeScript(string text, string file)
    {
        var blanked = CodebaseLexers.BlankJavaScript(text ?? string.Empty);
        var braces = CodebaseLexers.MatchBraces(blanked);
        var results = new List<ParsedType>();

        foreach (Match m in TsClassRegex.Matches(blanked))
        {
            var kindText = m.Groups["kind"].Value;
            var kind = kindText == "class" ? CodeTypeKind.Class : kindText == "interface" ? CodeTypeKind.Interface : CodeTypeKind.Enum;
            var name = m.Groups["name"].Value;
            if (name is "extends" or "implements") continue;

            var p = SkipSpaces(blanked, m.Index + m.Length);
            var type = new ParsedType
            {
                Language = "ts",
                File = file,
                Name = name,
                FullName = name,
                Kind = kind,
                IsAbstract = m.Groups["abstract"].Success
            };

            if (p < blanked.Length && blanked[p] == '<')
            {
                var close = FindClosing(blanked, p, '<', '>');
                if (close < 0) continue;
                foreach (var g in SplitTopLevel(blanked.Substring(p + 1, close - p - 1), ','))
                {
                    var gName = Regex.Match(g.Trim(), @"^[A-Za-z_$][\w$]*");
                    if (gName.Success) type.GenericParameters.Add(gName.Value);
                }

                p = close + 1;
            }

            var bodyStart = FindHeaderTerminator(blanked, p);
            if (bodyStart < 0 || blanked[bodyStart] != '{') continue;
            var header = blanked.Substring(p, bodyStart - p);
            var headerCheck = header.Trim();
            if (headerCheck.Length > 0 && !headerCheck.StartsWith("extends", StringComparison.Ordinal) && !headerCheck.StartsWith("implements", StringComparison.Ordinal)) continue;

            var extends = Regex.Match(header, @"\bextends\s+(?<list>.*?)(?=\bimplements\b|$)", RegexOptions.Singleline);
            if (extends.Success)
            {
                foreach (var item in SplitTopLevel(extends.Groups["list"].Value, ','))
                {
                    var baseName = SimpleTypeName(StripParenthesised(item));
                    if (baseName.Length > 0) type.Bases.Add(new ParsedBase(baseName, false));
                }
            }

            var implements = Regex.Match(header, @"\bimplements\s+(?<list>.*)$", RegexOptions.Singleline);
            if (implements.Success)
            {
                foreach (var item in SplitTopLevel(implements.Groups["list"].Value, ','))
                {
                    var baseName = SimpleTypeName(item);
                    if (baseName.Length > 0) type.Bases.Add(new ParsedBase(baseName, true));
                }
            }

            var bodyEnd = braces[bodyStart] < 0 ? blanked.Length : braces[bodyStart];
            if (kind == CodeTypeKind.Enum)
            {
                foreach (var item in SplitTopLevel(blanked.Substring(bodyStart + 1, bodyEnd - bodyStart - 1), ','))
                {
                    var valueName = Regex.Match(item.Trim(), @"^[A-Za-z_$][\w$]*");
                    if (valueName.Success) type.Members.Add(new ParsedMember('\0', valueName.Value, null, CodeMemberKind.EnumValue));
                }
            }
            else
            {
                foreach (var (statement, isBlock) in TopLevelStatements(blanked, bodyStart + 1, bodyEnd, braces, newlineEnds: true))
                {
                    type.Members.AddRange(ParseTypeScriptMember(statement, isBlock));
                }
            }

            results.Add(type);
        }

        results.AddRange(ParseTypeScriptTypeAliases(blanked, braces, file));
        return results;
    }

    /// <summary>
    /// v2.0: <c>type X = { a: string; b?: number }</c> aliases become <c>&lt;&lt;type&gt;&gt;</c> classes. Only
    /// when the right-hand side is exactly one object literal (no <c>&amp;</c>/<c>|</c>/<c>[]</c> around it).
    /// </summary>
    private static List<ParsedType> ParseTypeScriptTypeAliases(string blanked, int[] braces, string file)
    {
        var results = new List<ParsedType>();
        MatchCollection matches;
        try
        {
            matches = TsTypeAliasRegex.Matches(blanked);
            _ = matches.Count; // force evaluation inside the timeout guard
        }
        catch (RegexMatchTimeoutException)
        {
            return results;
        }

        foreach (Match m in matches)
        {
            var name = m.Groups["name"].Value;
            var p = SkipSpaces(blanked, m.Index + m.Length);
            var generics = new List<string>();
            if (p < blanked.Length && blanked[p] == '<')
            {
                var close = FindClosing(blanked, p, '<', '>');
                if (close < 0) continue;
                foreach (var g in SplitTopLevel(blanked.Substring(p + 1, close - p - 1), ','))
                {
                    var gName = Regex.Match(g.Trim(), @"^[A-Za-z_$][\w$]*");
                    if (gName.Success) generics.Add(gName.Value);
                }

                p = SkipSpaces(blanked, close + 1);
            }

            if (p >= blanked.Length || blanked[p] != '=' || (p + 1 < blanked.Length && (blanked[p + 1] == '=' || blanked[p + 1] == '>'))) continue;
            p = SkipSpaces(blanked, p + 1);
            if (p >= blanked.Length || blanked[p] != '{' || braces[p] < 0) continue;
            var bodyStart = p;
            var bodyEnd = braces[p];

            // The object literal must be the whole right-hand side.
            var after = bodyEnd + 1;
            while (after < blanked.Length && (blanked[after] == ' ' || blanked[after] == '\t' || blanked[after] == '\r')) after++;
            if (after < blanked.Length && blanked[after] is '&' or '|' or '[' or '.') continue;

            var type = new ParsedType
            {
                Language = "ts",
                File = file,
                Name = name,
                FullName = name,
                Kind = CodeTypeKind.TypeAlias
            };
            type.GenericParameters.AddRange(generics);
            foreach (var (statement, isBlock) in TopLevelStatements(blanked, bodyStart + 1, bodyEnd, braces, newlineEnds: true))
            {
                var parts = isBlock ? new List<string> { statement } : SplitTopLevel(statement, ',');
                foreach (var part in parts)
                {
                    if (part.Trim().Length == 0) continue;
                    type.Members.AddRange(ParseTypeScriptMember(part.Trim(), isBlock));
                }
            }

            results.Add(type);
        }

        return results;
    }

    private static IEnumerable<ParsedMember> ParseTypeScriptMember(string statement, bool isBlock)
    {
        var h = CollapseWhitespace(statement);
        // Decorators: @Name, @Name(...), @a.b(...)
        while (h.StartsWith("@", StringComparison.Ordinal))
        {
            var decorator = Regex.Match(h, @"^@[\w$.]+\s*");
            if (!decorator.Success) yield break;
            var pos0 = decorator.Length;
            if (pos0 < h.Length && h[pos0] == '(')
            {
                var close = FindClosing(h, pos0, '(', ')');
                if (close < 0) yield break;
                pos0 = close + 1;
            }

            h = h.Substring(pos0).TrimStart();
        }

        if (h.Length == 0) yield break;

        var pos = 0;
        var modifiers = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            var word = Regex.Match(h.Substring(pos), @"^([A-Za-z_$][\w$]*)\s+(?=[#A-Za-z_$\[])");
            if (!word.Success || !TsMemberModifiers.Contains(word.Groups[1].Value)) break;
            modifiers.Add(word.Groups[1].Value);
            pos += word.Length;
        }

        var nameMatch = Regex.Match(h.Substring(pos), @"^#?[A-Za-z_$][\w$]*");
        if (!nameMatch.Success) yield break;
        var rawName = nameMatch.Value;
        var name = rawName.TrimStart('#');
        if (TsSkipNames.Contains(name) && !modifiers.Contains("static")) yield break;
        pos = SkipSpaces(h, pos + nameMatch.Length);
        while (pos < h.Length && (h[pos] == '?' || h[pos] == '!')) pos++;
        pos = SkipSpaces(h, pos);

        var visibility = rawName.StartsWith("#", StringComparison.Ordinal) || modifiers.Contains("private") ? '-'
            : modifiers.Contains("protected") ? '#' : '+';

        if (pos < h.Length && h[pos] == '<')
        {
            var close = FindClosing(h, pos, '<', '>');
            if (close < 0) yield break;
            pos = SkipSpaces(h, close + 1);
        }

        if (pos < h.Length && h[pos] == '(')
        {
            var close = FindClosing(h, pos, '(', ')');
            if (close < 0) yield break;
            var parameters = h.Substring(pos + 1, close - pos - 1);

            if (name == "constructor")
            {
                // Parameter properties: constructor(private readonly svc: Service)
                foreach (var parameter in SplitTopLevel(parameters, ','))
                {
                    var pp = Regex.Match(parameter.Trim(), @"^(?:@[\w$.]+(?:\([^)]*\))?\s*)*(?<mods>(?:(?:public|private|protected|readonly|override)\s+)+)(?<name>[A-Za-z_$][\w$]*)\??\s*(?::\s*(?<type>[^=]+))?");
                    if (!pp.Success) continue;
                    var mods = pp.Groups["mods"].Value;
                    var ppVisibility = mods.Contains("private") ? '-' : mods.Contains("protected") ? '#' : '+';
                    var ppType = pp.Groups["type"].Success ? NormalizeTypeText(pp.Groups["type"].Value) : null;
                    yield return new ParsedMember(ppVisibility, pp.Groups["name"].Value, string.IsNullOrEmpty(ppType) ? null : ppType, CodeMemberKind.Property);
                }

                yield break;
            }

            var after = h.Substring(close + 1).Trim();
            string? returnType = null;
            if (after.StartsWith(":", StringComparison.Ordinal))
            {
                returnType = NormalizeTypeText(Regex.Replace(after.Substring(1), @"\s*=>.*$", string.Empty));
                if (returnType.Length == 0) returnType = null;
            }
            else if (after.Length > 0 && !after.StartsWith("=>", StringComparison.Ordinal))
            {
                yield break;
            }

            if (modifiers.Contains("get") && !modifiers.Contains("set"))
            {
                yield return new ParsedMember(visibility, name, returnType, CodeMemberKind.Property);
                yield break;
            }

            if (modifiers.Contains("set")) yield break;
            yield return new ParsedMember(visibility, name, returnType, CodeMemberKind.Method, FormatParameters(parameters, TsParameter));
            yield break;
        }

        if (pos < h.Length && h[pos] == ':')
        {
            var typeText = h.Substring(pos + 1);
            var eq = IndexOfTopLevel(typeText, '=');
            if (eq >= 0) typeText = typeText.Substring(0, eq);
            var type = NormalizeTypeText(typeText);
            if (isBlock && type.Length == 0) type = "object";
            yield return new ParsedMember(visibility, name, type.Length == 0 ? null : type, CodeMemberKind.Property);
            yield break;
        }

        if (pos >= h.Length || h[pos] == '=')
        {
            if (isBlock && pos >= h.Length) yield break; // "static {" blocks and similar.
            yield return new ParsedMember(visibility, name, null, CodeMemberKind.Property);
        }
    }

    private static string? TsParameter(string parameter)
    {
        var p = Regex.Replace(parameter.Trim(), @"^(?:@[\w$.]+(?:\([^)]*\))?\s*)*", string.Empty);
        p = Regex.Replace(p, @"^(?:(?:public|private|protected|readonly|override)\s+)+", string.Empty);
        var eq = IndexOfTopLevel(p, '=');
        if (eq >= 0) p = p.Substring(0, eq);
        p = p.Trim();
        if (p.StartsWith("{", StringComparison.Ordinal) || p.StartsWith("[", StringComparison.Ordinal)) return "options";
        return p.Length == 0 ? null : p.Replace("...", string.Empty);
    }

    // ------------------------------------------------------------------ Python

    private static readonly Regex PythonClassRegex = new(@"^class\s+(?<name>[A-Za-z_]\w*)\s*(?:\((?<bases>.*)\))?\s*:", RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex PythonDefRegex = new(@"^(?:async\s+)?def\s+(?<name>[A-Za-z_]\w*)\s*\((?<params>.*)\)\s*(?:->\s*(?<ret>.+?))?\s*:", RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex PythonSelfAssignRegex = new(@"^self\.(?<name>[A-Za-z_]\w*)\s*(?::\s*(?<type>[^=]+?))?\s*=(?!=)\s*(?<value>.*)$", RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex PythonClassAttributeRegex = new(@"^(?<name>[A-Za-z_]\w*)\s*(?::\s*(?<type>[^=]+?))?\s*(?:=(?!=)\s*(?<value>.*))?$", RegexOptions.CultureInvariant | RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly HashSet<string> PythonEnumBases = new(StringComparer.Ordinal) { "Enum", "IntEnum", "StrEnum", "Flag", "IntFlag" };

    /// <summary>Indentation-scoped classes (nested as Outer.Inner), methods, class attributes and self.x in __init__.</summary>
    public static IReadOnlyList<ParsedType> ParsePython(string text, string file)
    {
        var blanked = CodebaseLexers.BlankPython(text ?? string.Empty);
        var results = new List<ParsedType>();
        var scopes = new List<(int Indent, ParsedType? Type, bool IsInit, ParsedType? Owner)>();
        var pendingDecorators = new List<string>();

        foreach (var (indent, line) in PythonLogicalLines(blanked))
        {
            while (scopes.Count > 0 && scopes[^1].Indent >= indent) scopes.RemoveAt(scopes.Count - 1);
            var top = scopes.Count > 0 ? scopes[^1] : default;
            var hasTop = scopes.Count > 0;

            if (line.StartsWith("@", StringComparison.Ordinal))
            {
                pendingDecorators.Add(line);
                continue;
            }

            var decorators = pendingDecorators.ToList();
            pendingDecorators.Clear();

            var classMatch = PythonClassRegex.Match(line);
            if (classMatch.Success)
            {
                var name = classMatch.Groups["name"].Value;
                var parent = hasTop ? top.Type : null;
                var type = new ParsedType
                {
                    Language = "py",
                    File = file,
                    Name = name,
                    FullName = parent != null ? parent.FullName + "." + name : name,
                    Kind = CodeTypeKind.Class
                };

                foreach (var item in SplitTopLevel(classMatch.Groups["bases"].Value, ','))
                {
                    var b = item.Trim();
                    if (b.Length == 0 || b.Contains('=') || b.StartsWith("*", StringComparison.Ordinal)) continue;
                    var subscript = Regex.Match(b, @"\[(?<args>.*)\]$");
                    var baseName = SimpleTypeName(Regex.Replace(b, @"\[.*\]$", string.Empty));
                    if (baseName is "Generic" or "Protocol" && subscript.Success)
                    {
                        foreach (var g in SplitTopLevel(subscript.Groups["args"].Value, ','))
                        {
                            var gName = g.Trim();
                            if (Regex.IsMatch(gName, @"^[A-Za-z_]\w*$") && !type.GenericParameters.Contains(gName)) type.GenericParameters.Add(gName);
                        }
                    }

                    if (baseName == "Protocol") { type.Kind = CodeTypeKind.Interface; continue; }
                    if (baseName is "ABC" or "ABCMeta") { type.IsAbstract = true; continue; }
                    if (PythonEnumBases.Contains(baseName)) { type.Kind = CodeTypeKind.Enum; continue; }
                    if (baseName is "object" or "Generic" || baseName.Length == 0) continue;
                    type.Bases.Add(new ParsedBase(baseName, null));
                }

                if (decorators.Any(d => Regex.IsMatch(d, @"^@(?:dataclasses\.)?dataclass\b")) && type.Kind == CodeTypeKind.Class)
                {
                    type.Kind = CodeTypeKind.Record;
                }

                results.Add(type);
                scopes.Add((indent, type, false, null));
                continue;
            }

            var defMatch = PythonDefRegex.Match(line);
            if (defMatch.Success)
            {
                var owner = hasTop && top.Type != null ? top.Type : null;
                var name = defMatch.Groups["name"].Value;
                if (owner != null)
                {
                    var isProperty = decorators.Any(d => Regex.IsMatch(d, @"^@(?:property|cached_property|functools\.cached_property)\b"));
                    if (decorators.Any(d => d.StartsWith("@abstractmethod", StringComparison.Ordinal) || d.StartsWith("@abc.abstractmethod", StringComparison.Ordinal)))
                    {
                        owner.IsAbstract = owner.Kind != CodeTypeKind.Interface;
                    }

                    var isDunder = name.StartsWith("__", StringComparison.Ordinal) && name.EndsWith("__", StringComparison.Ordinal);
                    var visibility = name.StartsWith("_", StringComparison.Ordinal) ? '-' : '+';
                    var returnType = defMatch.Groups["ret"].Success ? NormalizeTypeText(defMatch.Groups["ret"].Value) : null;
                    if (string.IsNullOrEmpty(returnType)) returnType = null;
                    if (isProperty && !isDunder)
                    {
                        AddUnique(owner, new ParsedMember(visibility, name, returnType, CodeMemberKind.Property));
                    }
                    else if (!isDunder && !decorators.Any(d => Regex.IsMatch(d, @"^@[\w.]+\.(?:setter|deleter)\b")))
                    {
                        owner.Members.Add(new ParsedMember(visibility, name, returnType, CodeMemberKind.Method, FormatParameters(defMatch.Groups["params"].Value, PythonParameter)));
                    }
                }

                scopes.Add((indent, null, owner != null && name == "__init__", owner));
                continue;
            }

            if (!hasTop) continue;

            if (top.Type == null && top.IsInit && top.Owner != null)
            {
                var assign = PythonSelfAssignRegex.Match(line);
                if (assign.Success)
                {
                    var name = assign.Groups["name"].Value;
                    var type = assign.Groups["type"].Success ? NormalizeTypeText(assign.Groups["type"].Value) : InferPythonType(assign.Groups["value"].Value);
                    AddUnique(top.Owner, new ParsedMember(name.StartsWith("_", StringComparison.Ordinal) ? '-' : '+', name, string.IsNullOrEmpty(type) ? null : type, CodeMemberKind.Field));
                }

                continue;
            }

            if (top.Type != null)
            {
                var attribute = PythonClassAttributeRegex.Match(line);
                if (!attribute.Success) continue;
                var name = attribute.Groups["name"].Value;
                if (top.Type.Kind == CodeTypeKind.Enum)
                {
                    if (attribute.Groups["value"].Success && !name.StartsWith("_", StringComparison.Ordinal))
                    {
                        AddUnique(top.Type, new ParsedMember('\0', name, null, CodeMemberKind.EnumValue));
                    }
                }
                else if (attribute.Groups["type"].Success)
                {
                    var type = NormalizeTypeText(attribute.Groups["type"].Value);
                    AddUnique(top.Type, new ParsedMember(name.StartsWith("_", StringComparison.Ordinal) ? '-' : '+', name, type.Length == 0 ? null : type, CodeMemberKind.Field));
                }
            }
        }

        return results;
    }

    private static void AddUnique(ParsedType type, ParsedMember member)
    {
        if (!type.Members.Any(m => m.Name == member.Name && m.Kind == member.Kind)) type.Members.Add(member);
    }

    private static string? InferPythonType(string value)
    {
        var call = Regex.Match(value.Trim(), @"^(?<name>[A-Z][\w.]*)\s*\(");
        if (call.Success) return SimpleTypeName(call.Groups["name"].Value);
        if (Regex.IsMatch(value.Trim(), @"^\[")) return "list";
        if (Regex.IsMatch(value.Trim(), @"^\{")) return "dict";
        return null;
    }

    private static string? PythonParameter(string parameter)
    {
        var p = parameter.Trim();
        var colon = IndexOfTopLevel(p, ':');
        if (colon >= 0) p = p.Substring(0, colon);
        var eq = IndexOfTopLevel(p, '=');
        if (eq >= 0) p = p.Substring(0, eq);
        p = p.Trim().TrimStart('*');
        return p.Length == 0 || p == "self" || p == "cls" || p == "/" ? null : p;
    }

    /// <summary>Non-blank logical lines (bracket continuations joined) with their indentation width.</summary>
    private static IEnumerable<(int Indent, string Line)> PythonLogicalLines(string blanked)
    {
        var lines = blanked.Split('\n');
        var i = 0;
        while (i < lines.Length)
        {
            var line = lines[i].TrimEnd('\r');
            if (line.Trim().Length == 0) { i++; continue; }

            var indent = 0;
            foreach (var ch in line)
            {
                if (ch == ' ') indent++;
                else if (ch == '\t') indent += 4;
                else break;
            }

            var sb = new StringBuilder(line.Trim());
            var depth = BracketBalance(line);
            while ((depth > 0 || sb.ToString().EndsWith("\\", StringComparison.Ordinal)) && i + 1 < lines.Length)
            {
                i++;
                if (sb.Length > 0 && sb[sb.Length - 1] == '\\') sb.Length--;
                sb.Append(' ').Append(lines[i].Trim());
                depth += BracketBalance(lines[i]);
            }

            yield return (indent, sb.ToString());
            i++;
        }
    }

    private static int BracketBalance(string line)
    {
        var depth = 0;
        foreach (var ch in line)
        {
            if (ch is '(' or '[' or '{') depth++;
            else if (ch is ')' or ']' or '}') depth--;
        }

        return depth;
    }

    // ------------------------------------------------------------------ Model building

    /// <summary>Merges per-file declarations (C# partials by namespace + name), adds external bases and resolves relations.</summary>
    public static TypeModel BuildTypeModel(IEnumerable<CodebaseSourceFile> sources)
    {
        var merged = new List<ParsedType>();
        var byKey = new Dictionary<string, ParsedType>(StringComparer.Ordinal);
        foreach (var type in sources.SelectMany(s => s.Types))
        {
            var key = type.Language == "cs"
                ? $"cs|{type.Namespace}|{type.FullName}`{type.GenericParameters.Count}"
                : $"{type.Language}|{type.File}|{type.FullName}";
            if (byKey.TryGetValue(key, out var existing))
            {
                if (type.Language != "cs") continue;
                foreach (var b in type.Bases.Where(b => !existing.Bases.Any(e => e.Name == b.Name))) existing.Bases.Add(b);
                existing.Members.AddRange(type.Members);
                existing.IsAbstract |= type.IsAbstract;
                continue;
            }

            var copy = new ParsedType
            {
                Language = type.Language,
                File = type.File,
                Namespace = type.Namespace,
                FullName = type.FullName,
                Name = type.Name,
                Kind = type.Kind,
                IsAbstract = type.IsAbstract,
                IsPartial = type.IsPartial
            };
            copy.GenericParameters.AddRange(type.GenericParameters);
            copy.Bases.AddRange(type.Bases);
            copy.Members.AddRange(type.Members);
            byKey[key] = copy;
            merged.Add(copy);
        }

        // Stable order: display name, then where it came from.
        merged = merged
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ThenBy(t => t.Language, StringComparer.Ordinal)
            .ThenBy(t => t.Namespace, StringComparer.Ordinal)
            .ThenBy(t => t.File, StringComparer.Ordinal)
            .ThenBy(t => t.GenericParameters.Count)
            .ToList();

        var model = new TypeModel();
        var keys = new Dictionary<ParsedType, string>();
        for (var i = 0; i < merged.Count; i++)
        {
            var t = merged[i];
            var key = "t" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            keys[t] = key;
            model.Types.Add(new TypeNode
            {
                Key = key,
                DisplayName = t.FullName,
                Kind = t.Kind,
                IsAbstract = t.IsAbstract,
                Language = t.Language,
                GenericParameters = t.GenericParameters.ToList(),
                Members = t.Members.ToList()
            });
        }

        var bySimpleName = merged.GroupBy(t => t.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var byFullName = merged.GroupBy(t => t.FullName, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        ParsedType? Resolve(ParsedType from, string name)
        {
            if (name.Length == 0) return null;
            List<ParsedType>? candidates = null;
            if (name.Contains('.')) byFullName.TryGetValue(name, out candidates);
            if (candidates == null || candidates.Count == 0)
            {
                var simple = name.Contains('.') ? name.Substring(name.LastIndexOf('.') + 1) : name;
                bySimpleName.TryGetValue(simple, out candidates);
            }

            if (candidates == null || candidates.Count == 0) return null;
            return candidates
                .OrderByDescending(c => c.Language == from.Language)
                .ThenByDescending(c => c.File == from.File)
                .ThenByDescending(c => c.Namespace == from.Namespace)
                .ThenByDescending(c => from.Namespace.StartsWith(c.Namespace, StringComparison.Ordinal))
                .First();
        }

        var relations = new HashSet<TypeRelation>();
        var externals = new SortedDictionary<string, bool>(StringComparer.Ordinal); // name -> is interface
        foreach (var t in merged)
        {
            var childKey = keys[t];
            foreach (var b in t.Bases)
            {
                var target = Resolve(t, b.Name);
                if (target == t) continue;
                bool isInterface;
                string baseKey;
                if (target != null)
                {
                    isInterface = target.Kind is CodeTypeKind.Interface or CodeTypeKind.TypeAlias;
                    baseKey = keys[target];
                }
                else
                {
                    var simple = SimpleTypeName(b.Name);
                    if (simple.Length == 0 || t.GenericParameters.Contains(simple)) continue;
                    isInterface = b.IsImplements ?? (t.Language == "cs" && Regex.IsMatch(simple, "^I[A-Z]"));
                    baseKey = "x:" + simple;
                    externals[simple] = externals.TryGetValue(simple, out var known) ? known || isInterface : isInterface;
                }

                if (b.IsImplements == true && target == null) isInterface = true;
                var realization = isInterface && t.Kind != CodeTypeKind.Interface;
                relations.Add(new TypeRelation(baseKey, childKey, realization ? TypeRelationKind.Realization : TypeRelationKind.Inheritance, null));
            }

            foreach (var member in t.Members)
            {
                if (member.Kind is not (CodeMemberKind.Field or CodeMemberKind.Property) || member.Type == null) continue;
                var targetName = UnwrapAssociationType(member.Type, out var isCollection);
                if (targetName == null || t.GenericParameters.Contains(targetName)) continue;
                var target = Resolve(t, targetName);
                if (target == null) continue;
                relations.Add(new TypeRelation(childKey, keys[target], isCollection ? TypeRelationKind.CollectionAssociation : TypeRelationKind.Association, member.Name));
            }
        }

        foreach (var (name, isInterface) in externals)
        {
            model.ExternalTypes.Add(new TypeNode
            {
                Key = "x:" + name,
                DisplayName = name,
                Kind = isInterface ? CodeTypeKind.Interface : CodeTypeKind.Class,
                IsExternal = true
            });
        }

        model.Relations.AddRange(relations);
        return model;
    }

    private static readonly HashSet<string> CollectionTypeNames = new(StringComparer.Ordinal)
    {
        "List", "IList", "IEnumerable", "ICollection", "IReadOnlyList", "IReadOnlyCollection", "HashSet", "ISet", "IReadOnlySet",
        "Collection", "ObservableCollection", "ImmutableArray", "ImmutableList", "Array", "ReadonlyArray", "Set",
        "list", "set", "frozenset", "Sequence", "Iterable", "MutableSequence", "Tuple"
    };

    /// <summary>The type a member points at for an association: "Order" for Order, Order?, List&lt;Order&gt;, Order[], list[Order], Optional[Order].</summary>
    internal static string? UnwrapAssociationType(string type, out bool isCollection)
    {
        isCollection = false;
        var t = type.Trim();
        // TS unions with null/undefined, Python Optional[...]/X | None.
        var parts = SplitTopLevel(t, '|').Select(p => p.Trim()).Where(p => p is not ("null" or "undefined" or "None")).ToList();
        if (parts.Count != 1) return null;
        t = parts[0].TrimEnd('?', '!');
        var optional = Regex.Match(t, @"^(?:typing\.)?Optional\[(?<inner>.*)\]$");
        if (optional.Success) t = optional.Groups["inner"].Value.Trim();

        if (t.EndsWith("[]", StringComparison.Ordinal))
        {
            isCollection = true;
            t = t.Substring(0, t.Length - 2).TrimEnd('?');
        }
        else
        {
            var generic = Regex.Match(t, @"^(?<outer>[\w.]+)\s*[<\[](?<inner>.*)[>\]]$");
            if (generic.Success)
            {
                var outer = SimpleTypeName(generic.Groups["outer"].Value);
                if (!CollectionTypeNames.Contains(outer)) return null;
                var args = SplitTopLevel(generic.Groups["inner"].Value, ',');
                if (args.Count == 0) return null;
                isCollection = true;
                t = args[0].Trim().TrimEnd('?');
            }
        }

        var simple = SimpleTypeName(t);
        return Regex.IsMatch(t, @"^[A-Za-z_$][\w$.]*$") && simple.Length > 0 ? simple : null;
    }

    // ------------------------------------------------------------------ Shared helpers

    /// <summary>
    /// Statements at the top level of a body: text up to ';' (IsBlock false) or up to a '{' whose
    /// block is skipped (IsBlock true). TS also ends statements at line breaks outside brackets.
    /// </summary>
    internal static IEnumerable<(string Statement, bool IsBlock)> TopLevelStatements(string s, int start, int end, int[] braces, bool newlineEnds)
    {
        var sb = new StringBuilder();
        var parenDepth = 0;
        var angleDepth = 0;
        for (var k = start; k < end && k < s.Length; k++)
        {
            var c = s[k];
            if (c == '{')
            {
                var close = braces[k] < 0 ? end : braces[k];
                if (parenDepth > 0 || angleDepth > 0 || (newlineEnds && EndsWithTypeColon(sb)))
                {
                    sb.Append(" {} ");
                    k = close;
                    continue;
                }

                if (sb.ToString().Trim().Length > 0) yield return (sb.ToString(), true);
                sb.Clear();
                k = close;
                continue;
            }

            if (c == '(') parenDepth++;
            else if (c == ')') parenDepth = System.Math.Max(0, parenDepth - 1);
            else if (c == '<' && newlineEnds) angleDepth++;
            else if (c == '>' && newlineEnds && angleDepth > 0 && (k == 0 || s[k - 1] != '=')) angleDepth--;

            if (parenDepth == 0 && (c == ';' || (newlineEnds && c == '\n' && angleDepth == 0 && EndsStatement(sb))))
            {
                if (sb.ToString().Trim().Length > 0) yield return (sb.ToString(), false);
                sb.Clear();
                angleDepth = 0;
                continue;
            }

            sb.Append(c);
        }

        if (sb.ToString().Trim().Length > 0) yield return (sb.ToString(), false);
    }

    private static bool EndsWithTypeColon(StringBuilder sb)
    {
        // "x: {" is an object type annotation, not a method body.
        var trimmed = sb.ToString().TrimEnd();
        return trimmed.EndsWith(":", StringComparison.Ordinal) && !trimmed.Contains('(');
    }

    private static bool EndsStatement(StringBuilder sb)
    {
        var trimmed = sb.ToString().TrimEnd();
        if (trimmed.Length == 0) return false;
        var last = trimmed[trimmed.Length - 1];
        return char.IsLetterOrDigit(last) || last is '_' or '$' or ')' or ']' or '>' or '"' or '\'' or '`';
    }

    internal static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '(' or '<' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}' || (c == '>' && (i == 0 || text[i - 1] != '='))) depth = System.Math.Max(0, depth - 1);
            else if (c == separator && depth == 0)
            {
                parts.Add(text.Substring(start, i - start));
                start = i + 1;
            }
        }

        var last = text.Substring(start);
        if (last.Trim().Length > 0 || parts.Count > 0) parts.Add(last);
        return parts.Where(p => p.Trim().Length > 0).ToList();
    }

    internal static int FindClosing(string s, int open, char openChar, char closeChar)
    {
        var depth = 0;
        for (var i = open; i < s.Length; i++)
        {
            if (s[i] == openChar) depth++;
            else if (s[i] == closeChar && !(closeChar == '>' && i > 0 && s[i - 1] == '='))
            {
                depth--;
                if (depth == 0) return i;
            }
        }

        return -1;
    }

    private static int IndexOfTopLevel(string s, char target)
    {
        var depth = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is '(' or '<' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}' || (c == '>' && (i == 0 || s[i - 1] != '='))) depth = System.Math.Max(0, depth - 1);
            else if (c == target && depth == 0)
            {
                if (target == '=' && i + 1 < s.Length && s[i + 1] == '>') continue;
                return i;
            }
        }

        return -1;
    }

    private static int SkipSpaces(string s, int pos)
    {
        while (pos < s.Length && char.IsWhiteSpace(s[pos])) pos++;
        return pos;
    }

    private static string StripLeadingAttributes(string s)
    {
        var t = s.TrimStart();
        while (t.StartsWith("[", StringComparison.Ordinal))
        {
            var close = FindClosing(t, 0, '[', ']');
            if (close < 0) break;
            t = t.Substring(close + 1).TrimStart();
        }

        return t;
    }

    private static string StripParenthesised(string s)
    {
        var open = s.IndexOf('(');
        return open < 0 ? s : s.Substring(0, open);
    }

    private static string CollapseWhitespace(string s) => Regex.Replace(s, @"\s+", " ").Trim();

    /// <summary>"Ns.Base&lt;T&gt;" → "Base"; "global::X.Y" → "Y"; "a.b.C" → "C".</summary>
    internal static string SimpleTypeName(string text)
    {
        var t = text.Trim();
        var angle = t.IndexOf('<');
        if (angle >= 0) t = t.Substring(0, angle);
        var bracket = t.IndexOf('[');
        if (bracket >= 0) t = t.Substring(0, bracket);
        t = t.Replace("global::", string.Empty).Trim().TrimEnd('?');
        var dot = t.LastIndexOf('.');
        if (dot >= 0) t = t.Substring(dot + 1);
        return Regex.IsMatch(t, @"^[A-Za-z_$][\w$]*$") ? t : string.Empty;
    }

    /// <summary>Single-spaced type text: "Dictionary&lt;string, int&gt;".</summary>
    internal static string NormalizeTypeText(string type)
    {
        var t = Regex.Replace(type.Trim(), @"\s+", " ");
        t = Regex.Replace(t, @"\s*([<\[\(])\s*", "$1");
        t = Regex.Replace(t, @"\s+([>\]\)?])", "$1");
        t = Regex.Replace(t, @"\s*,\s*", ", ");
        return t.Trim().TrimEnd(';').Trim();
    }

    private static string FormatParameters(string parameters, Func<string, string?> format)
    {
        var parts = SplitTopLevel(parameters, ',').Select(format).Where(p => !string.IsNullOrEmpty(p)).Select(p => NormalizeTypeText(p!)).ToList();
        return string.Join(", ", parts);
    }
}
