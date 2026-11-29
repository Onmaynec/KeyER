using System.Text;
using System.Text.Json;
using System.IO.Pipes;
using KeyER;

internal static partial class Program
{
    private static Task<int> GenerateStudioPreviewAsync()
    {
        var result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var directory = Path.GetFullPath("artifacts/ui-preview");
                Directory.CreateDirectory(directory);

                Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", "1");
                using var main = new MainForm
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(60, 60),
                    Size = new Size(1170, 760)
                };
                main.Show();
                Application.DoEvents();
                var editor = Descendants(main).OfType<RichTextBox>().Single();
                var codeButton = Descendants(main).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Редактор кода", StringComparison.Ordinal));
                codeButton?.PerformClick();
                // Capture the actual first-run experience before inserting a snippet.
                main.Refresh();
                Application.DoEvents();
                using (var empty = new Bitmap(main.Width, main.Height))
                {
                    main.DrawToBitmap(empty, new Rectangle(Point.Empty, empty.Size));
                    empty.Save(Path.Combine(directory, "KeyER-Studio-Empty.png"));
                }

                editor.Text =
                    "using System;\n\nnamespace KeyER.Preview;\n\n" +
                    "public static class HumanTyping\n{\n" +
                    "    public static void Hello(string name)\n    {\n" +
                    "        // Пример форматирования кода в редакторе\n" +
                    "        Console.WriteLine($\"Hello, {name}!\");\n" +
                    "    }\n}\n";
                Application.DoEvents();
                Thread.Sleep(350); // Let the syntax-highlighting timer elapse.
                Application.DoEvents();
                main.Refresh();
                Application.DoEvents();
                using (var bitmap = new Bitmap(main.Width, main.Height))
                {
                    main.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Studio-Main.png"));
                }
                var searchButton = Descendants(main).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Поиск", StringComparison.Ordinal));
                searchButton?.PerformClick();
                var findField = Descendants(main).OfType<TextBox>()
                    .FirstOrDefault(t => t.PlaceholderText.Contains("Поиск по исходнику"));
                if (findField is not null) findField.Text = "class";
                Application.DoEvents();
                using (var searching = new Bitmap(main.Width, main.Height))
                {
                    main.DrawToBitmap(searching, new Rectangle(Point.Empty, searching.Size));
                    searching.Save(Path.Combine(directory, "KeyER-Studio-Find.png"));
                }


                // Real WinForms capture of distraction-free editing. The
                // Start/Pause/Stop controls stay visible in focus mode.
                var focus = Descendants(main).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Фокус F11", StringComparison.Ordinal));
                Assert(focus is not null, "F11 editor focus control must exist.");
                focus!.PerformClick();
                Application.DoEvents();
                main.Refresh();
                Application.DoEvents();
                using (var focused = new Bitmap(main.Width, main.Height))
                {
                    main.DrawToBitmap(focused, new Rectangle(Point.Empty, focused.Size));
                    focused.Save(Path.Combine(directory, "KeyER-Studio-Editor-Focus.png"));
                }
                var exitFocus = Descendants(main).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Панель F11", StringComparison.Ordinal));
                exitFocus?.PerformClick();
                Application.DoEvents();

                using var settings = new SettingsForm(new AppSettings())
                {
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(65, 65),
                    Size = new Size(1050, 790)
                };
                settings.Show(main);
                Application.DoEvents();
                settings.Refresh();
                Application.DoEvents();
                using (var bitmap = new Bitmap(settings.Width, settings.Height))
                {
                    settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Studio-Settings.png"));
                }

                var appearanceTab = Descendants(settings).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Оформление", StringComparison.Ordinal));
                appearanceTab?.PerformClick();
                Application.DoEvents();
                settings.Refresh();
                Application.DoEvents();
                using (var bitmap = new Bitmap(settings.Width, settings.Height))
                {
                    settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Studio-Appearance.png"));
                }

                var diagnosticsTab = Descendants(settings).OfType<StudioButton>()
                    .FirstOrDefault(b => b.Text.Contains("Диагностика", StringComparison.Ordinal));
                diagnosticsTab?.PerformClick();
                Application.DoEvents();
                settings.Refresh();
                Application.DoEvents();
                using (var bitmap = new Bitmap(settings.Width, settings.Height))
                {
                    settings.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Studio-Beta-Diagnostics.png"));
                }

