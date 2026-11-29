namespace KeyER;

public sealed partial class MainForm
{
    private bool ConfirmDocumentAction(string title, string message)
    {
        _documentDialogOpen = true;
        try { return StudioDialog.Confirm(this, title, message); }
        finally { _documentDialogOpen = false; }
    }

    private void ClearSource()
    {
        if (_editor.ReadOnly || DocumentsLocked || _editor.TextLength == 0) return;
        if (!ConfirmDocumentAction("Очистить вкладку?",
            "Текст текущей вкладки будет очищен. Другие документы останутся без изменений.\n\n" +
            "Файл на диске не изменится до сохранения.")) return;
        _editingBlank = true;
        _editor.SelectAll();
        _editor.SelectedText = "";
        _modified = true;
        RefreshEmptyState();
        ResetSourceProgress();
        UpdateStats();
        UpdateButtons();
        SetStatus("Вкладка очищена. Изменение ещё не сохранено.");
    }

    private void ResetSourceProgress()
    {
        if (_progress is null || _progressPercent is null) return;
        _progress.Value = 0;
        _progressPercent.Text = "0%";
        // The previous post-run report remains accessible on demand.
    }

    private void SaveCurrentSource() => TrySaveCurrentSource();

    private bool TrySaveCurrentSource()
    {
        if (_editor.ReadOnly || DocumentsLocked) return false;
        if (string.IsNullOrWhiteSpace(_openedFilePath)) return TrySaveSourceAs();
        try
        {
            if (_fileStamp is null)
                throw new IOException("Нет контрольной суммы открытого файла.");
            PersistDocument(_openedFilePath, _fileStamp, false);
            SetStatus("Изменения сохранены в текущий файл.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException)
        {
            DiagnosticLog.Error("document-save", ex);
            SetStatus("Не удалось сохранить: файл мог измениться на диске. Сохраните копию через Ctrl+Shift+S.");
            return false;
        }
    }

    private void PersistDocument(string path, string? stamp, bool expectAbsent)
    {
        var text = SourceFileCodec.WithNewLines(_editor.Text, _fileNewLine);
        var bytes = _fileEncoding.GetByteCount(text) + _fileEncoding.GetPreamble().Length;
        if (bytes > SourceFileCodec.MaximumBytes || !UnicodeElements.IsWellFormed(text))
            throw new IOException("Размер или кодировка исходника не поддерживаются.");
        AtomicDocumentWriter.WriteText(path, text, _fileEncoding, stamp, expectAbsent);
        // Derive the fingerprint from our exact committed bytes, not a second
        // read which could observe an unrelated concurrent external rewrite.
        var encoded = _fileEncoding.GetPreamble().Concat(_fileEncoding.GetBytes(text)).ToArray();
        _fileStamp = SourceFileCodec.Stamp(encoded);
        _openedFilePath = Path.GetFullPath(path);
        _settings.SourceFileName = Path.GetFileName(path);
        _modified = false;
        UpdateStats();
        UpdateButtons();
    }

    private void SaveSourceAs() => TrySaveSourceAs();

    private bool TrySaveSourceAs()
    {
        if (DocumentsLocked || _editor.ReadOnly) return false;
        using var dialog = new SaveFileDialog
        {
            Title = "Сохранить исходник как...",
            Filter = "Текстовый файл (*.txt)|*.txt|Исходный файл (*.cs;*.py;*.js;*.ts;*.cpp)|*.cs;*.py;*.js;*.ts;*.cpp|Все файлы (*.*)|*.*",
            InitialDirectory = _openedFilePath is null
                ? "" : Path.GetDirectoryName(_openedFilePath) ?? "",
            FileName = string.IsNullOrWhiteSpace(_settings.SourceFileName)
                ? (_settings.Mode == TypingMode.Code ? "snippet.cs" : "text.txt")
                : _settings.SourceFileName,
            AddExtension = true,
            DefaultExt = _settings.Mode == TypingMode.Code ? "cs" : "txt",
            OverwritePrompt = true, RestoreDirectory = true
        };
        _documentDialogOpen = true;
        DialogResult result;
        try { result = dialog.ShowDialog(this); }
        finally { _documentDialogOpen = false; }
        if (result != DialogResult.OK) return false;
        try
        {
            var full = Path.GetFullPath(dialog.FileName);
            SaveActiveMetadata();
            if (_documents.Any(tab => !ReferenceEquals(tab, _activeDocument) &&
                string.Equals(tab.Path, full, StringComparison.OrdinalIgnoreCase)))
            {
                SetStatus("Этот путь уже открыт в другой вкладке.");
                return false;
            }
            if (string.Equals(_openedFilePath, full, StringComparison.OrdinalIgnoreCase))
                return TrySaveCurrentSource();
            var exists = File.Exists(full);
            var stamp = exists ? SourceFileCodec.Stamp(SourceFileCodec.ReadBounded(full)) : null;
            PersistDocument(full, stamp, !exists);
            SetStatus("Файл сохранён. Исходник остаётся открытым в редакторе.");
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException)
        {
            DiagnosticLog.Error("document-save", ex);
            SetStatus("Не удалось сохранить исходник. Проверьте папку, кодировку и права доступа.");
            return false;
        }
    }

    private void OpenDocument(string path)
    {
        if (DocumentsLocked) return;
        try
        {
            path = Path.GetFullPath(path);
            SaveActiveMetadata();
            var already = _documents.FirstOrDefault(tab =>
                string.Equals(tab.Path, path, StringComparison.OrdinalIgnoreCase));
            if (already is not null)
            {
                ActivateDocument(already);
                SetStatus("Файл уже открыт.");
                return;
            }
            if (!File.Exists(path)) { SetStatus("Указанный файл не найден."); return; }
            var bytes = new FileInfo(path).Length;
            if (bytes > SourceFileCodec.MaximumBytes)
            {
                SetStatus("Файл больше 10 МБ. Откройте меньший фрагмент.");
                return;
            }
            if (bytes > 2_000_000 && !ConfirmDocumentAction("Большой документ",
                    "Файл больше 2 МБ. Подсветка отключается для больших файлов.\n\nОткрыть его?"))
                return;
            var snapshot = SourceFileCodec.Read(path);
            // Read and validate before creating/reusing a tab.
            if (_modified || _openedFilePath is not null || _editor.TextLength > 0)
                if (CreateDocument() is null) return;
            _importing = true;
            try
            {
                _editor.Text = snapshot.Text;
                _editor.ClearUndo();
            }
            finally { _importing = false; }
            _editingBlank = true;
            _openedFilePath = path;
            _fileStamp = snapshot.Stamp;
            _fileEncoding = snapshot.Encoding;
            _fileNewLine = snapshot.NewLine;
            _settings.SourceFileName = Path.GetFileName(path);
            _modified = false;
            RefreshEmptyState();
            ResetSourceProgress();
            _editor.Select(0, 0);
            _editor.ScrollToCaret();
            UpdateStats();
            UpdateButtons();
            SetStatus("Открыт файл: " + _settings.SourceFileName);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            System.Security.SecurityException or ArgumentException)
        {
            DiagnosticLog.Error("document-open", ex);
            SetStatus("Не удалось открыть текстовый файл. Проверьте кодировку и права доступа.");
        }
    }

    private void FileDragEnter(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true &&
            !DocumentsLocked &&
            e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
            File.Exists(paths[0]))
        {
            e.Effect = DragDropEffects.Copy;
            return;
        }
        e.Effect = DragDropEffects.None;
    }

    private void FileDropped(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths)
            OpenDocument(paths[0]);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.N)) { NewDocument(); return true; }
        if (keyData == (Keys.Control | Keys.W)) { CloseActiveDocument(); return true; }
        if (keyData == (Keys.Control | Keys.Tab)) { CycleDocument(1); return true; }
        if (keyData == (Keys.Control | Keys.Shift | Keys.Tab)) { CycleDocument(-1); return true; }
        if (keyData == (Keys.Control | Keys.D0) || keyData == (Keys.Control | Keys.NumPad0))
        { ChangeEditorZoom(0); return true; }
        if (keyData == (Keys.Control | Keys.Oemplus) || keyData == (Keys.Control | Keys.Add) ||
            keyData == (Keys.Control | Keys.Shift | Keys.Oemplus))
        { ChangeEditorZoom(10); return true; }
        if (keyData == (Keys.Control | Keys.OemMinus) || keyData == (Keys.Control | Keys.Subtract))
        { ChangeEditorZoom(-10); return true; }
        if (keyData == (Keys.Control | Keys.H)) { if (!DocumentsLocked) { ToggleFind(true); ShowReplaceRow(true); } return true; }
        if (keyData == Keys.Escape && _searchPanel.Visible) { ToggleFind(false); return true; }
        if (keyData == (Keys.Control | Keys.Shift | Keys.S))
        {
            SaveSourceAs();
            return true;
        }
        if (keyData == (Keys.Control | Keys.S))
        {
            SaveCurrentSource();
            return true;
        }
        if (keyData == (Keys.Control | Keys.O))
        {
            OpenFile();
            return true;
        }
        if (keyData == Keys.F11)
        {
            ToggleFocusMode();
            return true;
        }
        if (keyData == (Keys.Alt | Keys.Z))
        {
            ToggleWordWrap();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F))
        {
            ToggleFind(true);
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void UpdateDocumentChrome()
    {
        if (_sourceBadge is null || _profileDetails is null || _readyStep is null) return;

        var name = string.IsNullOrWhiteSpace(_settings.SourceFileName)
            ? "НОВЫЙ ФРАГМЕНТ" : _settings.SourceFileName;
        _sourceBadge.Text = (_modified ? "●  " : "◉  ") + name;
        _sourceBadge.ForeColor = _modified ? Theme.Warning : Theme.Accent;
        _sourceBadge.Tag = _modified ? "warning" : "accent";
        _tips.SetToolTip(_sourceBadge, _modified
            ? "Исходник изменён. Ctrl+Shift+S — сохранить как файл."
            : "Редактор не изменяет файл на диске без явного сохранения.");

        var profile = _settings.GetProfile();
        _profileDetails.Text = $"{profile.CharactersPerMinute} сим/мин  ·  {(profile.EnableCorrections ? profile.TypoPercent : 0):0.#}% ошибок";

        var ready = _editor.TextLength > 0;
        _readyStep.Text = ready ? "✓  1. Исходный текст готов" : "○  1. Добавьте исходный текст";
        _readyStep.ForeColor = ready ? Theme.Success : Theme.Accent;
        _readyStep.Tag = ready ? "success" : "accent";

        if (_estimateLabel is not null)
        {
            _estimateLabel.Text = ready
                ? "Время: см. «План»"
                : "Добавьте исходник, чтобы начать";
            _tips.SetToolTip(_estimateLabel,
                "Длительность рассчитывается по фактическим действиям Humanizer в локальном предпросмотре.");
        }
    }

    private static string FormatDuration(int seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Clamp(seconds, 0, 1_000_000));
        return span.TotalHours >= 1 ? $"{(int)span.TotalHours} ч {span.Minutes} мин"
             : span.TotalMinutes >= 1 ? $"{(int)span.TotalMinutes} мин {span.Seconds} с"
             : $"{span.Seconds} с";
    }
}
