namespace KeyER;

public sealed partial class MainForm
{
    private bool _wholeWord, _regexSearch;
    private long _searchRevision = -1;
    private string _searchKey = "";
    private TextBox _replaceField = null!;
    private StudioButton _replaceOne = null!, _replaceAll = null!, _wholeToggle = null!, _regexToggle = null!, _replaceToggle = null!;
    private TableLayoutPanel _replaceRow = null!;

    private void CreateReplaceRow()
    {
        _replaceRow = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 34, ColumnCount = 6, RowCount = 1,
            Visible = false, BackColor = Theme.Surface, Tag = "surface", Margin = Padding.Empty
        };
        _replaceRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (var width in new float[] { -1, 38, 42, 84, 94, 36 })
            _replaceRow.ColumnStyles.Add(width < 0 ? new ColumnStyle(SizeType.Percent, 100) :
                new ColumnStyle(SizeType.Absolute, width));
        _replaceField = new TextBox
        {
            BorderStyle = BorderStyle.None, Font = Theme.UiFont(10.1F),
            BackColor = Theme.SurfaceRaised, ForeColor = Theme.Foreground,
            PlaceholderText = "Текст замены", Dock = DockStyle.Fill, Margin = new Padding(6, 7, 6, 4)
        };
        StudioButton Add(string text, int col, string tip, Action clicked)
        {
            var button = new StudioButton
            {
                Text = text, Dock = DockStyle.Fill, Tone = ButtonTone.Quiet,
                Margin = new Padding(1, 2, 1, 2), AccessibleName = tip
            };
            button.Click += (_, _) => clicked();
            _tips.SetToolTip(button, tip);
            _replaceRow.Controls.Add(button, col, 0);
            return button;
        }
        _replaceRow.Controls.Add(_replaceField, 0, 0);
        _wholeToggle = Add("Ab", 1, "Только целые слова", () =>
        {
            _wholeWord = !_wholeWord;
            _wholeToggle.Tone = _wholeWord ? ButtonTone.Primary : ButtonTone.Quiet;
            FindInEditor(true, quiet: true);
        });
        _regexToggle = Add(".*", 2, "Регулярное выражение (.NET): группы замены $1, $2", () =>
        {
            _regexSearch = !_regexSearch;
            _regexToggle.Tone = _regexSearch ? ButtonTone.Primary : ButtonTone.Quiet;
            FindInEditor(true, quiet: true);
        });
        _replaceOne = Add("Заменить", 3, "Заменить выбранное совпадение", ReplaceCurrentMatch);
        _replaceAll = Add("Все", 4, "Заменить все совпадения в активной вкладке", ReplaceAllMatches);
        Add("×", 5, "Скрыть замену и параметры поиска", () => ShowReplaceRow(false));
        _searchPanel.Controls.Add(_replaceRow);
        _replaceField.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter) { ReplaceCurrentMatch(); e.SuppressKeyPress = true; }
        };
    }

    private void ShowReplaceRow(bool show)
    {
        _replaceRow.Visible = show;
        _searchPanel.Height = ScaleUi(show ? 81 : 43);
        if (show)
        {
            _replaceField.Focus();
            UpdateReplaceButtons();
        }
    }

    private void EnsureSearch()
    {
        var key = $"{_caseSensitive}:{_wholeWord}:{_regexSearch}:{_findField.Text}";
        if (_searchRevision == _documentRevision && _searchKey == key) return;
        _search.Update(_editor.Text, _findField.Text, _caseSensitive, _wholeWord, _regexSearch);
        _searchRevision = _documentRevision;
        _searchKey = key;
    }

    private void UpdateReplaceButtons()
    {
        if (_replaceOne is null) return;
        var can = !DocumentsLocked && !_editor.ReadOnly && _search.Error is null && _search.Offsets.Count > 0;
        _replaceOne.Enabled = can;
        _replaceAll.Enabled = can && !_search.Truncated;
        _replaceField.Enabled = !DocumentsLocked;
    }

    private void ReplaceCurrentMatch()
    {
        if (DocumentsLocked || _editor.ReadOnly) return;
        EnsureSearch();
        var start = _editor.SelectionStart;
        var length = _editor.SelectionLength;
        if (!_search.TryReplacement(start, length, _replaceField.Text, out var value))
        {
            FindInEditor(true, quiet: true);
            SetStatus("Выберите совпадение для замены или проверьте выражение.");
            return;
        }
        _editor.SelectedText = value;
        _editor.Select(Math.Min(start + value.Length, _editor.TextLength), 0);
        FindInEditor(true, quiet: true);
        SetStatus("Совпадение заменено в текущей вкладке.");
    }

    private void ReplaceAllMatches()
    {
        if (DocumentsLocked || _editor.ReadOnly) return;
        EnsureSearch();
        if (!_search.TryReplaceAll(_replaceField.Text, out var result))
        {
            SetStatus("Замена всех недоступна: нет совпадений, лимит или ошибка выражения.");
            return;
        }
        var revision = _documentRevision;
        if (!ConfirmDocumentAction("Заменить все совпадения?",
            $"Будет заменено {_search.Offsets.Count:N0} совпадений только в текущей вкладке. Файл на диске не изменится."))
            return;
        if (revision != _documentRevision || DocumentsLocked) return;
        var caret = _editor.SelectionStart;
        _editor.SelectAll();
        _editor.SelectedText = result;
        _editor.Select(Math.Min(caret, _editor.TextLength), 0);
        FindInEditor(true, quiet: true, preserveSelection: true);
        SetStatus("Все совпадения заменены. Изменения не сохранены.");
    }
}
