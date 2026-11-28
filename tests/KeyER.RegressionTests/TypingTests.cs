using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using KeyER;

internal static partial class Program
{
    private static async Task UnicodeAndLines()
    {
        const string source = "Привет, world 😀!\r\n\tстрока №2\r\n\r\nКонец.";
        var device = new BufferDevice();
        var engine = Engine(device);
        await engine.StartAsync(source, TypingMode.Text, Profile(), Window);
        Equal(source.Replace("\r\n", "\n"), device.Text, "Unicode output");
        Assert(device.Cursor == device.Text.Length, "Cursor should remain at the end.");
    }

    private static async Task RandomTypos()
    {
        const string source = "qwerty asdfgh zxcvbn hello world Длинноесловоиопечатки ЙЦУКЕНГШЩЗХЪ " +
                              "abcdefghijklmnopqrstuvwxyz имитацияПрограммиста ПриветМосква\r\n" +
                              "Another line with a few verylongwordsincludingseveralerrors and letters.\r\n" +
                              "Last line ending.";
        for (var seed = 0; seed < 100; seed++)
        {
            var device = new BufferDevice();
            var engine = Engine(device, seed);
            await engine.StartAsync(source, TypingMode.Text, Profile(30m), Window);
            Equal(source.Replace("\r\n", "\n"), device.Text, $"seed={seed}");
            Assert(device.Cursor == device.Text.Length, $"Cursor position seed={seed}");
        }
    }

    private static Task CodePlanning()
    {
        var samples = new (string filename, string source, CodeAnalyzer.Language expected)[]
        {
            ("hello.cs", "using System;\r\nclass A { string S = \"}\"; }\r\n", CodeAnalyzer.Language.CSharp),
            ("main.cpp", "#include <iostream>\nint main() { return 0; }\n", CodeAnalyzer.Language.Cpp),
            ("hello.py", "def f(x):\n    return x + 1\n", CodeAnalyzer.Language.Python),
            ("app.js", "function main() { return 1; }\n", CodeAnalyzer.Language.JavaScript),
            ("app.ts", "export const add = (a: number) => a + 1;\n", CodeAnalyzer.Language.TypeScript),
            ("main.go", "package main\nfunc main() {}\n", CodeAnalyzer.Language.Go),
            ("lib.rs", "pub fn greet() { println!(\"hi\"); }\n", CodeAnalyzer.Language.Rust),
            ("main.java", "class App { public static void main() {} }\n", CodeAnalyzer.Language.Java),
            ("index.html", "<html>\n<!-- note -->\n<div>Hello</div>\n</html>", CodeAnalyzer.Language.Html),
            ("style.css", "/* comment */\n.a { color: red; }\n", CodeAnalyzer.Language.Css),
            ("app.json", "{\"text\": \"} not brace\", \"count\": 2}", CodeAnalyzer.Language.Json),
            ("schema.sql", "SELECT id FROM users WHERE id = 7;\n", CodeAnalyzer.Language.Sql),
            ("build.sh", "#!/bin/bash\nprintf 'hello'\n", CodeAnalyzer.Language.Shell),
            ("app.ps1", "# powershell\nWrite-Host \"hello\"\n", CodeAnalyzer.Language.PowerShell),
            ("main.swift", "func main() { print(\"hi\") }\n", CodeAnalyzer.Language.Swift)
        };
        foreach (var (file, source, lang) in samples)
        {
            var plan = CodeAnalyzer.Analyze(source, file);
            Assert(plan.Language == lang, $"Language for {file}");
            Equal(source.Replace("\r\n", "\n"), plan.Reassemble(), $"reassemble {file}");
            foreach (var line in plan.Lines)
            {
                Equal(line.Text, string.Concat(line.Tokens.Select(x => x.Text)), $"tokens {file}:{line.Number}");
                Assert(line.Tokens.Select((x, i) => x.Offset == line.Tokens.Take(i).Sum(t => t.Text.Length)).All(x => x),
                    $"token offsets {file}:{line.Number}");
            }
        }
        Assert(CodeAnalyzer.Detect("note.py", "function foo() {}") == CodeAnalyzer.Language.Python,
            "File extension must win over heuristics");
        Assert(CodeAnalyzer.Detect(null, "def example():\n    pass\n") == CodeAnalyzer.Language.Python,
            "Python snippet detection");
        Assert(CodeAnalyzer.Analyze("anything", "a.py", CodeAnalyzer.Language.CSharp).Language ==
            CodeAnalyzer.Language.CSharp, "Manual language override must win");
        return Task.CompletedTask;
    }

