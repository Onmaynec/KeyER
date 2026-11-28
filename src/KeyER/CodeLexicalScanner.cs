using System.Globalization;

namespace KeyER;

internal static partial class CodeAnalyzer
{
    // Conservative scanner. Protected literals are opaque: their contents
    // never participate in block depth, identifier corrections or reviews.
    private sealed class Scanner(Language language)
    {
        private enum EscapeMode { None, Backslash, Doubled, Backtick }
        private sealed record Literal(string Close, EscapeMode Escape, bool Multiline, bool LineStart = false, bool Interpolated = false);
        private int _interpolationDepth;
        private char _interpolationQuote;
        private Literal? _literal;
        private string? _commentOpen, _commentClose;
        private int _commentDepth;
        private bool _template;
        private readonly Stack<int> _templateFrames = new();
        private char _templateQuote;
        private bool _templateComment;

        private bool HashComments => language is Language.Python or Language.Shell or Language.Ruby or Language.PowerShell or Language.Php;
        private bool SlashComments => language is Language.Auto or Language.CSharp or Language.Cpp or Language.C or
            Language.JavaScript or Language.TypeScript or Language.Java or Language.Go or Language.Rust or Language.Json or
            Language.Php or Language.Kotlin or Language.Swift;
        private bool BlockComments => SlashComments || language is Language.Css or Language.Sql;
        private bool NestedComments => language is Language.Rust or Language.Kotlin or Language.Swift or Language.Sql;
        private bool Js => language is Language.JavaScript or Language.TypeScript;

