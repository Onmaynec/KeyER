using System.Reflection;
using System.Text;
using KeyER;

internal static partial class Program
{
    private static Task EditorProSearch()
    {
        var finder = new SnippetSearch();
        const string source = "кот КОТ котик супер_кот кот! a1 a123 a2 😀";
        finder.Update(source, "кот", false, wholeWord: true);
        Assert(finder.Offsets.Count == 3, "Whole word must respect Unicode letters and underscore.");
        Assert(finder.TryReplaceAll("пёс", out var whole) &&
            whole == "пёс пёс котик супер_кот пёс! a1 a123 a2 😀", "Literal whole-word replace.");

        finder.Update(source, @"a(\d+)", true, regex: true);
        Assert(finder.Offsets.Count == 3, "Regex variable length matches.");
        var second = finder.Offsets[1];
        Assert(finder.LengthAt(second) == 4 &&
            finder.TryReplacement(second, 4, "b$1", out var replacement) && replacement == "b123",
            "Capture replacement must use the selected original match.");
        Assert(!finder.TryReplacement(second, 2, "bad", out _), "Wrong selection must not be replaced.");
        Assert(finder.TryReplaceAll("b$1", out var regex) &&
            regex == "кот КОТ котик супер_кот кот! b1 b123 b2 😀", "Regex replacement.");

        finder.Update("aaaa", "a", true);
        Assert(finder.Next(0, true) == 1 && finder.Next(1, false) == 0,
            "Adjacent matches must not be skipped.");
        finder.Update(source, "(", true, regex: true);
        Assert(finder.Error is not null && !finder.TryReplaceAll("", out _), "Invalid regex.");
        finder.Update(source, "^", true, regex: true);
        Assert(finder.Error is not null && finder.Offsets.Count == 0, "Zero-width regex.");
        finder.Update(new string('a', 2_000_001), "a+", true, regex: true);
        Assert(finder.Error is not null, "Bounded regex source.");
        finder.Update(new string('x', 10_001), "x", true);
        Assert(finder.Truncated && !finder.TryReplaceAll("y", out var unchanged) &&
            unchanged == new string('x', 10_001), "No partial bulk replacement at the cap.");
        finder.Update("😀😀", ".", true, regex: true);
        Assert(finder.Offsets.Count == 0, "Never select half a surrogate pair.");
        finder.Update("A😀B", "😀", true);
        Assert(finder.TryReplaceAll("🦊", out var emoji) && emoji == "A🦊B", "Unicode replacement.");
        return Task.CompletedTask;
    }

    private static Task EditorProFileSafety()
    {
        var directory = Path.Combine(Path.GetTempPath(), "KeyER-editor-pro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, "source.txt");
            var encoding = new UnicodeEncoding(false, true, true);
            File.WriteAllText(file, "Привет\r\n", encoding);
            var snapshot = SourceFileCodec.Read(file);
            Assert(snapshot.Text == "Привет\n" && snapshot.NewLine == "\r\n" &&
                snapshot.Encoding.CodePage == encoding.CodePage, "BOM and CRLF detection.");
            AtomicDocumentWriter.WriteText(file, SourceFileCodec.WithNewLines("строка\n", snapshot.NewLine),
                snapshot.Encoding, snapshot.Stamp);
            var actual = File.ReadAllBytes(file);
            Assert(actual.AsSpan().StartsWith(encoding.GetPreamble()) &&
                File.ReadAllText(file) == "строка\r\n", "Encoding and newline preserved.");
            try
            {
                AtomicDocumentWriter.WriteText(file, "do not overwrite", expectedStamp: snapshot.Stamp);
                throw new Exception("Stale stamp unexpectedly saved.");
            }
            catch (IOException) { }
            Assert(File.ReadAllBytes(file).SequenceEqual(actual), "External edit must survive.");
            try
            {
                AtomicDocumentWriter.WriteText(file, "do not overwrite", expectAbsent: true);
                throw new Exception("Existing destination unexpectedly replaced.");
            }
            catch (IOException) { }
            var empty = SourceFileCodec.Read(file);
            AtomicDocumentWriter.WriteText(file, "", empty.Encoding, empty.Stamp);
            Assert(File.ReadAllText(file) == "" &&
                File.ReadAllBytes(file).AsSpan().SequenceEqual(encoding.GetPreamble()),
                "An intentionally emptied document can be saved with the BOM.");
            var bad = Path.Combine(directory, "binary.txt");
            File.WriteAllBytes(bad, [0xFF, 0xFF, 0xFF]);
            try
            {
                _ = SourceFileCodec.Read(bad);
                throw new Exception("Invalid UTF-8 accepted.");
            }
            catch (DecoderFallbackException) { }
            Assert(!Directory.EnumerateFiles(directory, "*.tmp").Any(), "No temporary file leak.");
        }
        finally { Directory.Delete(directory, true); }
        return Task.CompletedTask;
    }

