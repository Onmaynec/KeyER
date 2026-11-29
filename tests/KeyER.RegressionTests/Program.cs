using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using KeyER;

internal static partial class Program
{
    private static int _passed;

    private static async Task<int> Main(string[] args)
    {
        if (args.Contains("--studio-preview"))
            return await GenerateStudioPreviewAsync();

        try
        {
            await Check("Unicode, line breaks and tabs", UnicodeAndLines);
            await Check("Text: random typo correction (100 seeds)", RandomTypos);
            await Check("Code: no unexpected changes in plain editor", CodeAndLines);
            await Check("Code 0.3: exact lexical plans across 15 languages", CodePlanning);
            await Check("Code 0.3: multi-line comments, strings and nesting", CodeLexicalContexts);
            await Check("Code 0.3: accuracy with deliberate identifier typos and reviews", CodeTypingAccuracy);
            await Check("Code 0.3: contextual pauses and manual language selection", CodeTimingAndOverride);
            await Check("Text v0.2: delayed multiword repairs and all correction strategies", HumanTextCorrections);
            await Check("Text v0.2: chat, tabs, lists, mixed Unicode", HumanTextFormats);
            await Check("Text v0.2: smooth speed and paragraph breaks", HumanTextTiming);
            await Check("Text v0.2: short and long words, digits and familiar pairs", HumanTextCadenceRules);
            await Check("Foreground loss prevents further keystrokes", ForegroundLoss);
            await Check("Reliability 0.8: compatible target diagnostic states", CompatibilityMatrix);
            await Check("Reliability 0.8: stop on unexpected modifiers", UnexpectedModifiers);
            await Check("Reliability 0.8: no retry after interrupted session", InterruptedSessionRestart);
            await Check("Reliability 0.8: privacy-safe completion and interruption reports", SessionReportValidation);
            await Check("Stop cancels future keystrokes", CancelDuringTyping);
            await Check("Pause/resume and stop during pause", PauseAndStop);
            await Check("Global hotkeys do not accidentally require Win", Hotkeys);
            await Check("Start waits for hotkey modifiers to be released", ModifierRelease);
            await Check("Start rejects unrelated window", RejectWrongWindow);
            await Check("Settings validation handles malformed values", SettingsValidation);
            await Check("Stable 1.0: settings primary/backup recovery", StableSettingsRecovery);
            await Check("Stable 1.0: safe migration without custom profile loss", StableMigration);
            await Check("Stable 1.0: interrupted save never replaces a valid backup", StableSettingsProtection);
            await Check("Stable 1.0: cancelled startup never contacts target", StableCancelledStartup);
            await Check("Stable 1.0: multi-profile deterministic soak across Text/Code", StableSoak);
            await Check("Stable 1.0: atomic global-hotkey reconfiguration and rollback", StableHotkeyRollback);
            await Check("Beta 0.9: single-instance startup guard", BetaSingleInstance);
            await Check("Beta 0.9: atomic document saving", BetaAtomicWrite);
            await Check("Beta 0.9: sanitized support report", BetaSupportPrivacy);
            await Check("Studio 0.7: palette and appearance validation", StudioAppearanceValidation);
            await Check("Studio 0.7: unicode-aware find, wrap and match counts", StudioSearch);
            await Check("Studio 0.7: main window/settings construction on STA", StudioUiSmoke);
            await Check("Editor 1.2: stable syntax coloring without repaints or scrolling", EditorSyntaxStability);
            await Check("Editor 1.2: focus mode, code scrolling and line wrap", EditorFocusAndWrap);
            await Check("Editor 1.2: Ctrl+S direct save of opened documents", EditorSaveCurrent);
            await Check("Editor 1.2: monochrome dropdown contrast in both states", EditorDropdownPalette);
            await Check("Editor 1.2: run bar has no vertical overflow scrollbar", EditorRunBarLayout);
            await Check("IDE 0.4: same-user pipe roundtrip and session invalidation", IdePipeRoundTrip);
            await Check("IDE 0.4: verified mode remains opt-in", IdeSettingsSafety);
            await Check("Human 0.5: style presets and settings migration", HumanStylePresets);
            await Check("Human 0.5: concentration/recovery deterministic behavior", HumanFocus);
            await Check("Human 0.5: reversible lookback in Text and Code (400 runs)", HumanLookbacks);
            await Check("Humanizer 1.1: deterministic motor timing and bounded ranges", HumanizerTiming);
            await Check("Humanizer 1.1: bilingual keyboard adjacency and weighted mistakes", HumanizerKeyboard);
            await Check("Humanizer 1.1: controlled pauses, errors and parameter boundaries", HumanizerContexts);
            await Check("Humanizer 1.1: schema migration and natural profile without custom data loss", HumanizerMigration);
            await Check("Humanizer 1.1: precise seeded Text/Code output across profiles", HumanizerEndToEnd);
            await Check("Stability 1.2.1: session lifecycle blocks outdated transitions", SessionLifecycleRegression);
            await Check("Stability 1.2.1: externally cancelled engine and duplicate start", EngineCancellationRegression);
            await Check("Stability 1.2.1: intact Unicode graphemes in Text and Code", CompoundUnicodeRegression);
            await Check("Stability 1.2.1: invalid UTF-16 never reaches device", MalformedUnicodeRegression);
            await Check("Stability 1.2.1: focused control is part of target identity", FocusIdentityRegression);
            await Check("Stability 1.2.1: cancel in-flight IDE request and ignore late reply", IdeCancellationRegression);
            await Check("Stability 1.2.1: 100–200% DPI and multi-monitor geometry", WindowGeometryRegression);
            await Check("Stability 1.2.1: large documents and revision-based statistics", EditorStatisticsRegression);
            await Check("Stability 1.2.1: native editor large source and resize", EditorLargeDocumentUiRegression);
            await Check("Humanizer 4.0: 1024 exact and reproducible plan scenarios", HumanizerPlanScenarios);
            await Check("Humanizer 4.0: independent modules, uniform intervals and cancellation", HumanizerPlanModules);
            await Check("Humanizer 4.0: migration to schema 5", HumanizerPlanMigration);
            await Check("Code 2.0: protected literal families, depth and token classification", CodeIntelligenceLiterals);
            await Check("Code 2.0: 1200 lossless lexical fuzz scenarios and protected input", CodeIntelligenceFuzz);
            await Check("IDE v3: range opt-in and isolated pipe", IdeRangeOptIn);
            await Check("Editor Pro: whole word, regex, bounded replacement and Unicode", EditorProSearch);
            await Check("Editor Pro: BOM, EOL, empty save and external file conflicts", EditorProFileSafety);
            await Check("Editor Pro: native editor tabs, zoom, dirty close and session lock", EditorProTabs);
            await Check("Editor Pro: large uncolored buffers skip formatting", EditorProLargeSyntax);
            Console.WriteLine($"PASS: {_passed} regression checks");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine("FAILED: " + error);
            return 1;
        }
    }

    private static async Task Check(string name, Func<Task> test)
    {
        await test();
        _passed++;
        Console.WriteLine("[PASS] " + name);
    }

    private static readonly IntPtr Window = new(4242);

    private static TypingProfile Profile(decimal typo = 0m) => new()
    {
        Name = "Regression",
        CharactersPerMinute = 1200,
        SpeedVariationPercent = 0,
        TypoPercent = typo,
        LongPausePercent = 0,
        BurstPercent = 0,
        CursorReviewPercent = 0,
        LateCorrectionPercent = 100,
        CorrectionLagCharacters = 12
    };

    private static TypingEngine Engine(BufferDevice device, int seed = 42) =>
        new(device, (_, token) =>
        {
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, () => new Random(seed));

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Equal(string expected, string actual, string context)
    {
        if (expected == actual) return;
        var diff = 0;
        while (diff < expected.Length && diff < actual.Length && expected[diff] == actual[diff]) diff++;
        throw new Exception($"{context}: text differs at position {diff}, expected length={expected.Length}, actual length={actual.Length}.");
    }
}