    private static Task CodeLexicalContexts()
    {
        var csharp = CodeAnalyzer.Analyze(
            "class Outer {\n" +
            "  string txt = \"} // not a comment\";\n" +
            "  /* class Fake\n" +
            "     } hidden { */\n" +
            "  void Go() {\n" +
            "    // def hidden()\n" +
            "    return;\n" +
            "  }\n" +
            "}\n", "test.cs");
        Assert(csharp.Lines[1].Depth == 1, "String closing brace shouldn't change depth");
        Assert(csharp.Lines[2].Tokens.Any(t => t.Kind == CodeAnalyzer.TokenKind.Comment),
            "C# block comment opening");
        Assert(csharp.Lines[3].Tokens.Any(t => t.Kind == CodeAnalyzer.TokenKind.Comment),
            "C# continued block comment");
        Assert(csharp.Lines[4].Kind == CodeAnalyzer.LineKind.Function,
            "C# method line classification");
        Assert(csharp.Lines[6].Kind == CodeAnalyzer.LineKind.Return, "Return line classification");
        Assert(csharp.Lines[8].Depth == 0, "C# outer closing brace depth");

        var python = CodeAnalyzer.Analyze(
            "def example():\n" +
            "    text = \"\"\"class No\n" +
            "    def not_function():\n" +
            "    \"\"\"\n" +
            "    # class not_a_class\n" +
            "    return text\n", "example.py");
        Assert(python.Lines[0].Kind == CodeAnalyzer.LineKind.Function, "Python function");
        Assert(python.Lines[2].Tokens.All(t => t.Kind == CodeAnalyzer.TokenKind.String),
            "Python triple-quoted block");
        Assert(python.Lines[4].Kind == CodeAnalyzer.LineKind.Comment, "Python hash comment");
        Assert(python.Lines[5].Depth == 1, "Python indentation depth");

        var html = CodeAnalyzer.Analyze("<div>\n<!-- <b>\n  comment -->\n</div>", "index.html");
        Assert(html.Lines[1].Tokens.Single().Kind == CodeAnalyzer.TokenKind.Comment, "HTML comment");
        Assert(html.Lines[2].Tokens.Any(t => t.Kind == CodeAnalyzer.TokenKind.Comment), "HTML comment continuation");
        return Task.CompletedTask;
    }

    private static async Task CodeTypingAccuracy()
    {
        var examples = new (string name, string code)[]
        {
            ("Example.cs", "using System;\nclass Test {\n    static int Sum(int count) {\n        return count + 42;\n    }\n}\n"),
            ("script.py", "def greet(name):\n    message = 'Hello ' + name\n    if len(message) > 5:\n        print(message)\n"),
            ("site.html", "<!DOCTYPE html>\n<html><body><h1>Hi!</h1></body></html>\n"),
            ("data.json", "{\n  \"name\": \"KeyER\",\n  \"count\": 42,\n  \"active\": true\n}\n"),
            ("query.sql", "SELECT id, name FROM people WHERE active = 1;\n"),
            ("main.cpp", "#include <string>\nint main() { int answer = 42; return answer; }\n"),
            ("script.js", "function greet(name) {\n  return 'Hi ' + name;\n}\n")
        };
        foreach (var (file, code) in examples)
        {
            for (var seed = 0; seed < 25; seed++)
            {
                var profile = Profile(30m);
                profile.CodeReviewPercent = 25;
                profile.CodeLinePauseMilliseconds = 0;
                profile.CodeFunctionPauseMilliseconds = 0;
                profile.CodeBlockPauseMilliseconds = 0;
                profile.CodeSyntaxPauseMilliseconds = 0;
                var device = new BufferDevice();
                await Engine(device, seed).StartAsync(code, TypingMode.Code, profile,
                    Window, file);
                Equal(code, device.Text, $"Code typed {file}, seed={seed}");
                Assert(device.Cursor == device.Text.Length, $"Code caret {file}:{seed}");
            }
        }
    }

