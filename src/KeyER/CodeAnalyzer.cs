namespace KeyER;

/// <summary>
/// Conservative, lossless lexical analysis for a Code typing plan.
/// This is NOT a compiler AST. No source transformation is performed.
/// </summary>
internal static partial class CodeAnalyzer
{
    internal enum Language
    {
        Auto, CSharp, Cpp, C, Python, JavaScript, TypeScript, Java, Go, Rust,
        Html, Css, Json, Xml, Sql, PowerShell, Shell, Ruby, Php, Kotlin, Swift
    }

    internal enum TokenKind { Whitespace, Identifier, Keyword, Number, String, Comment, Operator, Punctuation, Markup }
    internal enum LineKind { Blank, Comment, Import, Type, Function, Control, Return, Declaration, Markup, Block, Statement }
    internal sealed record Token(int Offset, string Text, TokenKind Kind)
    {
        public int End => Offset + Text.Length;
    }
    internal sealed record Line(int Number, int Offset, string Text, int Indent, int Depth,
        LineKind Kind, IReadOnlyList<Token> Tokens);
    internal sealed record Plan(Language Language, IReadOnlyList<Line> Lines)
    {
        public string Reassemble() => string.Join("\n", Lines.Select(x => x.Text));
    }

    private static readonly Dictionary<string, Language> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".cs"] = Language.CSharp, [".cpp"] = Language.Cpp, [".cxx"] = Language.Cpp,
        [".cc"] = Language.Cpp, [".hpp"] = Language.Cpp, [".hxx"] = Language.Cpp,
        [".c"] = Language.C, [".h"] = Language.C, [".py"] = Language.Python,
        [".js"] = Language.JavaScript, [".jsx"] = Language.JavaScript,
        [".mjs"] = Language.JavaScript, [".ts"] = Language.TypeScript,
        [".tsx"] = Language.TypeScript, [".java"] = Language.Java,
        [".go"] = Language.Go, [".rs"] = Language.Rust,
        [".html"] = Language.Html, [".htm"] = Language.Html,
        [".css"] = Language.Css, [".json"] = Language.Json, [".jsonc"] = Language.Json,
        [".xml"] = Language.Xml, [".xaml"] = Language.Xml,
        [".sql"] = Language.Sql, [".ps1"] = Language.PowerShell,
        [".sh"] = Language.Shell, [".bash"] = Language.Shell,
        [".rb"] = Language.Ruby, [".php"] = Language.Php,
        [".kt"] = Language.Kotlin, [".kts"] = Language.Kotlin,
        [".swift"] = Language.Swift
    };

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "using", "namespace", "class", "struct", "interface", "record", "enum", "public", "private",
        "protected", "internal", "static", "void", "new", "return", "throw", "if", "else", "while",
        "for", "foreach", "switch", "case", "break", "continue", "try", "catch", "finally",
        "async", "await", "def", "import", "from", "as", "elif", "pass", "yield", "lambda",
        "with", "raise", "function", "const", "let", "var", "export", "default", "extends",
        "implements", "type", "fn", "pub", "use", "mod", "impl", "trait", "match",
        "func", "package", "select", "map", "range", "fun", "val", "object", "protocol",
        "SELECT", "FROM", "WHERE", "INSERT", "UPDATE", "CREATE", "TABLE", "JOIN",
        "DELETE", "WITH", "BEGIN", "END", "true", "false", "null", "None", "self",
        "this", "super", "int", "bool", "string", "float", "double", "char", "local"
    };

    internal static string Name(Language language) => language switch
    {
        Language.CSharp => "C#", Language.Cpp => "C++", Language.C => "C",
        Language.JavaScript => "JavaScript", Language.TypeScript => "TypeScript",
        Language.Python => "Python", Language.Html => "HTML", Language.Css => "CSS",
        Language.Json => "JSON", Language.Xml => "XML", Language.Sql => "SQL",
        Language.Go => "Go", Language.Rust => "Rust", Language.Java => "Java",
        Language.PowerShell => "PowerShell", Language.Shell => "Shell",
        Language.Ruby => "Ruby", Language.Php => "PHP",
        Language.Kotlin => "Kotlin", Language.Swift => "Swift", _ => "Авто"
    };

    internal static Language Detect(string? filename, string source, Language preferred = Language.Auto)
    {
        if (preferred != Language.Auto) return preferred;
        if (!string.IsNullOrWhiteSpace(filename) &&
            Extensions.TryGetValue(Path.GetExtension(filename), out var extension))
            return extension;
        var sample = source.Length > 10000 ? source[..10000] : source;
        if (sample.Contains("#include", StringComparison.Ordinal)) return Language.Cpp;
        if (sample.Contains("using System;", StringComparison.Ordinal)) return Language.CSharp;
        if (sample.Contains("namespace ", StringComparison.Ordinal) &&
            sample.Contains("class ", StringComparison.Ordinal)) return Language.CSharp;
        if (sample.Contains("def ", StringComparison.Ordinal) &&
            sample.Contains(":", StringComparison.Ordinal)) return Language.Python;
        if (sample.Contains("console.log(", StringComparison.Ordinal) ||
            sample.Contains("function ", StringComparison.Ordinal)) return Language.JavaScript;
        if (sample.Contains("<!DOCTYPE html", StringComparison.OrdinalIgnoreCase) ||
            sample.Contains("<html", StringComparison.OrdinalIgnoreCase)) return Language.Html;
        if (sample.Contains("<?xml", StringComparison.OrdinalIgnoreCase)) return Language.Xml;
        if (sample.Contains("SELECT ", StringComparison.OrdinalIgnoreCase) &&
            sample.Contains(" FROM ", StringComparison.OrdinalIgnoreCase)) return Language.Sql;
        if (sample.StartsWith("#!/bin/", StringComparison.Ordinal)) return Language.Shell;
        return Language.Auto;
    }

    internal static Plan Analyze(string source, string? filename = null, Language preferred = Language.Auto)
    {
        source = source.Replace("\r\n", "\n").Replace('\r', '\n');
        var language = Detect(filename, source, preferred);
        var pieces = source.Split('\n');
        var lines = new List<Line>(pieces.Length);
        var depth = 0;
        var offset = 0;
        var scanner = new Scanner(language);

        for (var n = 0; n < pieces.Length; n++)
        {
            var line = pieces[n];
            var tokens = scanner.Tokenize(line);
            var indent = 0;
            foreach (var ch in line)
            {
                if (ch == ' ') indent++;
                else if (ch == '\t') indent += 4;
                else break;
            }

            var first = tokens.FirstOrDefault(t => t.Kind != TokenKind.Whitespace);
            var kind = Classify(line, first, tokens, language);
            var effectiveDepth = IsIndentBased(language) ? indent / 4 : depth;
            if (!IsIndentBased(language))
            {
                foreach (var token in tokens)
                {
                    if (token.Kind is TokenKind.Comment or TokenKind.String or TokenKind.Markup) continue;
                    foreach (var ch in token.Text)
                    {
                        if (ch == '{') depth++;
                        else if (ch == '}') depth = Math.Max(0, depth - 1);
                    }
                }
                if (first?.Text == "}") effectiveDepth = Math.Max(0, effectiveDepth - 1);
            }

            lines.Add(new Line(n + 1, offset, line, indent, effectiveDepth, kind, tokens));
            offset += line.Length + 1;
        }

        return new Plan(language, lines);
    }

    private static bool IsIndentBased(Language language) =>
        language is Language.Python or Language.Ruby or Language.Shell;

    private static LineKind Classify(string line, Token? first, IReadOnlyList<Token> tokens, Language language)
    {
        if (string.IsNullOrWhiteSpace(line)) return LineKind.Blank;
        if (first is null) return LineKind.Blank;
        if (first.Kind == TokenKind.Comment) return LineKind.Comment;
        if (language is Language.Html or Language.Xml) return LineKind.Markup;
        if (first.Kind == TokenKind.String) return LineKind.Statement;
        // Never interpret a brace or parenthesis inside a literal/comment as
        // a declaration or block delimiter.
        var significant = tokens.Where(t => t.Kind is not (TokenKind.Whitespace or TokenKind.Comment or TokenKind.String)).ToArray();
        var trimmed = string.Concat(significant.Select(t => t.Text));
        var word = first.Text;

        if (trimmed.StartsWith("#include", StringComparison.Ordinal) ||
            trimmed.StartsWith("#import", StringComparison.Ordinal) ||
            word is "using" or "import" or "from" or "use" or "package")
            return LineKind.Import;

        if (significant.Where(t => t.Kind == TokenKind.Keyword).Any(
            t => t.Text is "class" or "struct" or "interface" or "enum" or "trait" or "record"))
            return LineKind.Type;

        if (word is "def" or "function" or "fn" or "func" ||
            (significant.Any(t => t.Text == "(") && significant.Any(t => t.Text == ")") &&
             (trimmed.EndsWith('{') || trimmed.EndsWith("=>", StringComparison.Ordinal)) &&
             !new[] { "if", "for", "while", "switch", "catch" }.Contains(word)))
            return LineKind.Function;

        if (word is "if" or "for" or "foreach" or "while" or "switch" or "elif" or
            "else" or "try" or "catch" or "finally" or "match" or "case" ||
            (language == Language.Sql && word.ToUpperInvariant() is "WHERE" or "JOIN"))
            return LineKind.Control;

        if (word is "return" or "yield" or "throw" or "raise") return LineKind.Return;
        if (trimmed is "{" or "}" or "};" or "end" ||
            trimmed.StartsWith("}", StringComparison.Ordinal))
            return LineKind.Block;

        if (word is "const" or "let" or "var" or "val" or "int" or "string" or
            "bool" or "float" or "double" or "char" ||
            (language == Language.Sql && word.ToUpperInvariant() is "INSERT" or "UPDATE" or "DELETE"))
            return LineKind.Declaration;

        return LineKind.Statement;
    }

}
