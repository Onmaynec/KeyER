using KeyER;

internal static partial class Program
{
    private static async Task HumanizerPlanScenarios()
    {
        string[] texts =
        [
            "Short words and substantially longer words.\r\nПроверка текста, 123!\n\tEnd.",
            "Ame\u0301lie 👩🏽‍💻 🇷🇺\r\nhello world\t漢字\nПривет ёжик\n",
            "Repeated letters: Mississippi; ordinary words, extra spaces.\n\nlast line",
            "Hello world and many different ordinary words with repeated letters and numbers 012345."
        ];
        string[] code =
        [
            "namespace Example {\r\n    class Sample { int number = 42; }\r\n}\n",
            "// e\u0301 and 👩🏽‍💻\nvar result = \"тест 👋\";\n\treturn result;\n",
            "def get_result(value):\n\tif value > 1:\n\t\treturn value\n\n",
            "const ordinaryIdentifier = 42;\nfunction getValue() { return ordinaryIdentifier; }"
        ];
        for (var i = 0; i < 1024; i++)
        {
            var mode = (TypingMode)(i % 2);
            var index = (i / 2) % 4;
            var variant = (i / 8) % 8;
            var p = variant switch
            {
                0 => AppSettings.UniformPreset(),
                1 => AppSettings.AccuratePreset(),
                2 => AppSettings.NaturalPreset(),
                3 => AppSettings.MakeStylePreset("slow", HumanStyle.Beginner),
                4 => AppSettings.MakeStylePreset("fast", HumanStyle.Professional),
                _ => Profile(30m)
            };
            p.UseFixedSeed = true;
            p.FixedSeed = i * 7919 - 500000;
            p.TextTab = i % 3 == 0 ? TextTabMode.Spaces : TextTabMode.Tab;
            p.TextEnter = i % 3 == 1 ? TextEnterMode.ShiftEnter : TextEnterMode.Enter;
            if (variant >= 5)
            {
                p.LateCorrectionPercent = 100;
                p.LookbackPercent = 30;
                p.CodeReviewPercent = 20;
                p.EnableAttention = variant != 6;
                p.EnableRhythm = variant != 7;
                p.ClearAutoIndent = i % 5 == 0;
            }
            string source = mode == TypingMode.Text ? texts[index] : code[index];
            string file = index == 2 ? "example.py" : "example.cs";
            var plan = new TypingPlan(source, mode, p, file);
            var one = await PlanSimulator.PreviewAsync(plan, p.FixedSeed);
            var two = await PlanSimulator.PreviewAsync(plan, p.FixedSeed);
            Assert(one.ExactResult, $"Plan {i}: simulation must preserve exact text and caret.");
            Assert(one == two, $"Plan {i}: same seed must generate the same action fingerprint.");
            Assert(one.DurationMilliseconds > 0 && one.InputActions > 0 && one.DelayActions > 0,
                "Plan metrics must reflect actual actions.");
            if (i % 16 < 2 && !p.ClearAutoIndent)
            {
                var device = new BufferDevice();
                long elapsed = 0;
                var engine = new TypingEngine(device, (ms, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    elapsed += ms;
                    return Task.CompletedTask;
                }, () => throw new InvalidOperationException("Fixed seed must bypass RNG factory."));
                await engine.StartAsync(source, mode, p, Window, file);
                Equal(plan.ExpectedText, device.Text, $"Plan execution {i}");
                Assert(elapsed == one.DurationMilliseconds && device.Events == one.InputActions,
                    "Physical executor and simulation must consume identical action streams.");
                Assert(engine.LastOutcome == TypingOutcome.Completed, "Plan must complete.");
            }
        }
        Console.WriteLine("Humanizer 4.0: 1024 exact seeded scenarios, each simulated twice.");
    }