    private static Task EditorProTabs()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var preview = Environment.GetEnvironmentVariable("KEYER_UI_PREVIEW");
            var path = Path.Combine(Path.GetTempPath(), "KeyER-pro-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", "1");
                File.WriteAllText(path, "on disk\r\n");
                using var main = new MainForm { Size = new Size(1070, 720) };
                main.Show();
                Application.DoEvents();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                object? Invoke(string name, params object[] args) =>
                    typeof(MainForm).GetMethod(name, flags)!.Invoke(main, args);
                RichTextBox Active() => (RichTextBox)typeof(MainForm).GetField("_editor", flags)!.GetValue(main)!;
                int Count() => Descendants(main).OfType<RichTextBox>().Count();
                var first = Active();
                Invoke("SwitchMode", TypingMode.Text);
                first.Text = "first document";
                first.Select(first.TextLength, 0);
                first.SelectedText = "!";
                first.Select(0, 5);
                Invoke("ChangeEditorZoom", 30);
                var originalZoom = first.ZoomFactor;
                Invoke("NewDocument");
                var second = Active();
                Assert(Count() == 2 && !ReferenceEquals(first, second) &&
                    second.TextLength == 0 && Math.Abs(second.ZoomFactor - 1f) < .01f,
                    "Separate editor and initial zoom.");
                Invoke("OpenDocument", path);
                Assert(ReferenceEquals(second, Active()) && second.Text.StartsWith("on disk") && Count() == 2,
                    "Pristine tab is reused for opening.");
                Invoke("CycleDocument", -1);
                Assert(ReferenceEquals(first, Active()) && first.Text == "first document!" &&
                    first.SelectionStart == 0 && first.SelectionLength == 5 &&
                    Math.Abs(first.ZoomFactor - originalZoom) < .01f,
                    "Switching preserves content, selection and zoom.");
                Assert(first.CanUndo, "Native undo buffer survives a tab switch.");
                Invoke("OpenDocument", path);
                Assert(Count() == 2 && ReferenceEquals(second, Active()), "Duplicate path switches tab.");
                second.Text = "";
                Invoke("SaveCurrentSource");
                Assert(File.ReadAllText(path) == "", "Intentional deletion saves an empty file.");
                second.Text = "my changes";
                File.WriteAllText(path, "externally changed");
                Invoke("SaveCurrentSource");
                Assert(File.ReadAllText(path) == "externally changed" && second.Text == "my changes",
                    "Do not overwrite an externally changed document.");

                // A busy session freezes tab switching and creation, even when
                // invoked via shortcut methods, without sending physical keys.
                var sessions = (SessionLifecycle)typeof(MainForm).GetField("_sessions", flags)!.GetValue(main)!;
                var lease = sessions.TryBegin(SessionPhase.Countdown)!;
                Invoke("NewDocument");
                Invoke("CycleDocument", -1);
                Assert(Count() == 2 && ReferenceEquals(second, Active()), "Session locks documents.");
                sessions.Finish(lease);
                Invoke("UpdateButtons");

                // Exercise modal cancel and discard without touching the disk.
                void HandleClose(string buttonText)
                {
                    using var timer = new System.Windows.Forms.Timer { Interval = 30 };
                    timer.Tick += (_, _) =>
                    {
                        var dialog = Application.OpenForms.Cast<Form>()
                            .FirstOrDefault(f => f.Text.Contains("Несохранённые изменения"));
                        var button = dialog is null ? null :
                            Descendants(dialog).OfType<StudioButton>().FirstOrDefault(b => b.Text == buttonText);
                        if (button is not null) { timer.Stop(); button.PerformClick(); }
                    };
                    timer.Start();
                    Invoke("CloseActiveDocument");
                }
                HandleClose("Отмена");
                Assert(Count() == 2 && second.Text == "my changes", "Cancel retains unsaved tab.");
                HandleClose("Не сохранять");
                Assert(Count() == 1 && ReferenceEquals(first, Active()) && first.Text == "first document!",
                    "Discard only closes the selected tab.");
                main.Close();
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", preview);
                if (File.Exists(path)) File.Delete(path);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(25))) throw new Exception("Editor Pro tabs STA timeout.");
        if (failure is not null) throw new Exception("Editor Pro tabs failed.", failure);
        return Task.CompletedTask;
    }

    private static Task EditorProLargeSyntax()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var editor = new RichTextBox();
                _ = editor.Handle;
                editor.Text = new string('x', 110_000);
                editor.Select(5000, 7);
                using var painter = new SyntaxPainter(editor) { IsCode = true };
                painter.Render();
                Assert(painter.FormattingPasses == 0 && editor.SelectionStart == 5000 &&
                    editor.SelectionLength == 7, "Large uncolored documents skip full reset.");
                editor.AppendText("x");
                painter.Render();
                Assert(painter.FormattingPasses == 0, "Large document edit does not reformat full buffer.");
                for (var i = 0; i < 100; i++) painter.Schedule();
                Assert(painter.CompletedPaints == 2 && painter.SuppressedSchedules >= 100,
                    "Idle revision checks require no reformat or copy.");
            }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15))) throw new Exception("Large syntax STA timeout.");
        if (failure is not null) throw new Exception("Large syntax regression failed.", failure);
        return Task.CompletedTask;
    }
}
