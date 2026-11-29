using System.Drawing;

namespace KeyER;

public sealed partial class MainForm
{
    private const int MaximumDocuments = 16;
    private sealed class DocumentTab
    {
        public required RichTextBox Editor { get; init; }
        public required SyntaxPainter Painter { get; init; }
        public required string Untitled { get; init; }
        public StudioButton Button { get; set; } = null!;
        public string? Path { get; set; }
        public string? Stamp { get; set; }
        public System.Text.Encoding Encoding { get; set; } = SourceFileCodec.Utf8;
        public string NewLine { get; set; } = "\n";
        public string FileName { get; set; } = "";
        public bool Dirty { get; set; }
        public bool EditingBlank { get; set; }
        public TypingMode Mode { get; set; }
        public string Language { get; set; } = "Auto";
        public bool Wrap { get; set; }
        public int Zoom { get; set; } = 100;
    }

    private readonly List<DocumentTab> _documents = [];
    private DocumentTab _activeDocument = null!;
    private FlowLayoutPanel _tabList = null!;
    private StudioButton _addTab = null!, _closeTab = null!, _zoomMinus = null!, _zoomReset = null!, _zoomPlus = null!;
    private int _nextDocumentNumber;
    private bool _switchingDocuments, _closingDocuments, _documentDialogOpen;
    private string? _fileStamp;
    private System.Text.Encoding _fileEncoding = SourceFileCodec.Utf8;
    private string _fileNewLine = "\n";