    private static async Task HumanizerPlanModules()
    {
        var uniform = AppSettings.UniformPreset();
        uniform.CharactersPerMinute = 240;
        foreach (var mode in Enum.GetValues<TypingMode>())
        {
            var plan = new TypingPlan("ab\nc\t!", mode, uniform);
            var summary = await PlanSimulator.PreviewAsync(plan, 41);
            Assert(summary.ExactResult && summary.DurationMilliseconds == 6 * 250 &&
                summary.InputActions == 6 && summary.NavigationActions == 0, "Uniform plan.");
            var actions = new List<PlanAction>();
            await plan.StreamAsync(12, (action, _) => { actions.Add(action); return Task.CompletedTask; });
            Assert(actions.Where(a => a.Kind == PlanActionKind.Delay).All(a => a.Milliseconds == 250),
                "Uniform intervals must not depend on seed or context.");
        }

        var natural = AppSettings.NaturalPreset();
        natural.TypoPercent = 30;
        natural.EnableCorrections = false;
        natural.EnableReviews = false;
        natural.LookbackPercent = 30;
        natural.CodeReviewPercent = 20;
        const string sample = "ordinaryIdentifier ordinaryIdentifier repeatedCharacter.\n";
        foreach (var mode in Enum.GetValues<TypingMode>())
        {
            var plan = new TypingPlan(sample, mode, natural);
            var summary = await PlanSimulator.PreviewAsync(plan, 1);
            Assert(summary.ExactResult && summary.NavigationActions == 0 &&
                summary.InputActions == sample.Length, "Disabled edits must emit no edit actions.");
        }
        Assert(natural.TypoPercent == 30 && natural.CodeReviewPercent == 20,
            "Effective profile must not mutate user's configured parameters.");

        var attention = new HumanBehaviorModel(new TypingProfile
        {
            EnableAttention = false, ThinkingPausePercent = 100, AttentionBreakPercent = 100
        }, new Random(4));
        for (var i = 0; i < 200; i++)
            Assert(attention.NextSpeedFactor() == 1 && attention.NextAttentionBreakMilliseconds() == 0 &&
                attention.NextThinkingPauseMilliseconds() == 0, "Attention switch.");
        Assert(KeyboardLayouts.All.Count >= 2 &&
            KeyboardLayouts.All.Select(l => l.Id).Distinct().Count() == KeyboardLayouts.All.Count,
            "Layout descriptors must have unique IDs.");

        var snapshot = new TypingPlan(sample, TypingMode.Text, uniform);
        var before = await PlanSimulator.PreviewAsync(snapshot, 42);
        uniform.CharactersPerMinute = 20;
        var after = await PlanSimulator.PreviewAsync(snapshot, 42);
        Assert(before == after, "Plan must be insulated from live profile mutation.");

        using var cts = new CancellationTokenSource();
        var emitted = 0;
        try
        {
            await snapshot.StreamAsync(42, (_, _) =>
            {
                if (++emitted == 5) cts.Cancel();
                return Task.CompletedTask;
            }, cts.Token);
            throw new Exception("Cancelled plan unexpectedly completed.");
        }
        catch (OperationCanceledException) { }
        Assert(emitted == 5, "No action after cancellation.");
    }

    private static Task HumanizerPlanMigration()
    {
        var settings = new AppSettings
        {
            SettingsSchemaVersion = 4, SelectedProfile = "mine",
            Profiles = [new TypingProfile { Name = "mine", CharactersPerMinute = 333, TypoPercent = 9 }]
        };
        settings.Validate();
        Assert(settings.SettingsSchemaVersion == 5 && settings.GetProfile().CharactersPerMinute == 333 &&
            settings.GetProfile().TypoPercent == 9 && settings.GetProfile().EnableRhythm &&
            !settings.GetProfile().UseFixedSeed, "Migration must retain old configuration.");
        Assert(settings.Profiles.Any(p => p.Name == "Равномерный") &&
            settings.Profiles.Any(p => p.Name == "Точный (без опечаток)"), "Missing new presets.");
        var count = settings.Profiles.Count;
        settings.Validate();
        Assert(settings.Profiles.Count == count, "Migration must be idempotent.");
        return Task.CompletedTask;
    }
}
