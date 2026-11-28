using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using KeyER;

internal static partial class Program
{
    private static Task SessionLifecycleRegression()
    {
        var lifecycle = new SessionLifecycle();
        var first = lifecycle.TryBegin(SessionPhase.Countdown)!;
        Assert(first is not null && lifecycle.IsBusy, "Countdown owns the slot.");
        Assert(lifecycle.TryBegin(SessionPhase.Preflight) is null, "Reject concurrent Start.");
        Assert(!lifecycle.TryTransition(first!, SessionPhase.Typing), "Cannot skip preflight.");
        Assert(lifecycle.TryTransition(first!, SessionPhase.Preflight), "Preflight transition.");
        Assert(lifecycle.TryTransition(first!, SessionPhase.Typing), "Input transition.");
        Assert(lifecycle.TryTransition(first!, SessionPhase.Paused), "Pause transition.");
        Assert(lifecycle.TryTransition(first!, SessionPhase.Typing), "Resume transition.");
        Assert(lifecycle.TryTransition(first!, SessionPhase.Verifying), "Verification transition.");
        Assert(lifecycle.Stop() && first!.Token.IsCancellationRequested, "Stop cancels verification.");
        Assert(lifecycle.Phase == SessionPhase.Stopping && lifecycle.TryBegin(SessionPhase.Preflight) is null,
            "Cancellation must retain ownership until cleanup.");
        Assert(!lifecycle.TryTransition(first!, SessionPhase.Typing), "A late reply cannot restart.");
        Assert(lifecycle.Finish(first!), "Cleanup returns idle.");
        var second = lifecycle.TryBegin(SessionPhase.CheckingTarget)!;
        Assert(!lifecycle.Finish(first!) && !lifecycle.TryTransition(first!, SessionPhase.Preflight),
            "Old completion cannot affect the new attempt.");
        Assert(lifecycle.Current == second && lifecycle.Finish(second), "Second attempt survives.");
        return Task.CompletedTask;
    }

