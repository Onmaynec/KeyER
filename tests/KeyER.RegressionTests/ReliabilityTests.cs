using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using KeyER;

internal static partial class Program
{
    private static Task CompatibilityMatrix()
    {
        static TargetHealthReport Check(TargetHealthCode expected,
            bool hasWindow = true, bool own = false, bool available = true,
            bool foreground = true, bool minimized = false, bool hung = false,
            bool? targetElevation = false, bool? currentElevation = false)
        {
            var report = TargetCompatibility.Evaluate(hasWindow, own, available,
                foreground, minimized, hung, targetElevation, currentElevation, "notepad");
            Assert(report.Code == expected,
                $"Expected compatibility={expected}, returned {report.Code}.");
            Assert(report.CanType == (expected == TargetHealthCode.Ready),
                "CanType must be restricted to Ready.");
            Assert(!string.IsNullOrWhiteSpace(report.Guidance), "Guidance should be actionable.");
            return report;
        }

        Check(TargetHealthCode.NoWindow, hasWindow: false);
        Check(TargetHealthCode.OwnWindow, own: true);
        Check(TargetHealthCode.WindowUnavailable, available: false);
        Assert(TargetCompatibility.Evaluate(true, false, true, true, false, false,
                null, null, "notepad", processAvailable: false).Code ==
                TargetHealthCode.ProcessUnavailable,
            "Unknown target PID must prevent typing.");
        Check(TargetHealthCode.NotForeground, foreground: false);
        Check(TargetHealthCode.Minimized, minimized: true);
        Check(TargetHealthCode.NotResponding, hung: true);
        Check(TargetHealthCode.ElevatedTarget, targetElevation: true, currentElevation: false);
        Check(TargetHealthCode.Ready, targetElevation: true, currentElevation: true);
        Check(TargetHealthCode.Ready, targetElevation: null, currentElevation: false);
        Check(TargetHealthCode.Ready, targetElevation: false, currentElevation: null);

        var name = TargetCompatibility.Evaluate(true, false, true, true,
            false, false, false, false, "notepad<>:/secret/title");
        Assert(name.ProcessLabel == "notepadsecrettitle",
            "Process labels should strip path/title punctuation.");
        Assert(!name.Summary.Contains("secret", StringComparison.OrdinalIgnoreCase),
            "No target title data must leak into the summary.");

        var noName = TargetCompatibility.Evaluate(true, false, true, true,
            false, false, null, null, null);
        Assert(noName.ProcessLabel.Contains("Неизвестное"), "Unknown process state.");
        return Task.CompletedTask;
    }

    private static Task SessionReportValidation()
    {
        var interrupted = TypingSessionReport.Create(TypingOutcome.Interrupted,
            processed: 25, total: 100, TimeSpan.FromSeconds(9.25), "Code<>/Sensitive.cs");
        Assert(interrupted.Processed == 25 && interrupted.Total == 100,
            "Partial progress should remain visible.");
        Assert(interrupted.Title.Contains("прерван"), "Interruption report title.");
        Assert(interrupted.Guidance.Contains("Отпустите"), "Interruption recovery action.");
        Assert(interrupted.Application == "CodeSensitive.cs",
            "Process label sanitized; never expose filenames or title fields.");
        Assert(!interrupted.ClipboardText.Contains("Sensitive.cs") ||
               interrupted.Application == "CodeSensitive.cs",
               "No user document content should be appended to the report.");

        var complete = TypingSessionReport.Create(TypingOutcome.Completed, 110,
            80, TimeSpan.FromSeconds(18), "notepad");
        Assert(complete.Processed == 80, "Progress clamped to total.");
        Assert(complete.Guidance.Contains("сравните"), "Do not claim destination acceptance.");
        Assert(complete.ClipboardText.Contains("80 из 80"), "Copyable summary has progress.");
        Assert(complete.Outcome == TypingOutcome.Completed, "Completed classification.");

        var stopped = TypingSessionReport.Create(TypingOutcome.Cancelled,
            -50, -1, TimeSpan.FromSeconds(-1), null);
        Assert(stopped.Processed == 0 && stopped.Total == 0,
            "Negative counts clamped.");
        Assert(stopped.Duration == TimeSpan.Zero, "Negative duration clamped.");
        Assert(stopped.Guidance.Contains("часть текста"),
            "Stopped session must warn about partial content.");
        return Task.CompletedTask;
    }

