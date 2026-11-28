namespace KeyER;

public sealed partial class MainForm
{
    private StudioButton _planPreviewButton = null!;
    private bool _previewOpen;

    private void ShowPlanPreview()
    {
        if (_sessions.IsBusy || _previewOpen || _editor.TextLength == 0) return;
        _previewOpen = true;
        try
        {
            var profile = _settings.GetProfile().Clone();
            var plan = new TypingPlan(_editor.Text, _settings.Mode, profile,
                _settings.SourceFileName, _settings.CodeLanguage);
            var seed = profile.UseFixedSeed ? profile.FixedSeed : Random.Shared.Next();
            using var dialog = new PlanPreviewForm(plan, seed, profile.UseFixedSeed);
            dialog.ShowDialog(this);
        }
        catch (ArgumentException error)
        {
            SetStatus(error.Message);
        }
        finally { _previewOpen = false; }
    }
}

internal sealed class PlanPreviewForm : Form
{
    public PlanPreviewForm(TypingPlan plan, int seed, bool fixedSeed)
    {
        Text = "KeyER — предпросмотр плана";
        Font = Theme.UiFont(9.4F);
        ForeColor = Theme.Foreground;
        BackColor = Theme.Background;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = false;
        ClientSize = new Size(550, 390);
        MinimumSize = new Size(390, 300);
        var body = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
            Padding = new Padding(20), BackColor = Theme.Background
        };
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var heading = Theme.Label("Humanizer 4.0 / План", 17F, true);
        var note = Theme.Label("Локальная симуляция в пустом редакторе. Клавиши не отправляются.", 9F);
        note.MaximumSize = new Size(480, 0);
        var result = new TextBox
        {
            Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, BackColor = Theme.Surface,
            ForeColor = Theme.Foreground, Font = Theme.UiFont(10F),
            Text = "Расчёт плана…", BorderStyle = BorderStyle.FixedSingle
        };
        var notice = Theme.Label(
            "Время не включает отсчёт, ожидание окна, паузу пользователя и сверку IDE. " +
            "Реальный редактор может изменять ввод.", 8.4F);
        notice.MaximumSize = new Size(480, 0);
        var close = new StudioButton
        {
            Text = "Закрыть", Dock = DockStyle.Right, Width = 110,
            Height = 38, Tone = ButtonTone.Primary, DialogResult = DialogResult.Cancel
        };
        CancelButton = close;
        body.Controls.Add(heading, 0, 0);
        body.Controls.Add(note, 0, 1);
        body.Controls.Add(result, 0, 2);
        body.Controls.Add(notice, 0, 3);
        body.Controls.Add(close, 0, 4);
        Controls.Add(body);

        Shown += async (_, _) =>
        {
            using var cancellation = new CancellationTokenSource();
            var finished = false;
            FormClosing += (_, _) =>
            {
                if (!finished) cancellation.Cancel();
            };
            Theme.ApplyWindowFrame(this);
            try
            {
                var summary = await Task.Run(() => PlanSimulator.PreviewAsync(plan, seed, cancellation.Token));
                if (IsDisposed || cancellation.IsCancellationRequested) return;
                var time = TimeSpan.FromMilliseconds(summary.DurationMilliseconds);
                result.Text = $"Seed: {seed} ({(fixedSeed ? "фиксированный" : "случайный образец")})\r\n" +
                    $"Запланированное время: {(long)time.TotalHours} ч {time.Minutes} мин {time.Seconds} с\r\n" +
                    $"Действия ввода: {summary.InputActions:N0}\r\n" +
                    $"Паузы: {summary.DelayActions:N0}\r\n" +
                    $"Навигация / коррекция: {summary.NavigationActions:N0}\r\n" +
                    $"Точный результат: {(summary.ExactResult ? "ДА" : "НЕТ")}\r\n\r\n" +
                    "Для повторения установите фиксированный seed в настройках профиля.";
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!IsDisposed && !cancellation.IsCancellationRequested)
                    result.Text = "Не удалось выполнить локальную симуляцию.";
            }
            finally { finished = true; }
        };
    }
}
