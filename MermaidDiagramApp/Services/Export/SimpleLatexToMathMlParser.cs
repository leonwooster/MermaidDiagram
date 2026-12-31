using System;
using System.Collections.Generic;
using System.Text;

namespace MermaidDiagramApp.Services.Export;

/// <summary>
/// A simple recursive-descent LaTeX math parser that produces MathML output.
/// Handles common constructs: fractions, roots, superscripts, subscripts,
/// Greek letters, \left/\right delimiters, and basic operators.
/// </summary>
public class SimpleLatexToMathMlParser
{
    private static readonly Dictionary<string, string> GreekLetters = new()
    {
        ["alpha"] = "\u03B1", ["beta"] = "\u03B2", ["gamma"] = "\u03B3",
        ["delta"] = "\u03B4", ["epsilon"] = "\u03B5", ["zeta"] = "\u03B6",
        ["eta"] = "\u03B7", ["theta"] = "\u03B8", ["iota"] = "\u03B9",
        ["kappa"] = "\u03BA", ["lambda"] = "\u03BB", ["mu"] = "\u03BC",
        ["nu"] = "\u03BD", ["xi"] = "\u03BE", ["pi"] = "\u03C0",
        ["rho"] = "\u03C1", ["sigma"] = "\u03C3", ["tau"] = "\u03C4",
        ["upsilon"] = "\u03C5", ["phi"] = "\u03C6", ["chi"] = "\u03C7",
        ["psi"] = "\u03C8", ["omega"] = "\u03C9",
        ["Gamma"] = "\u0393", ["Delta"] = "\u0394", ["Theta"] = "\u0398",
        ["Lambda"] = "\u039B", ["Xi"] = "\u039E", ["Pi"] = "\u03A0",
        ["Sigma"] = "\u03A3", ["Phi"] = "\u03A6", ["Psi"] = "\u03A8",
        ["Omega"] = "\u03A9",
        ["infty"] = "\u221E", ["pm"] = "\u00B1", ["mp"] = "\u2213",
        ["times"] = "\u00D7", ["div"] = "\u00F7", ["cdot"] = "\u22C5",
        ["leq"] = "\u2264", ["geq"] = "\u2265", ["neq"] = "\u2260",
        ["approx"] = "\u2248", ["equiv"] = "\u2261",
        ["sum"] = "\u2211", ["prod"] = "\u220F", ["int"] = "\u222B",
        ["partial"] = "\u2202", ["nabla"] = "\u2207",
        ["forall"] = "\u2200", ["exists"] = "\u2203",
        ["in"] = "\u2208", ["notin"] = "\u2209",
        ["subset"] = "\u2282", ["supset"] = "\u2283",
        ["cup"] = "\u222A", ["cap"] = "\u2229",
        ["to"] = "\u2192", ["rightarrow"] = "\u2192", ["leftarrow"] = "\u2190",
        ["Rightarrow"] = "\u21D2", ["Leftarrow"] = "\u21D0",
        ["ldots"] = "\u2026", ["cdots"] = "\u22EF",
    };

    private static readonly Dictionary<string, string> Operators = new()
    {
        ["sin"] = "sin", ["cos"] = "cos", ["tan"] = "tan",
        ["log"] = "log", ["ln"] = "ln", ["exp"] = "exp",
        ["lim"] = "lim", ["max"] = "max", ["min"] = "min",
    };

    private string _input = "";
    private int _pos;

    /// <summary>
    /// Converts a LaTeX math expression to MathML.
    /// Returns null if parsing fails.
    /// </summary>
    public string? Convert(string latex)
    {
        if (string.IsNullOrWhiteSpace(latex))
            return null;

        try
        {
            _input = latex.Trim();
            _pos = 0;

            var sb = new StringBuilder();
            sb.Append("<math xmlns='http://www.w3.org/1998/Math/MathML'>");
            ParseExpressionList(sb);
            sb.Append("</math>");

            return sb.ToString();
        }
        catch
        {
            return null;
        }
    }

    private void ParseExpressionList(StringBuilder sb)
    {
        while (_pos < _input.Length)
        {
            char c = _input[_pos];
            if (c == '}') break; // end of group
            if (c == '&') { _pos++; continue; } // table column separator
            ParseAtom(sb);
        }
    }