    private static async Task CodeTimingAndOverride()
    {
        var delays = new List<int>();
        var profile = Profile(0m);
        profile.CodeFunctionPauseMilliseconds = 500;
        profile.CodeBlockPauseMilliseconds = 300;
        profile.CodeLinePauseMilliseconds = 100;
        profile.CodeSyntaxPauseMilliseconds = 200;
        var device = new BufferDevice();
        var engine = new TypingEngine(device, (ms, cancellation) =>
        {
            cancellation.ThrowIfCancellationRequested();
            delays.Add(ms);
            return Task.CompletedTask;
        }, () => new Random(2));
        const string source = "def example(name):\n    return 'Hello ' + name\n";
        await engine.StartAsync(source, TypingMode.Code, profile, Window,
            null, "Python");
        Equal(source, device.Text, "Manual Python typing");
        Assert(delays.Any(d => d >= 500), "Function planning pause expected");
        Assert(delays.Contains(100), "Line pause expected");
        Assert(delays.Any(d => d >= 200), "Syntax pause expected");
    }

    private static async Task HumanTextCorrections()
    {
        const string sample =
            "This extensive and interesting demonstration includes words and more words to trigger late repairs. " +
            "Программа печатает естественный русский текст при работе с несколькими словами подряд. " +
            "LongerOrdinaryWordsForCorrectionPositions allow repeated checks of the engine. " +
            "ёЁ Аа and a few more letters then emoji 😀 end.\n" +
            "Second paragraph with many individual words to ensure various errors are repaired correctly.";

        // Independently force Backspace, Delete, selection and mixed strategies.
        for (var strategy = 0; strategy < 4; strategy++)
        {
            var totalRepairs = 0;
            var totalDelete = 0;
            var totalSelection = 0;
            var totalBackspace = 0;

            for (var seed = 0; seed < 100; seed++)
            {
                var device = new BufferDevice();
                var profile = Profile(30m);
                profile.LateCorrectionPercent = 100;
                profile.LateCorrectionMaxWords = 3;
                profile.LateCorrectionMaxDistance = 180;
                profile.DeleteCorrectionPercent = strategy == 1 ? 100 : strategy == 3 ? 30 : 0;
                profile.SelectionCorrectionPercent = strategy == 2 ? 100 : strategy == 3 ? 30 : 0;
                var engine = Engine(device, seed);
                await engine.StartAsync(sample, TypingMode.Text, profile, Window);
                Equal(sample, device.Text, $"HumanText strategy={strategy}, seed={seed}");
                Assert(device.Cursor == device.Text.Length, $"Cursor strategy={strategy}, seed={seed}");
                totalRepairs += device.DeleteEvents + device.SelectionEvents + device.BackspaceEvents;
                totalDelete += device.DeleteEvents;
                totalSelection += device.SelectionEvents;
                totalBackspace += device.BackspaceEvents;
            }

            Assert(totalRepairs > 0, "Expected actual corrections to be simulated.");
            if (strategy == 0) Assert(totalBackspace > 0, "Backspace must be exercised.");
            if (strategy == 1) Assert(totalDelete > 0, "Delete must be exercised.");
            if (strategy == 2) Assert(totalSelection > 0, "Shift+Left selection must be exercised.");
            if (strategy == 3) Assert(totalDelete > 0 && totalSelection > 0 && totalBackspace > 0,
                "All repair strategies should be exercised in mixed mode.");
        }
    }