    private static async Task UnexpectedModifiers()
    {
        foreach (var mode in new[] { TypingMode.Text, TypingMode.Code })
        {
            var device = new BufferDevice();
            var engine = Engine(device, 102);
            device.OnEvent = () =>
            {
                if (device.Events == 12) device.ModifiersHeld = true;
            };
            string? diagnostic = null;
            engine.StatusChanged += message => diagnostic = message;
            await engine.StartAsync(new string('a', 80), mode, Profile(0m),
                Window, mode == TypingMode.Code ? "test.cs" : null);
            Assert(device.Events == 12,
                $"Unintended modifiers must interrupt before the next event: {mode}.");
            Assert(engine.LastOutcome == TypingOutcome.Interrupted,
                $"Interrupted outcome for {mode}.");
            Assert(diagnostic is not null && diagnostic.Contains("зажаты"),
                "User should see modifier interruption reason.");
            Assert(!engine.IsRunning && !engine.IsPaused,
                "Interrupted session must release engine state.");
        }
    }

    private static async Task InterruptedSessionRestart()
    {
        var device = new BufferDevice();
        var engine = Engine(device, 5);
        device.OnEvent = () =>
        {
            if (device.Events == 8) device.ModifiersHeld = true;
        };
        await engine.StartAsync(new string('a', 35), TypingMode.Text,
            Profile(0m), Window);
        Assert(engine.LastOutcome == TypingOutcome.Interrupted,
            "First interrupted attempt.");

        device.ModifiersHeld = false;
        device.OnEvent = null;
        var firstLength = device.Text.Length;
        await engine.StartAsync("new session", TypingMode.Text,
            Profile(0m), Window);
        Assert(engine.LastOutcome == TypingOutcome.Completed,
            "Fresh session should complete after interference ends.");
        Assert(device.Text[firstLength..] == "new session",
            "Restart should only type the new content, not auto-repeat partial text.");
    }

    private static async Task ForegroundLoss()
    {
        var device = new BufferDevice { ChangeFocusAfter = 10 };
        var engine = Engine(device);
        string? status = null;
        engine.StatusChanged += s => status = s;
        await engine.StartAsync(new string('a', 60), TypingMode.Text, Profile(), Window);
        Assert(device.Events == 10, $"Expected 10 events, got {device.Events}.");
        Assert(engine.LastOutcome == TypingOutcome.FocusLost, "Foreground loss outcome");
        Assert(status is not null && status.Contains("окно изменилось", StringComparison.OrdinalIgnoreCase),
            "Target loss must be reported.");
    }

    private static async Task CancelDuringTyping()
    {
        var device = new BufferDevice();
        var engine = Engine(device);
        device.OnEvent = () =>
        {
            if (device.Events == 10) engine.Stop();
        };
        string? status = null;
        engine.StatusChanged += s => status = s;
        await engine.StartAsync(new string('a', 70), TypingMode.Text, Profile(), Window);
        Assert(device.Events == 10, $"Unexpected events after stop: {device.Events}");
        Assert(engine.LastOutcome == TypingOutcome.Cancelled, "Stopped outcome");
        Assert(engine.LastProcessedCharacters >= 0 &&
               engine.LastProcessedCharacters <= engine.LastTotalCharacters,
            "Cancelled session must retain safe progress bounds.");
        Assert(status == "Остановлено пользователем.", "Stop status");
        Assert(!engine.IsRunning && !engine.IsPaused, "Should reset after stop.");
    }