        internal IReadOnlyList<Token> Tokenize(string line)
        {
            var list = new List<Token>();
            var i = 0;
            while (i < line.Length)
            {
                var start = i;
                TokenKind kind;
                if (_commentDepth > 0)
                {
                    ScanComment();
                    kind = TokenKind.Comment;
                }
                else if (_template)
                {
                    ScanTemplate();
                    kind = TokenKind.String;
                }
                else if (_literal is not null)
                {
                    ScanLiteral(i);
                    kind = TokenKind.String;
                }
                else if (char.IsWhiteSpace(line[i]))
                {
                    while (i < line.Length && char.IsWhiteSpace(line[i])) i++;
                    kind = TokenKind.Whitespace;
                }
                else if ((language is Language.Html or Language.Xml) && Starts("<!--"))
                {
                    StartComment("<!--", "-->");
                    kind = TokenKind.Comment;
                }
                else if (language == Language.PowerShell && Starts("<#"))
                {
                    StartComment("<#", "#>");
                    kind = TokenKind.Comment;
                }
                else if (BlockComments && Starts("/*"))
                {
                    StartComment("/*", "*/");
                    kind = TokenKind.Comment;
                }
                else if ((SlashComments && Starts("//")) ||
                    (HashComments && Starts("#")) || (language == Language.Sql && Starts("--")))
                {
                    i = line.Length;
                    kind = TokenKind.Comment;
                }
                else if (Js && Starts("`"))
                {
                    _template = true;
                    _templateFrames.Push(-1);
                    i++;
                    ScanTemplate();
                    kind = TokenKind.String;
                }
                else if (TryOpenLiteral(out var opener, out var literal))
                {
                    i += opener;
                    _literal = literal;
                    _interpolationDepth = 0;
                    _interpolationQuote = '\0';
                    ScanLiteral(i);
                    kind = TokenKind.String;
                }
                else if (Js && line[i] == '/' && IsRegexContext(list) && TryRegex())
                {
                    kind = TokenKind.String;
                }
                else if (language is Language.Html or Language.Xml)
                {
                    i++;
                    while (i < line.Length && line[i] is not ('<' or '>' or '\'' or '"') &&
                        !char.IsWhiteSpace(line[i])) i++;
                    kind = TokenKind.Markup;
                }
                else if (IsIdentifierStart(line[i]) ||
                    (language == Language.CSharp && line[i] == '@' && i + 1 < line.Length && IsIdentifierStart(line[i + 1])))
                {
                    i++;
                    while (i < line.Length && IsIdentifierPart(line[i])) i++;
                    var word = line[start..i];
                    kind = IsKeyword(word, language) ? TokenKind.Keyword : TokenKind.Identifier;
                }
                else if (char.IsAsciiDigit(line[i]))
                {
                    ScanNumber();
                    kind = TokenKind.Number;
                }
                else
                {
                    i++;
                    kind = "()[]{};,:".Contains(line[start]) ? TokenKind.Punctuation : TokenKind.Operator;
                    if (kind == TokenKind.Operator && i < line.Length &&
                        (line.AsSpan(start).StartsWith("=>", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith("->", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith("::", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith("==", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith("!=", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith("<=", StringComparison.Ordinal) ||
                         line.AsSpan(start).StartsWith(">=", StringComparison.Ordinal)))
                        i++;
                }
                // Every iteration consumes at least one code unit, including
                // unterminated or malformed constructs.
                list.Add(new Token(start, line[start..i], kind));
            }
            return list;

            bool Starts(string marker) => line.AsSpan(i).StartsWith(marker, StringComparison.Ordinal);
            void StartComment(string opening, string closing)
            {
                _commentOpen = opening;
                _commentClose = closing;
                _commentDepth = 1;
                i += opening.Length;
                ScanComment();
            }
            void ScanComment()
            {
                while (i < line.Length)
                {
                    if (Starts(_commentClose!))
                    {
                        i += _commentClose!.Length;
                        if (--_commentDepth == 0) return;
                    }
                    else if (NestedComments && Starts(_commentOpen!))
                    { _commentDepth++; i += _commentOpen!.Length; }
                    else i++;
                }
            }
            void ScanLiteral(int contentStart)
            {
                var current = _literal!;
                while (i < line.Length)
                {
                    if (current.Interpolated && _interpolationDepth > 0)
                    {
                        if (_interpolationQuote != '\0')
                        {
                            if (line[i] == '\\') { i = Math.Min(line.Length, i + 2); continue; }
                            if (line[i++] == _interpolationQuote) _interpolationQuote = '\0';
                            continue;
                        }
                        var ch = line[i++];
                        if (ch is '\'' or '"') _interpolationQuote = ch;
                        else if (ch == '{') _interpolationDepth++;
                        else if (ch == '}') _interpolationDepth--;
                        continue;
                    }
                    if (current.Interpolated && line[i] == '{')
                    {
                        if (Starts("{{")) i += 2;
                        else { i++; _interpolationDepth = 1; }
                        continue;
                    }
                    if ((current.Escape == EscapeMode.Backslash && line[i] == '\\') ||
                        (current.Escape == EscapeMode.Backtick && line[i] == '`'))
                    {
                        i = Math.Min(line.Length, i + 2);
                        continue;
                    }
                    if ((!current.LineStart || (i == 0 && contentStart == 0)) && Starts(current.Close))
                    {
                        i += current.Close.Length;
                        if (current.Escape == EscapeMode.Doubled && Starts(current.Close))
                        { i += current.Close.Length; continue; }
                        _literal = null;
                        return;
                    }
                    i++;
                }
                if (!current.Multiline) _literal = null;
            }
            bool TryOpenLiteral(out int length, out Literal literal)
            {
                length = 0; literal = null!;
                var rest = line.AsSpan(i);
                // C# raw strings with arbitrary quote count; verbatim strings
                // with doubled quotes, including @$ and $@ prefixes.
                if (language == Language.CSharp)
                {
                    var p = 0;
                    while (p < rest.Length && rest[p] == '$') p++;
                    var quotes = Count(rest, p, '"');
                    if (quotes >= 3)
                    { length = p + quotes; literal = new(new string('"', quotes), EscapeMode.None, true); return true; }
                    foreach (var prefix in new[] { "@$\"", "$@\"", "@\"" })
                        if (rest.StartsWith(prefix, StringComparison.Ordinal))
                        { length = prefix.Length; literal = new("\"", EscapeMode.Doubled, true, Interpolated: prefix.Contains('$')); return true; }
                    if (rest.StartsWith("$\"", StringComparison.Ordinal))
                    { length = 2; literal = new("\"", EscapeMode.Backslash, false, Interpolated: true); return true; }
                }
                if (language == Language.Cpp)
                {
                    foreach (var prefix in new[] { "u8R\"", "uR\"", "UR\"", "LR\"", "R\"" })
                    {
                        if (!rest.StartsWith(prefix, StringComparison.Ordinal)) continue;
                        var paren = rest.IndexOf('(');
                        if (paren < prefix.Length || paren - prefix.Length > 16) continue;
                        var delimiter = rest[prefix.Length..paren].ToString();
                        if (delimiter.Any(c => char.IsWhiteSpace(c) || c is '\\' or '(' or ')')) continue;
                        length = paren + 1;
                        literal = new(")" + delimiter + "\"", EscapeMode.None, true);
                        return true;
                    }
                }
                if (language == Language.Rust)
                {
                    var p = rest.StartsWith("br", StringComparison.Ordinal) ? 2 :
                        rest.StartsWith("r", StringComparison.Ordinal) ? 1 : 0;
                    if (p > 0)
                    {
                        var hashes = Count(rest, p, '#');
                        if (p + hashes < rest.Length && rest[p + hashes] == '"')
                        { length = p + hashes + 1; literal = new("\"" + new string('#', hashes), EscapeMode.None, true); return true; }
                    }
                    // Rust lifetime/label is not a character literal.
                    if (rest[0] == '\'' && rest.Length > 1 && IsIdentifierStart(rest[1]) &&
                        (rest.Length < 3 || rest[2] != '\'')) return false;
                }
                if (language == Language.Python)
                {
                    var p = 0;
                    while (p < rest.Length && p < 2 && "rRbBuUfF".Contains(rest[p])) p++;
                    if (p < rest.Length && rest[p] is '\'' or '"')
                    {
                        var q = rest[p];
                        var triple = Count(rest, p, q) >= 3;
                        length = p + (triple ? 3 : 1);
                        literal = new(new string(q, triple ? 3 : 1), EscapeMode.Backslash, triple,
                            Interpolated: rest[..p].IndexOfAny('f', 'F') >= 0);
                        return true;
                    }
                }
                if (language is Language.Java or Language.Kotlin or Language.Swift &&
                    rest.StartsWith("\"\"\"", StringComparison.Ordinal))
                { length = 3; literal = new("\"\"\"", language == Language.Kotlin ? EscapeMode.None : EscapeMode.Backslash, true); return true; }
                if (language == Language.Sql && rest[0] == '$')
                {
                    var end = 1;
                    while (end < rest.Length && (char.IsAsciiLetterOrDigit(rest[end]) || rest[end] == '_')) end++;
                    if (end < rest.Length && rest[end] == '$' &&
                        (end == 1 || !char.IsAsciiDigit(rest[1])))
                    { length = end + 1; literal = new(rest[..length].ToString(), EscapeMode.None, true); return true; }
                }
                if (language == Language.PowerShell && rest.Length >= 2 && rest[0] == '@' &&
                    rest[1] is '\'' or '"' && rest[2..].Trim().IsEmpty)
                { length = 2; literal = new(rest[1] + "@", EscapeMode.None, true, true); return true; }
                if (rest[0] is '\'' or '"' or '`')
                {
                    var q = rest[0];
                    length = 1;
                    var escape = language == Language.Sql ? EscapeMode.Doubled :
                        language == Language.PowerShell ? (q == '"' ? EscapeMode.Backtick : EscapeMode.Doubled) :
                        language == Language.Go && q == '`' ? EscapeMode.None : EscapeMode.Backslash;
                    literal = new(q.ToString(), escape, q == '`' || language is Language.Sql or Language.Rust);
                    return true;
                }
                return false;
            }
            void ScanTemplate()
            {
                // Frame -1 is template text; nonnegative frame is interpolation
                // brace depth. Nested templates push independent frames.
                while (i < line.Length && _templateFrames.Count > 0)
                {
                    if (_templateFrames.Peek() == -1)
                    {
                        if (line[i] == '\\') { i = Math.Min(line.Length, i + 2); continue; }
                        if (Starts("${")) { i += 2; _templateFrames.Push(1); continue; }
                        if (line[i++] == '`') _templateFrames.Pop();
                        continue;
                    }
                    if (_templateComment)
                    {
                        if (Starts("*/")) { i += 2; _templateComment = false; }
                        else i++;
                        continue;
                    }
                    if (_templateQuote != '\0')
                    {
                        if (line[i] == '\\') { i = Math.Min(line.Length, i + 2); continue; }
                        if (line[i++] == _templateQuote) _templateQuote = '\0';
                        continue;
                    }
                    if (Starts("//")) { i = line.Length; break; }
                    if (Starts("/*")) { i += 2; _templateComment = true; continue; }
                    var ch = line[i++];
                    if (ch is '\'' or '"') _templateQuote = ch;
                    else if (ch == '`') _templateFrames.Push(-1);
                    else if (ch == '{') _templateFrames.Push(_templateFrames.Pop() + 1);
                    else if (ch == '}')
                    {
                        var remaining = _templateFrames.Pop() - 1;
                        if (remaining > 0) _templateFrames.Push(remaining);
                    }
                }
                _template = _templateFrames.Count > 0;
            }
            bool TryRegex()
            {
                var p = i + 1;
                var characterClass = false;
                while (p < line.Length)
                {
                    var c = line[p++];
                    if (c == '\\') { p++; continue; }
                    if (c == '[') characterClass = true;
                    else if (c == ']') characterClass = false;
                    else if (c == '/' && !characterClass)
                    {
                        while (p < line.Length && char.IsAsciiLetter(line[p])) p++;
                        i = p; return true;
                    }
                }
                return false;
            }
            void ScanNumber()
            {
                if (i + 1 < line.Length && line[i] == '0' && "xXbBoO".Contains(line[i + 1]))
                {
                    i += 2;
                    while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] == '_')) i++;
                    return;
                }
                while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
                if (i + 1 < line.Length && line[i] == '.' && char.IsAsciiDigit(line[i + 1]))
                {
                    i++;
                    while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
                }
                if (i < line.Length && line[i] is 'e' or 'E')
                {
                    var p = i + 1;
                    if (p < line.Length && line[p] is '+' or '-') p++;
                    if (p < line.Length && char.IsAsciiDigit(line[p]))
                    {
                        i = p + 1;
                        while (i < line.Length && (char.IsAsciiDigit(line[i]) || line[i] == '_')) i++;
                    }
                }
                while (i < line.Length && IsIdentifierPart(line[i])) i++;
            }
        }

        private static int Count(ReadOnlySpan<char> text, int start, char value)
        {
            var i = start;
            while (i < text.Length && text[i] == value) i++;
            return i - start;
        }

        private static bool IsRegexContext(List<Token> tokens)
        {
            var last = tokens.LastOrDefault(t => t.Kind is not (TokenKind.Whitespace or TokenKind.Comment));
            return last is null || last.Text is "=" or "(" or "[" or "{" or "," or ":" or ";" or "!" or "?" or "return" or "throw" or "=>";
        }

        private static bool IsIdentifierStart(char c) => c == '_' || char.IsLetter(c);
        private static bool IsIdentifierPart(char c) => IsIdentifierStart(c) || char.IsLetterOrDigit(c) ||
            char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;

        private static bool IsKeyword(string word, Language lang) =>
            lang == Language.Sql ? Keywords.Contains(word.ToUpperInvariant()) || Keywords.Contains(word.ToLowerInvariant()) :
            lang == Language.Json ? word is "true" or "false" or "null" :
            LanguageKeywords.TryGetValue(lang, out var set) ? set.Contains(word) : Keywords.Contains(word);
    }
}