    private void ParseAtom(StringBuilder sb)
    {
        if (_pos >= _input.Length) return;

        char c = _input[_pos];

        // Skip whitespace
        if (char.IsWhiteSpace(c)) { _pos++; return; }

        string baseMathMl;

        if (c == '{')
        {
            baseMathMl = ParseGroup();
        }
        else if (c == '\\')
        {
            baseMathMl = ParseCommand(sb);
            if (baseMathMl == null) return; // command handled inline
        }
        else if (char.IsLetter(c))
        {
            baseMathMl = $"<mi>{c}</mi>";
            _pos++;
        }
        else if (char.IsDigit(c))
        {
            baseMathMl = ParseNumber();
        }
        else if (c == '+' || c == '-' || c == '=' || c == '<' || c == '>' || c == '!' || c == ',' || c == ';' || c == ':')
        {
            baseMathMl = $"<mo>{c}</mo>";
            _pos++;
        }
        else if (c == '(' || c == ')' || c == '[' || c == ']' || c == '|')
        {
            baseMathMl = $"<mo>{c}</mo>";
            _pos++;
        }
        else if (c == '^' || c == '_')
        {
            // Should not reach here as base; skip
            _pos++;
            return;
        }
        else
        {
            baseMathMl = $"<mo>{EscapeXml(c.ToString())}</mo>";
            _pos++;
        }

        // Check for superscript/subscript after the base
        baseMathMl = CheckScripts(baseMathMl);
        sb.Append(baseMathMl);
    }

    private string CheckScripts(string baseMathMl)
    {
        SkipWhitespace();
        if (_pos >= _input.Length) return baseMathMl;

        bool hasSup = false, hasSub = false;
        string? sup = null, sub = null;

        // Check for ^ and _ in any order
        while (_pos < _input.Length && (_input[_pos] == '^' || _input[_pos] == '_'))
        {
            if (_input[_pos] == '^')
            {
                _pos++;
                hasSup = true;
                sup = ParseSingleToken();
            }
            else if (_input[_pos] == '_')
            {
                _pos++;
                hasSub = true;
                sub = ParseSingleToken();
            }
            SkipWhitespace();
        }

        if (hasSup && hasSub)
            return $"<msubsup>{baseMathMl}{sub}{sup}</msubsup>";
        if (hasSup)
            return $"<msup>{baseMathMl}{sup}</msup>";
        if (hasSub)
            return $"<msub>{baseMathMl}{sub}</msub>";

        return baseMathMl;
    }

    private string ParseSingleToken()
    {
        SkipWhitespace();
        if (_pos >= _input.Length) return "<mrow></mrow>";

        if (_input[_pos] == '{')
        {
            return ParseGroup();
        }
        else if (_input[_pos] == '\\')
        {
            var sb = new StringBuilder();
            var result = ParseCommand(sb);
            if (result != null) return result;
            return sb.ToString();
        }
        else if (char.IsDigit(_input[_pos]))
        {
            return ParseNumber();
        }
        else if (char.IsLetter(_input[_pos]))
        {
            var ch = _input[_pos]; _pos++;
            return $"<mi>{ch}</mi>";
        }
        else
        {
            var ch = _input[_pos]; _pos++;
            return $"<mo>{EscapeXml(ch.ToString())}</mo>";
        }
    }

    private string ParseGroup()
    {
        _pos++; // skip '{'
        var sb = new StringBuilder();
        sb.Append("<mrow>");
        ParseExpressionList(sb);
        sb.Append("</mrow>");
        if (_pos < _input.Length && _input[_pos] == '}') _pos++;
        return sb.ToString();
    }