                using (var checkDialog = new TargetDiagnosticsForm(
                    TargetCompatibility.Evaluate(true, false, true, true,
                        false, false, false, false, "notepad")))
                {
                    checkDialog.Show(main);
                    Application.DoEvents();
                    using var bitmap = new Bitmap(checkDialog.Width, checkDialog.Height);
                    checkDialog.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Studio-Compatibility.png"));
                    checkDialog.Close();
                }

                settings.Close();
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                typeof(MainForm).GetMethod("NewDocument", flags)!.Invoke(main, null);
                var second = (RichTextBox)typeof(MainForm).GetField("_editor", flags)!.GetValue(main)!;
                second.Text = "Второй независимый документ";
                typeof(MainForm).GetMethod("CycleDocument", flags)!.Invoke(main, [-1]);
                typeof(MainForm).GetMethod("ToggleFind", flags)!.Invoke(main, [true]);
                typeof(MainForm).GetMethod("ShowReplaceRow", flags)!.Invoke(main, [true]);
                typeof(MainForm).GetMethod("ChangeEditorZoom", flags)!.Invoke(main, [10]);
                Application.DoEvents();
                main.Refresh();
                Application.DoEvents();
                using (var bitmap = new Bitmap(main.Width, main.Height))
                {
                    main.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
                    bitmap.Save(Path.Combine(directory, "KeyER-Editor-Pro.png"));
                }
                main.Close();
                result.TrySetResult(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("UI preview unavailable: " + ex);
                result.TrySetResult(1);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        return result.Task;
    }

    private static Task EditorDropdownPalette()
    {
        Theme.Configure(AppearanceMode.Dark, AccentTheme.Iris);
        using var picker = new ComboBox { Width = 200, Height = 35 };
        Theme.StyleCombo(picker);
        picker.Items.Add("Естественный ритм");
        Assert(picker.DrawMode == DrawMode.OwnerDrawFixed &&
               picker.ItemHeight >= 26 && picker.DropDownStyle == ComboBoxStyle.DropDownList,
            "Dropdowns must use accessible owner drawing with comfortable row height.");
        var method = typeof(Theme).GetMethod("DrawStudioComboItem",
            System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Static);
        Assert(method is not null, "Themed dropdown item painter must exist.");
        using var bitmap = new Bitmap(200, 40);
        using var graphics = Graphics.FromImage(bitmap);
        var bounds = new Rectangle(0, 0, 200, 40);
        var active = new DrawItemEventArgs(graphics, picker.Font, bounds,
            0, DrawItemState.Selected);
        method!.Invoke(null, [picker, active]);
        Assert(bitmap.GetPixel(3, 3).ToArgb() == Color.White.ToArgb(),
            "Expanded dark dropdown selection should use a white highlight.");

        var collapsed = new DrawItemEventArgs(graphics, picker.Font, bounds, 0,
            DrawItemState.Selected | DrawItemState.ComboBoxEdit);
        method.Invoke(null, [picker, collapsed]);
        Assert(bitmap.GetPixel(3, 3).ToArgb() == Theme.SurfaceRaised.ToArgb(),
            "Closed dark dropdown must stay near-black, not a large white rectangle.");

        Theme.Configure(AppearanceMode.Light, AccentTheme.Iris);
        method.Invoke(null, [picker, active]);
        Assert(bitmap.GetPixel(3, 3).ToArgb() == Theme.AccentFill.ToArgb(),
            "Light dropdown continues using the original colored accent.");
        Theme.Configure(AppearanceMode.Dark, AccentTheme.Iris);
        return Task.CompletedTask;
    }