    private static async Task EngineCancellationRegression()
    {
        using var source = new CancellationTokenSource();
        var device = new BufferDevice();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var engine = new TypingEngine(device, async (_, token) =>
        {
            ready.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, token);
        }, () => new Random(1));
        var task = engine.StartAsync("12345", TypingMode.Text, Profile(), Window,
            cancellationToken: source.Token);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var rejected = false;
        try { await engine.StartAsync("duplicate", TypingMode.Text, Profile(), Window); }
        catch (InvalidOperationException) { rejected = true; }
        Assert(rejected, "Duplicate start rejected.");
        var before = device.Events;
        source.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(3));
        Assert(device.Events == before && engine.LastOutcome == TypingOutcome.Cancelled,
            "External cancellation prevents future input.");
    }

    private static async Task CompoundUnicodeRegression()
    {
        const string source = "alpha e\u0301 x 👨‍👩‍👧‍👦 A🇳🇱👍🏽 1️⃣ Ё\ntext a\u0308bc";
        foreach (var mode in new[] { TypingMode.Text, TypingMode.Code })
        {
            for (var seed = 0; seed < 30; seed++)
            {
                var device = new BufferDevice();
                var profile = Profile(20);
                profile.LookbackPercent = 25;
                await Engine(device, seed).StartAsync(source, mode, profile, Window);
                Equal(source, device.Text, $"Unicode compound {mode}/{seed}");
                Assert(device.Elements.Contains("e\u0301") && device.Elements.Contains("👨‍👩‍👧‍👦") &&
                    device.Elements.Contains("🇳🇱") && device.Elements.Contains("👍🏽") &&
                    device.Elements.Contains("1️⃣"), "Compound graphemes submitted as whole batches.");
            }
            var interrupted = new BufferDevice();
            var interruptedEngine = Engine(interrupted);
            interrupted.OnEvent = interruptedEngine.Stop;
            await interruptedEngine.StartAsync("👨‍👩‍👧‍👦abc", mode, Profile(), Window);
            Equal("👨‍👩‍👧‍👦", interrupted.Text, "Stop cannot split a compound batch");
            Assert(interruptedEngine.LastOutcome == TypingOutcome.Cancelled, "Cancellation outcome.");
        }
    }

    private static async Task MalformedUnicodeRegression()
    {
        var device = new BufferDevice();
        var rejected = false;
        try { await Engine(device).StartAsync("abc\ud800", TypingMode.Text, Profile(), Window); }
        catch (ArgumentException) { rejected = true; }
        Assert(rejected && device.Events == 0, "Malformed UTF-16 rejected before input.");
    }

    private static Task FocusIdentityRegression()
    {
        var binding = new Native.TargetSnapshot(new IntPtr(1), 20, 30, new IntPtr(2));
        Assert(binding == (binding with { }), "Same focus identity.");
        Assert(binding != (binding with { Focus = new IntPtr(3) }), "Same top-level window, changed child focus.");
        Assert(binding != (binding with { ProcessId = 21 }), "Reused window handle.");
        var report = TargetCompatibility.Evaluate(true, false, true, true, false, false,
            false, false, "notepad", focusAvailable: false);
        Assert(!report.CanType && report.Code == TargetHealthCode.FocusUnavailable, "Missing native focus fails closed.");
        Assert(!Native.MatchesTarget(binding), "Synthetic invalid HWND cannot match.");
        return Task.CompletedTask;
    }

    private static async Task IdeCancellationRegression()
    {
        using var bridge = new IdeBridgeServer();
        bridge.Start();
        using var client = new NamedPipeClientStream(".", IdeBridgeServer.PipeName,
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(3500);
        using var reader = new StreamReader(client, Encoding.UTF8, false, 8192, leaveOpen: true);
        using var writer = new StreamWriter(client, new UTF8Encoding(false), 8192, leaveOpen: true) { AutoFlush = true };
        for (var i = 0; i < 100 && !bridge.IsConnected; i++) await Task.Delay(20);
        Assert(bridge.IsConnected, "IDE bridge connected.");
        using var stop = new CancellationTokenSource();
        var request = bridge.RequestAsync("inspect", new { sessionId = "old" }, stop.Token, 3000);
        using var oldMessage = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)))!);
        var id = oldMessage.RootElement.GetProperty("id").GetInt64();
        stop.Cancel();
        var cancelled = false;
        try { await request; }
        catch (OperationCanceledException) { cancelled = true; }
        Assert(cancelled, "Verification await cancelled.");
        var next = bridge.RequestAsync("ping", new { }, timeoutMilliseconds: 3000);
        using var nextMessage = JsonDocument.Parse((await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(3)))!);
        var nextId = nextMessage.RootElement.GetProperty("id").GetInt64();
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { replyTo = id, ok = true, old = true }));
        await writer.WriteLineAsync(JsonSerializer.Serialize(new { replyTo = nextId, ok = true, old = false }));
        Assert(!(await next).GetProperty("old").GetBoolean(), "Late reply cannot satisfy the new request.");
    }

    private static Task WindowGeometryRegression()
    {
        foreach (var dpi in new[] { 96, 120, 144, 168, 192 })
        {
            var area = new Rectangle(-1640, 20, 1640, 960);
            var fitted = WindowGeometry.Fit(new Rectangle(-9000, -9000, 4000, 4000), area, dpi);
            Assert(area.Contains(fitted), $"Window fits secondary monitor at {dpi} DPI.");
            Assert(WindowGeometry.Unscale(WindowGeometry.Scale(1080, dpi), dpi) == 1080, "Logical size roundtrip.");
            var minimum = WindowGeometry.Minimum(area, dpi);
            Assert(minimum.Width <= area.Width && minimum.Height <= area.Height, "Minimum never exceeds working area.");
            foreach (var logicalWidth in new[] { 300, 500, 700, 950 })
            {
                var width = WindowGeometry.Scale(logicalWidth, dpi);
                var buttons = WindowGeometry.RunButtonWidths(width, dpi);
                Assert(buttons.Length == 4 && buttons.All(x => x > 0) && buttons.Sum() <= width,
                    $"Stop remains in command row at {dpi} DPI/{logicalWidth}px.");
            }
        }
        return Task.CompletedTask;
    }

    private static Task EditorStatisticsRegression()
    {
        var stats = new EditorStatistics();
        var document = string.Concat(Enumerable.Repeat("alpha beta gamma\n", 100_000));
        stats.Refresh(1, () => document);
        Assert(stats.Words == 300_000 && stats.Content.Length == document.Length, "Large document count.");
        for (var i = 0; i < 100; i++)
            stats.Refresh(1, () => throw new Exception("Unchanged revision must not read RichEdit."));
        Assert(stats.Scans == 1, "Single scan for unchanged revision.");
        stats.Refresh(2, () => document + " delta");
        Assert(stats.Words == 300_001 && stats.Scans == 2, "Exactly one fresh scan after change.");
        return Task.CompletedTask;
    }
    private static Task EditorLargeDocumentUiRegression()
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            var previous = Environment.GetEnvironmentVariable("KEYER_UI_PREVIEW");
            try
            {
                Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", "1");
                using var main = new MainForm { Size = new Size(1000, 680) };
                main.Show();
                Application.DoEvents();
                var editor = Descendants(main).OfType<RichTextBox>().Single();
                var source = string.Concat(Enumerable.Repeat("alpha beta gamma\n", 6000));
                editor.Text = source;
                editor.Select(5000, 7);
                editor.ScrollToCaret();
                var start = editor.SelectionStart;
                var length = editor.SelectionLength;
                var before = editor.Text;
                var deadline = Environment.TickCount64 + 800;
                while (Environment.TickCount64 < deadline)
                {
                    Application.DoEvents();
                    Thread.Sleep(15);
                }
                Equal(before, editor.Text, "Large editor document after debounce");
                Assert(editor.SelectionStart == start && editor.SelectionLength == length,
                    "Background stats/highlight preserve selection.");
                var row = Descendants(main).OfType<FlowLayoutPanel>().First(x =>
                    x.Controls.OfType<StudioButton>().Any(b => b.Text.Contains("Стоп") || b.Text.Contains("Остановить")));
                foreach (var width in new[] { 785, 970, 1170 })
                {
                    main.Width = width;
                    Application.DoEvents();
                    Assert(!row.VerticalScroll.Visible && !row.HorizontalScroll.Visible,
                        "Run bar has no scrollbar.");
                    foreach (var b in row.Controls.OfType<StudioButton>())
                        Assert(b.Left >= 0 && b.Right <= row.ClientSize.Width + 1, "Run button stays inside row.");
                }
                main.Close();
            }
            catch (Exception ex) { issue = ex; }
            finally { Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", previous); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(20))) throw new Exception("Large editor STA test timeout.");
        if (issue is not null) throw new Exception("Large editor/resize test failed.", issue);
        return Task.CompletedTask;
    }

}