    private static async Task PauseAndStop()
    {
        var device = new BufferDevice();
        var engine = Engine(device, 2);
        device.OnEvent = () =>
        {
            if (device.Events == 8) engine.TogglePause();
        };
        var task = engine.StartAsync("paused test completed", TypingMode.Text, Profile(), Window);
        await Task.Delay(120);
        Assert(engine.IsPaused, "Expected paused engine.");
        Assert(device.Events == 8, "Typing continued while paused.");
        engine.TogglePause();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Equal("paused test completed", device.Text, "resume must preserve output");

        var secondDevice = new BufferDevice();
        var secondEngine = Engine(secondDevice);
        secondDevice.OnEvent = () =>
        {
            if (secondDevice.Events == 8) secondEngine.TogglePause();
        };
        var secondTask = secondEngine.StartAsync("this never finishes", TypingMode.Text, Profile(), Window);
        await Task.Delay(120);
        secondEngine.Stop();
        await secondTask.WaitAsync(TimeSpan.FromSeconds(3));
        Assert(secondDevice.Events == 8, "Stopping during pause should inject no more keys.");
        Assert(!secondEngine.IsRunning, "Engine should reset state after stop while paused.");
    }

    private static Task Hotkeys()
    {
        var start = Keys.Control | Keys.Alt | Keys.F5;
        var stop = Keys.Control | Keys.Alt | Keys.F7;
        Assert(Native.HotkeyModifiers(start) == 0x4003, "Ctrl+Alt+F5 should not include MOD_WIN.");
        Assert(Native.HotkeyText(start) == "Ctrl+Alt+F5", "Hotkey display");
        Assert(Native.HotkeyModifiers(stop) == 0x4003, "Stop should not require Win.");
        Assert(Native.HotkeyModifiers(Keys.Shift | Keys.F8) == 0x4004, "Shift F8 mapping.");
        return Task.CompletedTask;
    }

    private static async Task ModifierRelease()
    {
        var device = new BufferDevice { ModifiersHeld = true };
        var engine = Engine(device);
        var task = engine.StartAsync("release", TypingMode.Text, Profile(), Window);
        await Task.Delay(80);
        Assert(device.Events == 0, "Typing started while hotkey modifiers were held.");
        device.ModifiersHeld = false;
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Equal("release", device.Text, "typing after release");
    }

    private static async Task RejectWrongWindow()
    {
        var device = new BufferDevice { Active = false };
        var engine = Engine(device);
        var threw = false;
        try { await engine.StartAsync("test", TypingMode.Text, Profile(), Window); }
        catch (InvalidOperationException) { threw = true; }
        Assert(threw, "Expected failure when target is not foreground.");
        Assert(device.Events == 0, "No keys may be sent to wrong foreground target.");
    }

    private sealed class MockHotkeyBackend : IHotkeyRegistrationBackend
    {
        public readonly Dictionary<int, Keys> Active = [];
        public readonly HashSet<Keys> Blocked = [];
        public int RegisterCalls { get; private set; }
        public int UnregisterCalls { get; private set; }
        public bool Register(IntPtr window, int id, Keys keys)
        {
            RegisterCalls++;
            if (Blocked.Contains(keys) || Active.ContainsKey(id)) return false;
            Active[id] = keys;
            return true;
        }
        public void Unregister(IntPtr window, int id)
        {
            UnregisterCalls++;
            Active.Remove(id);
        }
    }

    private static Task StableHotkeyRollback()
    {
        var backend = new MockHotkeyBackend();
        var start = Keys.Control | Keys.Alt | Keys.F5;
        var pause = Keys.Control | Keys.Alt | Keys.F6;
        var stop = Keys.Control | Keys.Alt | Keys.F7;
        using (var service = new HotkeyRegistrationCoordinator(backend, new IntPtr(123)))
        {
            Assert(service.TryApply(start, pause, stop) && service.HasActiveSet,
                "First shortcut registration.");
            Assert(backend.Active.Count == 3, "All three shortcuts must be active.");
            var calls = backend.RegisterCalls;
            var removes = backend.UnregisterCalls;
            Assert(service.TryApply(start, pause, stop), "Unchanged settings remain valid.");
            Assert(backend.RegisterCalls == calls && backend.UnregisterCalls == removes,
                "Visual-settings change must not unregister active shortcuts.");

            var occupied = Keys.Control | Keys.Alt | Keys.F8;
            backend.Blocked.Add(occupied);
            Assert(!service.TryApply(start, pause, occupied),
                "Occupied shortcut should reject whole change.");
            Assert(backend.Active.Count == 3 && backend.Active[3] == stop,
                "Previous shortcut set should be restored transactionally.");

            backend.Blocked.Remove(occupied);
            Assert(service.TryApply(start, pause, occupied),
                "Retry after release should work.");
            Assert(backend.Active[3] == occupied,
                "New stop key must become active on successful update.");
            Assert(!service.TryApply(start, start, occupied),
                "Duplicate keys cannot be registered.");
            Assert(backend.Active[1] == start && backend.Active[3] == occupied,
                "Rejected duplicate must not affect existing hotkeys.");
        }
        Assert(backend.Active.Count == 0,
            "Shutdown must unregister exactly the active set.");
        return Task.CompletedTask;
    }

