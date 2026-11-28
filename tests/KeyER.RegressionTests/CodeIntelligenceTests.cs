using KeyER;

internal static partial class Program
{
    private static Task CodeIntelligenceLiterals()
    {
        var cases = new (string File, string Source, string[] Protected)[]
        {
            ("test.cs", "class C {\nvar s = @\"quote \"\" } fake\";\nvar raw = \"\"\"\n} // fake\n\"\"\";\nvar v = $\"hello {Call(\"inner\")} tail\";\n}\n",
                ["@\"quote \"\" } fake\"", "} // fake", "$\"hello {Call(\"inner\")} tail\""]),
            ("test.cpp", "void f() {\nauto s = R\"tag(\n} /* not comment */\n)tag\";\n}\n",
                ["} /* not comment */", ")tag\""]),
            ("test.rs", "fn f() {\n/* outer /* inner */ } still outer */\nlet a = r##\" \" } fake \"##;\nlet b: &'static str = \"hello\";\n}\n",
                ["/* outer /* inner */ } still outer */", "r##\" \" } fake \"##"]),
            ("test.js", "function f() {\nconst r = /[}\\/]/g;\nconst t = `text ${call(`nested ${x}`)}\n} text`;\n}\n",
                ["/[}\\/]/g", "`text ${call(`nested ${x}`)}", "} text`"]),
            ("test.py", "def f():\n    value = rf\"\"\"\n    {call('}')} fake\n    \"\"\"\n    return value\n",
                ["    {call('}')} fake"]),
            ("test.sql", "select 'O''Brien', $tag$\n} -- opaque\n$tag$;\n/* outer /* inner */ } */\n",
                ["'O''Brien'", "} -- opaque", "/* outer /* inner */ } */"]),
            ("test.ps1", "Write-Host @\"\n} # opaque\n\"@\n<# comment\n} #>\n",
                ["} # opaque", "} #>"]),
            ("test.go", "func f() {\nx := `raw\n} // opaque\n`\n}\n", ["} // opaque"]),
            ("test.kt", "fun f() {\n/* outer /* inner */ } */\nval s = \"\"\"\n} opaque\n\"\"\"\n}\n",
                ["/* outer /* inner */ } */", "} opaque"])
        };
        foreach (var (file, source, protectedSpans) in cases)
        {
            var plan = CodeAnalyzer.Analyze(source, file);
            Equal(source, plan.Reassemble(), file);
            var tokens = plan.Lines.SelectMany(line => line.Tokens).ToArray();
            foreach (var span in protectedSpans)
                Assert(tokens.Any(t => t.Text.Contains(span, StringComparison.Ordinal) &&
                    t.Kind is CodeAnalyzer.TokenKind.String or CodeAnalyzer.TokenKind.Comment),
                    $"{file}: missing protected span {span}");
            Assert(plan.Lines[^1].Depth == 0, $"{file}: literal/comment braces must not change depth");
        }

        var numbers = CodeAnalyzer.Analyze("var a = 1.25e-3; var b = 0xFF; var c = 1..2;", "a.cs");
        var values = numbers.Lines[0].Tokens.Where(t => t.Kind == CodeAnalyzer.TokenKind.Number).Select(t => t.Text).ToArray();
        Assert(values.SequenceEqual(new[] { "1.25e-3", "0xFF", "1", "2" }), "Number boundaries.");
        var keywords = CodeAnalyzer.Analyze("def using():\n    return None", "test.py");
        Assert(keywords.Lines[0].Tokens.Any(t => t.Text == "using" &&
            t.Kind == CodeAnalyzer.TokenKind.Identifier), "Language-specific keywords.");
        Assert(keywords.Lines[1].Tokens.Any(t => t.Text == "None" &&
            t.Kind == CodeAnalyzer.TokenKind.Keyword), "Python literal keyword.");
        Assert(CodeAnalyzer.Analyze("select id From t", "test.sql").Lines[0].Tokens
            .Count(t => t.Kind == CodeAnalyzer.TokenKind.Keyword) == 2, "Case-insensitive SQL keywords.");
        return Task.CompletedTask;
    }

    private static async Task CodeIntelligenceFuzz()
    {
        var random = new Random(1400);
        string[] fragments = ["a", "if", "return", "None", "\\", "'", "\"", "`", "/*", "*/", "//", "#",
            "<!--", "-->", "(", "}", "{", "_", "\n", "\r\n", " ", "\t", "${", "👩🏽‍💻", "е\u0301",
            "12.3e-5", "r##\"", "$$", "\u0000", "=>", "?", "@"];
        var langs = Enum.GetValues<CodeAnalyzer.Language>();
        for (var scenario = 0; scenario < 1200; scenario++)
        {
            var source = string.Concat(Enumerable.Range(0, 8 + random.Next(70))
                .Select(_ => fragments[random.Next(fragments.Length)]));
            var plan = CodeAnalyzer.Analyze(source, preferred: langs[scenario % langs.Length]);
            var normalized = source.Replace("\r\n", "\n").Replace('\r', '\n');
            Equal(normalized, plan.Reassemble(), $"fuzz {scenario}");
            foreach (var line in plan.Lines)
            {
                var offset = 0;
                foreach (var token in line.Tokens)
                {
                    Assert(token.Offset == offset && token.Text.Length > 0 &&
                        token.End <= line.Text.Length, $"fuzz {scenario} spans");
                    Equal(line.Text[token.Offset..token.End], token.Text, "span content");
                    offset = token.End;
                }
                Assert(offset == line.Text.Length, "No lost code units.");
            }
        }

        // Even an aggressive profile must not intentionally mutate protected
        // literals, keywords, comments or numeric tokens.
        const string protectedCode = "return \"protected keyword\"; // another identifier\n42.1e-3";
        var p = new TypingProfile
        {
            TypoPercent = 30, CodeReviewPercent = 20, LookbackPercent = 30,
            EnableAttention = false, EnableContextPauses = false
        };
        for (var seed = 0; seed < 100; seed++)
        {
            var summary = await PlanSimulator.PreviewAsync(new TypingPlan(protectedCode, TypingMode.Code, p, "example.cs"), seed);
            Assert(summary.ExactResult && summary.NavigationActions == 0,
                "Protected code cannot emit correction or review gestures.");
        }
    }

    private static Task IdeRangeOptIn()
    {
        var profile = new TypingProfile();
        Assert(!profile.AllowExistingCodeRange, "Existing document insertion is opt-in.");
        profile.AllowExistingCodeRange = true;
        Assert(profile.Clone().AllowExistingCodeRange, "Snapshot preserves range permission.");
        Assert(IdeBridgeServer.PipeName.EndsWith(".v3", StringComparison.Ordinal), "Version-isolated pipe.");
        return Task.CompletedTask;
    }
}