    private static Task EditorRunBarLayout()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            var previous = Environment.GetEnvironmentVariable("KEYER_UI_PREVIEW");
            try
            {
                Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", "1");
                using var main = new MainForm
                {
                    Size = new Size(1170, 760),
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(25, 25)
                };
                main.Show();
                Application.DoEvents();
                var actions = Descendants(main).OfType<FlowLayoutPanel>()
                    .FirstOrDefault(p => p.Controls.OfType<StudioButton>().Any(
                        b => b.Text.Contains("Начать набор", StringComparison.Ordinal)));
                Assert(actions is not null, "Persistent run command bar exists.");
                Assert(!actions!.VerticalScroll.Visible,
                    "Run bar must not show a native white vertical scrollbar in Dark mode.");
                var stop = actions.Controls.OfType<StudioButton>().FirstOrDefault(
                    b => b.Text.Contains("Остановить", StringComparison.Ordinal));
                Assert(stop is not null && stop.Visible,
                    "Stop button must stay accessible in normal workspace.");
                var focus = Descendants(main).OfType<StudioButton>().First(
                    b => b.Text.Contains("Фокус F11", StringComparison.Ordinal));
                focus.PerformClick();
                Application.DoEvents();
                Assert(!actions.VerticalScroll.Visible,
                    "Run bar must remain unclipped after entering focus mode.");
                Assert(stop.Visible, "Stop stays visible in F11 mode.");
                main.Close();
            }
            catch (Exception ex) { error = ex; }
            finally { Environment.SetEnvironmentVariable("KEYER_UI_PREVIEW", previous); }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
            throw new Exception("Editor run-bar layout test timed out.");
        if (error is not null) throw new Exception("Editor run-bar layout failure.", error);
        return Task.CompletedTask;
    }

    private static Task EditorSyntaxStability()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                // Work with a real native visible RichEdit window, not a mock.
                using var dialog = new Form
                {
                    Size = new Size(640, 420), StartPosition = FormStartPosition.Manual,
                    Location = new Point(100, 100)
                };
                using var editor = new RichTextBox
                {
                    Dock = DockStyle.Fill, WordWrap = false,
                    ScrollBars = RichTextBoxScrollBars.Both,
                    Font = new Font("Consolas", 10F)
                };
                dialog.Controls.Add(editor);
                dialog.Show();
                editor.Text = string.Join("\n", Enumerable.Range(1, 180)
                    .Select(i => $"using System; // line {i} public class A{i} {{ int value = {i}; }}"));
                Application.DoEvents();
                using var painter = new SyntaxPainter(editor)
                {
                    Enabled = true, IsCode = true, Language = "CSharp",
                    FileName = "render.cs"
                };
                editor.Select(editor.Text.IndexOf("line 100", StringComparison.Ordinal), 0);
                editor.ScrollToCaret();
                Application.DoEvents();
                var caret = editor.SelectionStart;
                var beforeTop = editor.GetCharIndexFromPosition(new Point(4, 4));
                painter.Render();
                Application.DoEvents();
                var afterTop = editor.GetCharIndexFromPosition(new Point(4, 4));
                Assert(editor.SelectionStart == caret,
                    "Syntax painter must not move the user's caret.");
                Assert(Math.Abs(afterTop - beforeTop) <= 100,
                    $"Syntax painter must not jump the viewport: {beforeTop}→{afterTop}.");
                Assert(painter.CompletedPaints == 1, "One actual initial syntax pass.");

                for (var i = 0; i < 25; i++)
                {
                    painter.Schedule();
                    painter.Render();
                }
                Assert(painter.CompletedPaints == 1 && painter.SuppressedSchedules >= 25,
                    "Repeated idle/stats scheduling must not recolor unchanged text.");
                Assert(editor.SelectionStart == caret,
                    "Unchanged syntax scheduling must not change selection.");

                editor.AppendText("\n// user edited the actual code");
                painter.Render();
                Assert(painter.CompletedPaints == 2,
                    "Exactly one additional pass after a real text mutation.");
                painter.Render();
                Assert(painter.CompletedPaints == 2,
                    "No extra passes after a settled code modification.");

                painter.IsCode = false;
                painter.Render();
                Assert(painter.CompletedPaints == 3,
                    "Explicit mode change should produce one reset pass.");
                dialog.Close();
            }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(20)))
            throw new Exception("Syntax stability STA test timed out.");
        if (error is not null) throw new Exception("Syntax stability failed.", error);
        return Task.CompletedTask;
    }

    private static Task EditorFocusAndWrap()
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var main = new MainForm();
                var editor = Descendants(main).OfType<RichTextBox>().Single();
                var root = Descendants(main).OfType<TableLayoutPanel>()
                    .FirstOrDefault(p => p.ColumnCount == 2 &&
                        p.ColumnStyles.Count > 0 && p.ColumnStyles[0].Width == 231);
                Assert(root is not null, "Sidebar layout must exist.");
                var source = "class Example { string LongLine = \"" +
                    new string('x', 400) + "\"; }";
                editor.Text = source;

                var invoke = typeof(MainForm).GetMethod("ToggleFocusMode",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                Assert(invoke is not null, "F11 focus toggle must exist.");
                invoke!.Invoke(main, null);
                Assert(root!.ColumnStyles[0].Width == 0,
                    "Focus mode frees the sidebar width for editing.");
                Assert(Descendants(main).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Панель F11", StringComparison.Ordinal)),
                    "Focus mode provides a visible way to exit.");
                invoke.Invoke(main, null);
                Assert(root.ColumnStyles[0].Width > 0,
                    "Normal sidebar returns after exiting focus mode.");

                var wrap = typeof(MainForm).GetMethod("ToggleWordWrap",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                Assert(wrap is not null, "Alt+Z wrap toggle must exist.");
                wrap!.Invoke(main, null);
                Assert(editor.WordWrap && editor.ScrollBars == RichTextBoxScrollBars.Vertical,
                    "Wrapped code should have logical lines without horizontal scrolling.");
                wrap.Invoke(main, null);
                Assert(!editor.WordWrap && editor.ScrollBars == RichTextBoxScrollBars.Both,
                    "Unwrapped code must retain a horizontal scrollbar.");
                Assert(editor.Text == source, "View toggles must not mutate source code.");
            }
            catch (Exception ex) { issue = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(15)))
            throw new Exception("Editor view STA test timed out.");
        if (issue is not null) throw new Exception("Editor focus/wrap failed.", issue);
        return Task.CompletedTask;
    }

    private static Task EditorSaveCurrent()
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            var path = Path.Combine(Path.GetTempPath(),
                "KeyER-editor-" + Guid.NewGuid().ToString("N") + ".cs");
            try
            {
                File.WriteAllText(path, "original");
                using var main = new MainForm();
                var editor = Descendants(main).OfType<RichTextBox>().Single();
                var open = typeof(MainForm).GetMethod("OpenDocument",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                open!.Invoke(main, new object[] { path });
                editor.Text = "updated text with кириллица";
                var save = typeof(MainForm).GetMethod("SaveCurrentSource",
                    System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.NonPublic);
                Assert(save is not null, "Ctrl+S current-file save routine exists.");
                save!.Invoke(main, null);
                Assert(File.ReadAllText(path) == editor.Text,
                    "Ctrl+S must update existing file without Save As dialog.");
                var backups = Directory.EnumerateFiles(Path.GetDirectoryName(path)!,
                    Path.GetFileName(path) + ".*.tmp");
                Assert(!backups.Any(), "Atomic save should not leak temp files.");
            }
            catch (Exception ex) { issue = ex; }
            finally { if (File.Exists(path)) File.Delete(path); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(12)))
            throw new Exception("Direct save STA test timed out.");
        if (issue is not null) throw new Exception("Save current file failed.", issue);
        return Task.CompletedTask;
    }

    private static Task StudioAppearanceValidation()
    {
        Theme.Configure(AppearanceMode.Dark, AccentTheme.Iris);
        var darkBackground = Theme.Background;
        var darkAccent = Theme.Accent;
        Theme.Configure(AppearanceMode.Light, AccentTheme.Iris);
        Assert(Theme.Background != darkBackground, "Dark and light palettes must differ.");
        Assert(Theme.Accent != darkAccent, "Accent should be contrast-adjusted in light mode.");
        Theme.Configure(AppearanceMode.Dark, AccentTheme.Mint);
        Assert(Theme.Background == Color.Black,
            "True-black dark background requested by user.");
        Assert(Theme.Accent == darkAccent && Theme.AccentFill == Color.White,
            "Dark mode should remain strictly monochrome across accent choices.");
        Assert(Theme.Foreground.R > 245 && Theme.Foreground.G == Theme.Foreground.R,
            "Dark mode should use near-white readable ink.");
        Assert(Theme.Surface.R == Theme.Surface.G && Theme.Surface.G == Theme.Surface.B &&
               Theme.Input.R == Theme.Input.B,
            "No blue tint in dark panels and editor.");
        Theme.Configure(AppearanceMode.Light, AccentTheme.Iris);
        Assert(Theme.Background == Color.FromArgb(244, 246, 252),
            "Existing light palette must stay unchanged.");
        Theme.Configure(AppearanceMode.Dark, AccentTheme.Iris);

        var invalid = new AppSettings
        {
            Appearance = (AppearanceMode)99,
            Accent = (AccentTheme)99,
            EditorFontSize = 100,
            WindowWidth = 100,
            WindowHeight = 100
        };
        invalid.Validate();
        Assert(invalid.Appearance == AppearanceMode.Dark, "Invalid appearance reset.");
        Assert(invalid.Accent == AccentTheme.Iris, "Invalid accent reset.");
        Assert(invalid.EditorFontSize == 18, "Font clamped.");
        Assert(invalid.WindowWidth >= 760 && invalid.WindowHeight >= 520, "Valid window geometry.");
        return Task.CompletedTask;
    }

    private static Task StudioSearch()
    {
        var finder = new SnippetSearch();
        const string sample = "Alpha alpha ALPHA Привет привет 🙂🙂";
        finder.Update(sample, "alpha", matchCase: false);
        Assert(finder.Offsets.Count == 3, "Case-insensitive count.");
        Assert(finder.Next(0, true, includeCurrent: true) == 0, "Include current match.");
        Assert(finder.Next(0, true) == 6, "Next match.");
        Assert(finder.Next(20, true) == 0, "Wrap forward.");
        Assert(finder.Next(0, false) == 12, "Wrap backward.");
        Assert(finder.OrdinalAt(6) == 2, "Current match ordinal.");

        finder.Update(sample, "ALPHA", matchCase: true);
        Assert(finder.Offsets.Count == 1 && finder.Offsets[0] == 12,
            "Case-sensitive exact match.");

        finder.Update(sample, "ПРИВЕТ", matchCase: false);
        Assert(finder.Offsets.Count == 2, "Cyrillic case fold.");

        finder.Update(sample, "🙂", matchCase: true);
        Assert(finder.Offsets.Count == 2 && finder.Length == 2,
            "Unicode surrogate-pair offsets.");

        finder.Update(sample, "", matchCase: false);
        Assert(finder.Offsets.Count == 0 && finder.Next(0, true) == -1,
            "Empty query never selects text.");

        finder.Update(new string('x', 22000), "x", matchCase: true);
        Assert(finder.Offsets.Count == 10000 && finder.Truncated,
            "Search must cap matches on huge documents.");
        return Task.CompletedTask;
    }

    private static Task StudioUiSmoke()
    {
        Exception? issue = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var main = new MainForm();
                Assert(main.Width >= 785 && main.Height >= 560, "Studio window dimensions.");

                var editor = Descendants(main).OfType<RichTextBox>().Single();
                Assert(editor.AcceptsTab && !editor.WordWrap &&
                       editor.ScrollBars == RichTextBoxScrollBars.Both,
                    "Editor must support horizontal scrolling in code mode.");
                Assert(Descendants(main).OfType<EditorGutter>().Count() == 1,
                    "Dedicated line-number gutter.");
                Assert(Descendants(main).OfType<StudioButton>().Count() >= 10,
                    "Owner-painted primary and quick actions.");
                Assert(Descendants(main).OfType<StudioProgress>().Count() == 1,
                    "Custom progress bar.");
                Assert(Descendants(main).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("окно", StringComparison.OrdinalIgnoreCase)),
                    "Target compatibility check must be visible.");
                Assert(Descendants(main).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Отчёт", StringComparison.Ordinal)),
                    "In-memory session report must be discoverable.");
                Assert(Descendants(main).OfType<ComboBox>().Any(),
                    "Profile and language selectors.");
                Assert(Descendants(main).OfType<ComboBox>().Where(c => c.Visible ||
                       c.AccessibleName == "Язык исходного кода")
                       .All(c => c.DrawMode == DrawMode.OwnerDrawFixed),
                    "All visible dropdown selections must use Studio owner drawing.");
                Assert(Descendants(main).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Фокус", StringComparison.Ordinal)),
                    "Focus mode must be visible in the header.");
                Assert(Descendants(main).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Сохранить", StringComparison.Ordinal)),
                    "Source Save As action exists.");
                Assert(Descendants(main).OfType<Label>().Any(l =>
                    l.Text.Contains("ПЕРЕД ЗАПУСКОМ", StringComparison.Ordinal)),
                    "Readiness guidance visible in sidebar.");
                Assert(Descendants(main).OfType<TextBox>().Any(t =>
                    t.PlaceholderText.Contains("Поиск", StringComparison.Ordinal)),
                    "Improved Find bar present.");
                var onboarding = Descendants(main).OfType<Panel>().FirstOrDefault(x =>
                    x.AccessibleName == "Подготовка исходного текста");
                Assert(onboarding is not null, "First-run onboarding should cover the empty editor.");
                Assert(Descendants(onboarding!).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Вставить", StringComparison.Ordinal)), "Onboarding paste action.");
                Assert(Descendants(onboarding!).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Открыть", StringComparison.Ordinal)), "Onboarding file action.");

                using (var reportWindow = new SessionReportForm(
                    TypingSessionReport.Create(TypingOutcome.FocusLost, 10, 60,
                        TimeSpan.FromSeconds(2), "notepad")))
                {
                    Assert(Descendants(reportWindow).OfType<StudioButton>().Count() >= 2,
                        "Themed report has copy and close actions.");
                }

                using var settings = new SettingsForm(new AppSettings());
                Assert(Descendants(settings).OfType<StudioButton>().Count() >= 6,
                    "Settings side navigation and save controls.");
                Assert(Descendants(settings).OfType<NumericUpDown>().Any(),
                    "Editable profile parameters must remain available.");
                Assert(Descendants(settings).OfType<Label>().Any(l =>
                    l.Text.Contains("Humanizer", StringComparison.Ordinal)),
                    "Humanizer 3.0 settings must be discoverable.");
                Assert(Descendants(settings).OfType<StudioThemePreview>().Count() == 1,
                    "Live theme preview must exist.");
                Assert(Descendants(settings).OfType<StudioButton>().Any(b =>
                    b.Text.Contains("Диагностика", StringComparison.Ordinal)),
                    "Beta support center must be discoverable.");
                Assert(Descendants(settings).OfType<TextBox>().Any(t =>
                    t.PlaceholderText.Contains("Поиск параметра", StringComparison.Ordinal)),
                    "Settings search must be discoverable.");

                using (var theme = new StudioThemePreview
                {
                    Size = new Size(400, 196), PreviewAppearance = AppearanceMode.Dark
                })
                using (var first = new Bitmap(400, 196))
                using (var second = new Bitmap(400, 196))
                {
                    theme.DrawToBitmap(first, new Rectangle(0, 0, 400, 196));
                    theme.PreviewAppearance = AppearanceMode.Light;
                    theme.DrawToBitmap(second, new Rectangle(0, 0, 400, 196));
                    Assert(first.GetPixel(40, 45) != second.GetPixel(40, 45),
                        "Preview must change colors without saving settings.");
                }

                editor.Text = "using System;\nclass Example { int Count = 7; }";
                Assert(editor.Text.Contains("Example"), "Rich editor should accept input.");
                using var painter = new SyntaxPainter(editor)
                {
                    IsCode = true, Enabled = true, FileName = "test.cs"
                };
                _ = editor.Handle; // Ensure the native RichEdit control exists on STA.
                painter.Render();
                editor.Select(0, 5);
                Assert(editor.SelectionColor != Theme.Foreground,
                    "C# 'using' should be syntax highlighted.");
            }
            catch (Exception e) { issue = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(18)))
            throw new Exception("Studio UI smoke test timed out.");
        if (issue is not null) throw new Exception("Studio UI smoke failure.", issue);
        return Task.CompletedTask;
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
}