    /// <summary>
    /// Parses a \command. Returns the MathML string for the command, or null
    /// if it was written directly into the StringBuilder (for commands like \left/\right).
    /// </summary>
    private string? ParseCommand(StringBuilder sb)
    {
        _pos++; // skip '\'
        if (_pos >= _input.Length) return "<mo>\\</mo>";

        // Handle special single-char commands
        char next = _input[_pos];
        if (next == '\\') { _pos++; return null; } // line break in matrices
        if (next == ' ') { _pos++; return "<mspace width='0.25em'/>"; }
        if (next == ',') { _pos++; return "<mspace width='0.16667em'/>"; }
        if (next == ';') { _pos++; return "<mspace width='0.27778em'/>"; }
        if (next == '!') { _pos++; return "<mspace width='-0.16667em'/>"; }
        if (!char.IsLetter(next)) { _pos++; return $"<mo>{EscapeXml(next.ToString())}</mo>"; } // escaped symbol, e.g. \{ \} \%

        // Read command name
        var cmdSb = new StringBuilder();
        while (_pos < _input.Length && char.IsLetter(_input[_pos]))
        {
            cmdSb.Append(_input[_pos]);
            _pos++;
        }
        string cmd = cmdSb.ToString();

        // Handle known commands
        switch (cmd)
        {
            case "frac":
                return ParseFrac();
            case "sqrt":
                return ParseSqrt();
            case "left":
                return ParseLeftRight(sb);
            case "right":
                // Should be consumed by ParseLeftRight, but handle gracefully
                SkipWhitespace();
                if (_pos < _input.Length)
                {
                    _pos++; // skip the delimiter
                }
                return null;
            case "begin":
                return ParseEnvironment();
            case "text":
            case "mathrm":
            case "textrm":
                SkipWhitespace();
                var textContent = ParseSingleToken();
                return $"<mtext>{StripMrowTags(textContent)}</mtext>";
            case "mathbf":
            case "textbf":
            case "boldsymbol":
                SkipWhitespace();
                return ParseSingleToken(); // simplified - just render content
            default:
                // Check Greek letters and symbols
                if (GreekLetters.TryGetValue(cmd, out var symbol))
                    return $"<mi>{symbol}</mi>";
                if (Operators.TryGetValue(cmd, out var op))
                    return $"<mo>{op}</mo>";
                // Unknown command - fail so callers fall back to the literal LaTeX source
                // rather than emitting a misleading equation.
                throw new FormatException($"Unsupported LaTeX command: \\{cmd}");
        }
    }

    private string ParseFrac()
    {
        SkipWhitespace();
        string numerator = ParseSingleToken();
        SkipWhitespace();
        string denominator = ParseSingleToken();
        return $"<mfrac>{numerator}{denominator}</mfrac>";
    }

    private string ParseSqrt()
    {
        SkipWhitespace();
        // Check for optional [n] for nth root
        if (_pos < _input.Length && _input[_pos] == '[')
        {
            _pos++; // skip [
            var degreeSb = new StringBuilder();
            while (_pos < _input.Length && _input[_pos] != ']')
            {
                degreeSb.Append(_input[_pos]);
                _pos++;
            }
            if (_pos < _input.Length) _pos++; // skip ]
            SkipWhitespace();
            string radicand = ParseSingleToken();
            string degree = $"<mn>{degreeSb}</mn>";
            return $"<mroot>{radicand}{degree}</mroot>";
        }

        string content = ParseSingleToken();
        return $"<msqrt>{content}</msqrt>";
    }

    private string? ParseLeftRight(StringBuilder sb)
    {
        SkipWhitespace();
        // Read left delimiter
        string leftDelim = ".";
        if (_pos < _input.Length)
        {
            if (_input[_pos] == '\\')
            {
                _pos++;
                // handle \{ or \|
                if (_pos < _input.Length)
                {
                    leftDelim = _input[_pos].ToString();
                    _pos++;
                }
            }
            else
            {
                leftDelim = _input[_pos].ToString();
                _pos++;
            }
        }

        // Parse content until \right
        var contentSb = new StringBuilder();
        contentSb.Append("<mrow>");
        if (leftDelim != ".")
            contentSb.Append($"<mo>{EscapeXml(MapDelimiter(leftDelim))}</mo>");

        // Parse until we hit \right
        while (_pos < _input.Length)
        {
            SkipWhitespace();
            if (_pos + 5 < _input.Length && _input.Substring(_pos, 6) == "\\right")
            {
                _pos += 6; // skip \right
                SkipWhitespace();
                string rightDelim = ".";
                if (_pos < _input.Length)
                {
                    if (_input[_pos] == '\\')
                    {
                        _pos++;
                        if (_pos < _input.Length) { rightDelim = _input[_pos].ToString(); _pos++; }
                    }
                    else
                    {
                        rightDelim = _input[_pos].ToString();
                        _pos++;
                    }
                }
                if (rightDelim != ".")
                    contentSb.Append($"<mo>{EscapeXml(MapDelimiter(rightDelim))}</mo>");
                break;
            }
            ParseAtom(contentSb);
        }

        contentSb.Append("</mrow>");
        sb.Append(contentSb);
        return null;
    }