    private Control CreateDocumentBar()
    {
        var bar = new Panel
        {
            Dock = DockStyle.Top, Height = 52, Padding = new Padding(8, 3, 6, 2),
            BackColor = Theme.Surface, Tag = "surface", AccessibleName = "Панель вкладок"
        };
        var commands = new FlowLayoutPanel
        {
            Dock = DockStyle.Right, Width = 230, WrapContents = false,
            BackColor = Theme.Surface, Tag = "surface", Padding = Padding.Empty
        };
        StudioButton Button(string text, int width, string name, Action action)
        {
            var button = new StudioButton
            {
                Text = text, Width = width, Height = 32, Margin = new Padding(2),
                Tone = ButtonTone.Quiet, AccessibleName = name
            };
            button.Click += (_, _) => action();
            _tips.SetToolTip(button, name);
            commands.Controls.Add(button);
            return button;
        }
        _addTab = Button("+", 34, "Новая вкладка (Ctrl+N)", NewDocument);
        _closeTab = Button("×", 34, "Закрыть вкладку (Ctrl+W)", CloseActiveDocument);
        _zoomMinus = Button("−", 30, "Уменьшить масштаб (Ctrl+−)", () => ChangeEditorZoom(-10));
        _zoomReset = Button("100%", 60, "Сбросить масштаб (Ctrl+0)", () => ChangeEditorZoom(0));
        _zoomPlus = Button("+", 30, "Увеличить масштаб (Ctrl++)", () => ChangeEditorZoom(10));
        _tabList = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false, AutoScroll = true, BackColor = Theme.Surface,
            Tag = "surface", AccessibleName = "Открытые документы", Padding = Padding.Empty
        };
        bar.Controls.Add(_tabList);
        bar.Controls.Add(commands);
        return bar;
    }

    private RichTextBox CreateSourceEditor() => new()
    {
        Dock = DockStyle.Fill, Multiline = true, AcceptsTab = true,
        ScrollBars = RichTextBoxScrollBars.Both, WordWrap = false,
        BorderStyle = BorderStyle.None, DetectUrls = false,
        HideSelection = false, EnableAutoDragDrop = false,
        Font = new Font("Cascadia Code", _settings.EditorFontSize),
        BackColor = Theme.Input, ForeColor = Theme.Foreground,
        ShortcutsEnabled = true, AllowDrop = true,
        AccessibleName = "Редактор исходного текста и кода"
    };

    private void WireSourceEditor(RichTextBox editor)
    {
        bool Active() => ReferenceEquals(editor, _editor) && !_switchingDocuments && !_closing;
        editor.TextChanged += (_, _) =>
        {
            if (!Active() || _syntaxPainter?.IsPainting == true) return;
            _documentRevision++;
            if (!_importing) _modified = true;
            if (editor.TextLength > 0) _editingBlank = true;
            RefreshEmptyState();
            if (!_sessions.IsBusy && _progress is not null && _progress.Value != 0)
            {
                ResetSourceProgress();
                SetStatus("Исходник изменён. Готов к новому запуску.");
            }
            _statsTimer.Stop();
            _statsTimer.Start();
            _gutter?.Invalidate();
            RefreshActiveTab();
            UpdateButtons();
        };
        editor.SelectionChanged += (_, _) =>
        {
            if (!Active() || _syntaxPainter?.IsPainting == true) return;
            UpdateCaret();
            _gutter?.Invalidate();
        };
        editor.VScroll += (_, _) => { if (Active()) _gutter?.Invalidate(); };
        editor.MouseWheel += (_, _) =>
        {
            if (!Active()) return;
            _gutter?.Invalidate();
            // RichEdit handles Ctrl+wheel natively. Read its actual zoom after
            // the native event, without writing to the text or undo buffer.
            if ((ModifierKeys & Keys.Control) != 0 && editor.IsHandleCreated)
                BeginInvoke(new Action(() =>
                {
                    if (Active() && !editor.IsDisposed) SynchronizeNativeZoom();
                }));
        };
        editor.DragEnter += FileDragEnter;
        editor.DragDrop += FileDropped;
    }

    private void InitializeDocumentTabs()
    {
        _settings.SourceFileName = "";
        _activeDocument = AddTab(_editor, _syntaxPainter);
        SaveActiveMetadata();
        RefreshActiveTab();
    }

    private DocumentTab AddTab(RichTextBox editor, SyntaxPainter painter)
    {
        var tab = new DocumentTab
        {
            Editor = editor, Painter = painter, Untitled = $"Фрагмент {++_nextDocumentNumber}",
            Mode = _settings.Mode, Language = _settings.CodeLanguage
        };
        tab.Button = new StudioButton
        {
            Text = tab.Untitled, Width = 145, Height = 32,
            Tone = ButtonTone.Quiet, AlignLeft = true, Margin = new Padding(2),
            AccessibleName = tab.Untitled
        };
        tab.Button.Click += (_, _) => ActivateDocument(tab);
        _documents.Add(tab);
        _tabList.Controls.Add(tab.Button);
        return tab;
    }

    private void SaveActiveMetadata()
    {
        if (_activeDocument is null) return;
        _activeDocument.Path = _openedFilePath;
        _activeDocument.Stamp = _fileStamp;
        _activeDocument.Encoding = _fileEncoding;
        _activeDocument.NewLine = _fileNewLine;
        _activeDocument.FileName = _settings.SourceFileName;
        _activeDocument.Dirty = _modified;
        _activeDocument.EditingBlank = _editingBlank;
        _activeDocument.Mode = _settings.Mode;
        _activeDocument.Language = _settings.CodeLanguage;
        _activeDocument.Wrap = _wordWrap;
    }

    private void RefreshActiveTab()
    {
        if (_activeDocument is null) return;
        SaveActiveMetadata();
        foreach (var tab in _documents)
        {
            var title = string.IsNullOrWhiteSpace(tab.FileName) ? tab.Untitled : tab.FileName;
            var shortTitle = title.Length > 20 ? title[..17] + "…" : title;
            var caption = (tab.Dirty ? "● " : "") + shortTitle;
            if (tab.Button.Text != caption) tab.Button.Text = caption;
            tab.Button.AccessibleName = title + (tab.Dirty ? " (не сохранено)" : "");
            var tone = ReferenceEquals(tab, _activeDocument) ? ButtonTone.Soft : ButtonTone.Quiet;
            if (tab.Button.Tone != tone) tab.Button.Tone = tone;
            var tip = tab.Path ?? tab.Untitled;
            if (_tips.GetToolTip(tab.Button) != tip) _tips.SetToolTip(tab.Button, tip);
        }
    }

    private bool DocumentsLocked => _sessions.IsBusy || _closeRequested || _previewOpen || _documentDialogOpen || _closing;

    private void ActivateDocument(DocumentTab tab, bool focus = true)
    {
        if (DocumentsLocked || ReferenceEquals(tab, _activeDocument) || !_documents.Contains(tab)) return;
        SaveActiveMetadata();
        _statsTimer.Stop();
        _switchingDocuments = true;
        try
        {
            _syntaxPainter.SuspendPending();
            _editor.Hide();
            _activeDocument = tab;
            _editor = tab.Editor;
            _syntaxPainter = tab.Painter;
            _gutter.Editor = _editor;
            _openedFilePath = tab.Path;
            _fileStamp = tab.Stamp;
            _fileEncoding = tab.Encoding;
            _fileNewLine = tab.NewLine;
            _modified = tab.Dirty;
            _editingBlank = tab.EditingBlank;
            _wordWrap = tab.Wrap;
            _settings.Mode = tab.Mode;
            _settings.CodeLanguage = tab.Language;
            _settings.SourceFileName = tab.FileName;
            _registering = true;
            try
            {
                _mode.SelectedIndex = (int)tab.Mode;
                _languagePicker.SelectedItem = tab.Language;
            }
            finally { _registering = false; }
            _documentRevision++;
            _searchRevision = -1;
            RefreshEmptyState();
            ResetSourceProgress();
            UpdateZoomButtons();
            RefreshActiveTab();
            UpdateStats();
            UpdateButtons();
            if (_searchPanel.Visible) FindInEditor(true, quiet: true, preserveSelection: true);
            _tabList.ScrollControlIntoView(tab.Button);
        }
        finally { _switchingDocuments = false; }
        if (focus && _editor.Visible) _editor.Focus();
    }

    private DocumentTab? CreateDocument()
    {
        if (DocumentsLocked) return null;
        if (_documents.Count >= MaximumDocuments)
        {
            SetStatus($"Открыто {MaximumDocuments} вкладок. Закройте одну, чтобы открыть ещё.");
            return null;
        }
        var editor = CreateSourceEditor();
        editor.Visible = false;
        _editorSurface.Controls.Add(editor);
        WireSourceEditor(editor);
        var painter = new SyntaxPainter(editor);
        var tab = AddTab(editor, painter);
        tab.EditingBlank = true;
        ActivateDocument(tab);
        return tab;
    }

    private void NewDocument()
    {
        if (CreateDocument() is not null) SetStatus("Новая вкладка. Добавьте исходный текст.");
    }

    private void CycleDocument(int direction)
    {
        if (DocumentsLocked || _documents.Count < 2) return;
        var index = (_documents.IndexOf(_activeDocument) + direction + _documents.Count) % _documents.Count;
        ActivateDocument(_documents[index]);
    }

    private bool ConfirmDirtyActive()
    {
        if (!_modified) return true;
        DialogResult choice;
        _documentDialogOpen = true;
        try { choice = StudioDialog.SaveChanges(this, _activeDocument.Button.AccessibleName ?? "Исходник"); }
        finally { _documentDialogOpen = false; }
        switch (choice)
        {
            case DialogResult.Yes: return TrySaveCurrentSource();
            case DialogResult.No: return true;
            default: return false;
        }
    }

    private void CloseActiveDocument()
    {
        if (DocumentsLocked || !ConfirmDirtyActive()) return;
        var closing = _activeDocument;
        if (_documents.Count == 1)
        {
            // Keep one pristine tab so the workspace never has a null editor.
            _switchingDocuments = true;
            try
            {
                _editor.Clear();
                _editor.ClearUndo();
                _activeDocument.Zoom = 100;
                _editor.ZoomFactor = 1f;
                _openedFilePath = _fileStamp = null;
                _fileEncoding = SourceFileCodec.Utf8;
                _fileNewLine = "\n";
                _settings.SourceFileName = "";
                _modified = false;
                _editingBlank = false;
                _documentRevision++;
                _searchRevision = -1;
                RefreshEmptyState();
                ResetSourceProgress();
                UpdateStats();
                UpdateButtons();
            }
            finally { _switchingDocuments = false; }
        }
        else
        {
            var index = _documents.IndexOf(closing);
            ActivateDocument(_documents[index == 0 ? 1 : index - 1]);
            _documents.Remove(closing);
            _tabList.Controls.Remove(closing.Button);
            _editorSurface.Controls.Remove(closing.Editor);
            closing.Painter.Dispose();
            closing.Editor.Dispose();
            closing.Button.Dispose();
            RefreshActiveTab();
            UpdateButtons();
        }
        SetStatus("Вкладка закрыта.");
    }

    private bool ConfirmCloseDocuments()
    {
        if (_closingDocuments) return false;
        _closingDocuments = true;
        var original = _activeDocument;
        try
        {
            SaveActiveMetadata();
            foreach (var tab in _documents.ToArray())
            {
                if (!tab.Dirty) continue;
                ActivateDocument(tab);
                if (!ConfirmDirtyActive()) { ActivateDocument(original); return false; }
                // Discard does not remove text; every document remains intact
                // if a later tab's dialog cancels closing the application.
            }
            return true;
        }
        finally { _closingDocuments = false; }
    }

    private void ChangeEditorZoom(int delta)
    {
        if (DocumentsLocked) return;
        var zoom = delta == 0 ? 100 : Math.Clamp(_activeDocument.Zoom + delta, 50, 200);
        _activeDocument.Zoom = zoom;
        _editor.ZoomFactor = zoom / 100f;
        UpdateZoomButtons();
        _gutter.Invalidate();
    }

    private void SynchronizeNativeZoom()
    {
        if (_activeDocument is null) return;
        var native = _editor.ZoomFactor;
        var zoom = Math.Clamp((int)Math.Round(native * 100), 50, 200);
        _activeDocument.Zoom = zoom;
        if (native < .5f || native > 2f) _editor.ZoomFactor = zoom / 100f;
        UpdateZoomButtons();
        _gutter.Invalidate();
    }

    private void UpdateZoomButtons()
    {
        if (_activeDocument is null || _zoomReset is null) return;
        _zoomReset.Text = $"{_activeDocument.Zoom}%";
        _zoomMinus.Enabled = !DocumentsLocked && _activeDocument.Zoom > 50;
        _zoomPlus.Enabled = !DocumentsLocked && _activeDocument.Zoom < 200;
        _zoomReset.Enabled = !DocumentsLocked;
    }

    private void DisposeDocumentPainters()
    {
        foreach (var tab in _documents) tab.Painter.Dispose();
    }
}