    private static async Task HumanTextFormats()
    {
        const string source = "- Купить молоко\n- Купить хлеб\n\nПривет, мир! 😀 café 👨‍👩‍👧‍👦\n\t* пункт два\nПоследняя строка.";
        var expected = source.Replace("\t", "    ");
        var device = new BufferDevice();
        var profile = Profile(0);
        profile.TextTab = TextTabMode.Spaces;
        profile.TabSpaces = 4;
        profile.TextEnter = TextEnterMode.ShiftEnter;
        await Engine(device).StartAsync(source, TypingMode.Text, profile, Window);
        Equal(expected, device.Text, "chat formatted text");
        Assert(device.ShiftEnterEvents == 5, $"Chat newline shortcut count: {device.ShiftEnterEvents}");
        Assert(device.Cursor == device.Text.Length, "Chat caret at end");

        var noErrors = new BufferDevice();
        await Engine(noErrors).StartAsync(source, TypingMode.Text, Profile(0), Window);
        Equal(source, noErrors.Text, "default literal tabs and newlines");
        Assert(noErrors.Events == System.Globalization.StringInfo.ParseCombiningCharacters(source).Length,
            "0% errors should emit one batch per text element, newline or tab");
    }

    private static async Task HumanTextTiming()
    {
        var intervals = new List<int>();
        var device = new BufferDevice();
        var profile = Profile(0);
        profile.SpeedSmoothingPercent = 18;
        profile.LongPausePercent = 0;
        profile.ParagraphPauseMinMilliseconds = 220;
        profile.ParagraphPauseMaxMilliseconds = 220;
        profile.BlockPauseMinMilliseconds = 700;
        profile.BlockPauseMaxMilliseconds = 700;
        profile.SentencePauseMinMilliseconds = 310;
        profile.SentencePauseMaxMilliseconds = 310;

        var engine = new TypingEngine(device,
            (ms, token) =>
            {
                token.ThrowIfCancellationRequested();
                intervals.Add(ms);
                return Task.CompletedTask;
            }, () => new Random(11));
        const string source = "Hi.\n\nThe lengthywordishere and 12345!\nEnd.";
        await engine.StartAsync(source, TypingMode.Text, profile, Window);
        Equal(source, device.Text, "timing example output");
        Assert(intervals.Contains(310), "Expected sentence pause");
        Assert(intervals.Contains(700), "Expected block pause");
        Assert(intervals.Any(x => x != intervals[0]), "Expected non-constant typing interval");

        // Deterministic input produces the same pause series.
        var otherIntervals = new List<int>();
        var another = new TypingEngine(new BufferDevice(),
            (ms, token) =>
            {
                token.ThrowIfCancellationRequested();
                otherIntervals.Add(ms);
                return Task.CompletedTask;
            }, () => new Random(11));
        await another.StartAsync(source, TypingMode.Text, profile, Window);
        Assert(intervals.SequenceEqual(otherIntervals), "Typing intervals should reproduce with the same seed.");
    }