    private string ParseEnvironment()
    {
        SkipWhitespace();
        // Read {envname}
        if (_pos < _input.Length && _input[_pos] == '{') _pos++;
        var envSb = new StringBuilder();
        while (_pos < _input.Length && _input[_pos] != '}')
        {
            envSb.Append(_input[_pos]);
            _pos++;
        }
        if (_pos < _input.Length) _pos++; // skip }

        string env = envSb.ToString();

        // Parse matrix-like environments
        if (env.Contains("matrix") || env == "array" || env == "cases")
        {
            return ParseMatrix(env);
        }

        // Skip to \end{envname}
        string endTag = $"\\end{{{env}}}";
        int endIdx = _input.IndexOf(endTag, _pos, StringComparison.Ordinal);
        if (endIdx >= 0)
        {
            var content = _input.Substring(_pos, endIdx - _pos);
            _pos = endIdx + endTag.Length;
            return $"<mtext>{EscapeXml(content)}</mtext>";
        }

        return "<mrow></mrow>";
    }

    private string ParseMatrix(string env)
    {
        // Collect content until \end{env}
        string endTag = $"\\end{{{env}}}";
        int endIdx = _input.IndexOf(endTag, _pos, StringComparison.Ordinal);
        if (endIdx < 0) return "<mrow></mrow>";

        var matrixContent = _input.Substring(_pos, endIdx - _pos);
        _pos = endIdx + endTag.Length;

        // Parse rows (separated by \\) and columns (separated by &)
        var rows = matrixContent.Split(new[] { "\\\\" }, StringSplitOptions.RemoveEmptyEntries);
        var mtableSb = new StringBuilder();
        mtableSb.Append("<mtable>");
        foreach (var row in rows)
        {
            mtableSb.Append("<mtr>");
            var cols = row.Split('&');
            foreach (var col in cols)
            {
                mtableSb.Append("<mtd>");
                // Parse the cell content
                var cellParser = new SimpleLatexToMathMlParser();
                cellParser._input = col.Trim();
                cellParser._pos = 0;
                var cellSb = new StringBuilder();
                cellParser.ParseExpressionList(cellSb);
                mtableSb.Append(cellSb);
                mtableSb.Append("</mtd>");
            }
            mtableSb.Append("</mtr>");
        }
        mtableSb.Append("</mtable>");

        // Wrap in delimiters for pmatrix, bmatrix, etc.
        string result = mtableSb.ToString();
        if (env == "pmatrix") result = $"<mrow><mo>(</mo>{result}<mo>)</mo></mrow>";
        else if (env == "bmatrix") result = $"<mrow><mo>[</mo>{result}<mo>]</mo></mrow>";
        else if (env == "Bmatrix") result = $"<mrow><mo>{{</mo>{result}<mo>}}</mo></mrow>";
        else if (env == "vmatrix") result = $"<mrow><mo>|</mo>{result}<mo>|</mo></mrow>";
        else if (env == "cases") result = $"<mrow><mo>{{</mo>{result}</mrow>";

        return result;
    }

    private string ParseNumber()
    {
        var numSb = new StringBuilder();
        while (_pos < _input.Length && (char.IsDigit(_input[_pos]) || _input[_pos] == '.'))
        {
            numSb.Append(_input[_pos]);
            _pos++;
        }
        return $"<mn>{numSb}</mn>";
    }

    private void SkipWhitespace()
    {
        while (_pos < _input.Length && char.IsWhiteSpace(_input[_pos]))
            _pos++;
    }

    private static string MapDelimiter(string d) => d switch
    {
        "{" => "{",
        "}" => "}",
        "|" => "|",
        _ => d
    };

    private static string EscapeXml(string s) => s
        .Replace("&", "&amp;")
        .Replace("<", "&lt;")
        .Replace(">", "&gt;");

    private static string StripMrowTags(string s) => s
        .Replace("<mrow>", "").Replace("</mrow>", "");
}