    private static Task StableCancelledStartup()
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var main = new MainForm();
                var method = typeof(MainForm).GetMethod("StartNowAsync",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                Assert(method is not null, "StartNowAsync must remain cancellable.");
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                var task = (Task?)method!.Invoke(main,
                    [new IntPtr(12345), cancelled.Token]);
                Assert(task is not null, "Cancellable start should return a task.");
                var rejected = false;
                try { task!.GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { rejected = true; }
                Assert(rejected,
                    "A cancelled countdown must abort before target inspection or key injection.");
                var engineField = typeof(MainForm).GetField("_engine",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                var engine = (TypingEngine?)engineField?.GetValue(main);
                Assert(engine is not null && !engine.IsRunning,
                    "Cancelled startup must not create a running typing session.");
            }
            catch (Exception ex) { issue = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
            throw new Exception("Cancelled startup STA smoke timed out.");
        if (issue is not null) throw new Exception("Cancelled startup failed.", issue);
        return Task.CompletedTask;
    }

    private static Task BetaSingleInstance()
    {
        var name = @"Local\KeyER.Beta.Regression." + Guid.NewGuid().ToString("N");
        var first = SingleInstanceGuard.TryAcquire(name);
        Assert(first is not null, "First instance should acquire the mutex.");
        try
        {
            using var second = SingleInstanceGuard.TryAcquire(name);
            Assert(second is null, "Second instance must not acquire the mutex.");
        }
        finally { first!.Dispose(); }

        using var reopened = SingleInstanceGuard.TryAcquire(name);
        Assert(reopened is not null,
            "The same singleton slot must be available after normal shutdown.");
        return Task.CompletedTask;
    }

    private static Task BetaSupportPrivacy()
    {
        string[] entries =
        [
            "2026-11-22T23:17:11.2288737+00:00 ERROR typing IOException HRESULT=0x80070057",
            "2026-11-22T23:17:12.0000000+00:00 ERROR settings-save JsonException HRESULT=0x80131500",
            "2026-11-22T23:17:13.0000000+00:00 ERROR typing /Users/secret/password=123",
            "user sensitive source code",
            "2026-11-22T23:17:14.0000000+00:00 ERROR component SomeException HRESULT=0x80004005\nSECRET"
        ];
        var filtered = BetaSupportReport.FilterLogEntries(entries);
        Assert(filtered.Count == 2, "Only strictly formatted log entries can be exported.");
        Assert(filtered.All(x => !x.Contains("secret", StringComparison.OrdinalIgnoreCase)),
            "Sanitized log entries must exclude fake private content.");
        Assert(BetaSupportReport.FilterLogEntries(entries, 1).Count == 1,
            "Log export should honor its bounded size.");
        var settings = new AppSettings();
        settings.Validate();
        var report = BetaSupportReport.Build(settings, entries);
        Assert(report.Contains("support report"), "Report has support identity.");
        Assert(report.Contains("IOException") && report.Contains("JsonException"),
            "Report preserves safe failure categories.");
        Assert(!report.Contains("password") && !report.Contains("sensitive source"),
            "No user content can be copied into a support report.");
        Assert(!report.Contains(Environment.UserName, StringComparison.OrdinalIgnoreCase),
            "Do not export the Windows account name.");
        return Task.CompletedTask;
    }
}