    private static async Task HumanTextCadenceRules()
    {
        var profile = Profile(0);
        profile.SpeedVariationPercent = 0;
        profile.BurstPercent = 0;
        profile.FatiguePercent = 0;
        profile.ShortWordSpeedPercent = 220;
        profile.LongWordSpeedPercent = 50;
        profile.SpeedSmoothingPercent = 100;
        profile.DigitSlowdownPercent = 300;
        profile.PunctuationSlowdownPercent = 300;
        profile.FamiliarPairBoostPercent = 0;

        async Task<List<int>> Durations(string sample)
        {
            var measures = new List<int>();
            var engine = new TypingEngine(new BufferDevice(), (milliseconds, cancellation) =>
            {
                cancellation.ThrowIfCancellationRequested();
                measures.Add(milliseconds);
                return Task.CompletedTask;
            }, () => new Random(37));
            await engine.StartAsync(sample, TypingMode.Text, profile, Window);
            return measures;
        }

        var shortWord = await Durations("cat");
        var longWord = await Durations("abcdefghijklmnop");
        var regular = await Durations("abcde");
        var digits = await Durations("12345");
        var punctuation = await Durations("abcde;");
        Assert(shortWord.Average() < longWord.Average(), "Short words must be faster than long words with these profile settings.");
        Assert(digits.Average() > regular.Average(), "Digits should have an independent slowdown.");
        Assert(punctuation[^1] > punctuation[0], "Punctuation should slow the current symbol.");

        profile.FamiliarPairBoostPercent = 55;
        var familiar = await Durations("th");
        Assert(familiar.Count == 2 && familiar[1] < familiar[0], "Familiar 'th' pair should accelerate.");
    }

    private static async Task CodeAndLines()
    {
        const string source = "using System;\r\n\r\nclass Demo {\r\n    static void Main() {\r\n        Console.WriteLine(\"OK\");\r\n    }\r\n}\r\n";
        var device = new BufferDevice();
        var engine = Engine(device, 17);
        await engine.StartAsync(source, TypingMode.Code, Profile(30m), Window);
        Equal(source.Replace("\r\n", "\n"), device.Text, "code output");
    }

    private static async Task StableSoak()
    {
        const string text =
            "Hello, developer. Привет, программист! " +
            "Разнообразныеслова ипроверки. Unicode 😀 € — ёЁ.\n" +
            "This is the second paragraph: 42 tests, commas, dots and values. " +
            "VeryLongIdentifiersAndCompoundWordsAreUseful.\n";
        const string code =
            "using System;\nnamespace Test {\n" +
            "    // Stable typing across comments and strings\n" +
            "    static class Code {\n" +
            "        static string Name(int count) => \"value-\" + count;\n" +
            "    }\n}\n";

        var seeds = 0;
        foreach (var style in new[] { HumanStyle.Casual, HumanStyle.Developer,
                     HumanStyle.Professional })
        {
            for (var seed = 0; seed < 45; seed++)
            {
                var profile = AppSettings.MakeStylePreset("Stable soak", style);
                profile.CharactersPerMinute = 1000;
                profile.TypoPercent = 9m;
                profile.LongPausePercent = 0;
                profile.AttentionBreakPercent = 9;
                profile.LookbackPercent = 10;
                profile.CodeReviewPercent = 8;
                profile.CodeLinePauseMilliseconds = 0;
                profile.CodeFunctionPauseMilliseconds = 0;
                profile.CodeBlockPauseMilliseconds = 0;
                profile.CodeSyntaxPauseMilliseconds = 0;

                var textDevice = new BufferDevice();
                var textEngine = Engine(textDevice, 1000 + seed * 7 + (int)style * 101);
                await textEngine.StartAsync(text, TypingMode.Text, profile, Window);
                Assert(textEngine.LastOutcome == TypingOutcome.Completed,
                    $"Text soak outcome: {style}, {seed}");
                Equal(text, textDevice.Text, $"Text soak output: {style}, {seed}");
                Assert(textEngine.LastProcessedCharacters == text.Length,
                    "Completed Text must report all source units.");

                var codeDevice = new BufferDevice();
                var codeEngine = Engine(codeDevice, 2000 + seed * 11 + (int)style * 101);
                await codeEngine.StartAsync(code, TypingMode.Code, profile, Window,
                    "stable.cs");
                Assert(codeEngine.LastOutcome == TypingOutcome.Completed,
                    $"Code soak outcome: {style}, {seed}");
                Equal(code, codeDevice.Text, $"Code soak output: {style}, {seed}");
                Assert(codeEngine.LastProcessedCharacters == code.Length,
                    "Completed Code must report all source units.");
                seeds++;
            }
        }
        Assert(seeds == 135, "Stable soak must run across expected random seeds.");
    }
}
