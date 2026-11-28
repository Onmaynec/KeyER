using System.Text;
using KeyER;

internal sealed class BufferDevice : ITypingDevice
{
    private readonly StringBuilder _buffer = new();
    public bool Active { get; set; } = true;
    public bool ModifiersHeld { get; set; }
    public int ChangeFocusAfter { get; set; } = -1;
    public Action? OnEvent { get; set; }
    public int Cursor { get; private set; }
    public int Events { get; private set; }
    public string Text => _buffer.ToString();

    public bool IsTargetActive(IntPtr target) => Active && target == new IntPtr(4242);
    public bool AreModifiersHeld => ModifiersHeld;

    private void Touched()
    {
        Events++;
        if (Events == ChangeFocusAfter) Active = false;
        OnEvent?.Invoke();
    }

    private int? _selectionAnchor;
    public int DeleteEvents { get; private set; }
    public int BackspaceEvents { get; private set; }
    public int SelectionEvents { get; private set; }
    public int ShiftEnterEvents { get; private set; }

    private void RemoveSelection()
    {
        if (_selectionAnchor is null) return;
        var start = Math.Min(Cursor, _selectionAnchor.Value);
        var end = Math.Max(Cursor, _selectionAnchor.Value);
        _buffer.Remove(start, end - start);
        Cursor = start;
        _selectionAnchor = null;
    }

    public void TypeUnicode(char character)
    {
        RemoveSelection();
        _buffer.Insert(Cursor++, character);
        Touched();
    }

    public void TypeUnicodeElement(string element)
    {
        RemoveSelection();
        _buffer.Insert(Cursor, element);
        Cursor += element.Length;
        Elements.Add(element);
        Touched();
    }

    public List<string> Elements { get; } = [];

    public void PressKey(Keys key)
    {
        if (key is Keys.Enter or Keys.Tab or Keys.Back or Keys.Delete)
            RemoveSelection();
        else
            _selectionAnchor = null;
        switch (key)
        {
            case Keys.Enter:
                _buffer.Insert(Cursor++, '\n');
                break;
            case Keys.Tab:
                _buffer.Insert(Cursor++, '\t');
                break;
            case Keys.Back:
                BackspaceEvents++;
                if (Cursor > 0) _buffer.Remove(--Cursor, 1);
                break;
            case Keys.Delete:
                DeleteEvents++;
                if (Cursor < _buffer.Length) _buffer.Remove(Cursor, 1);
                break;
            case Keys.Left:
                if (Cursor > 0) Cursor--;
                break;
            case Keys.Right:
                if (Cursor < _buffer.Length) Cursor++;
                break;
            case Keys.Home:
                while (Cursor > 0 && _buffer[Cursor - 1] != '\n') Cursor--;
                break;
            case Keys.End:
                while (Cursor < _buffer.Length && _buffer[Cursor] != '\n') Cursor++;
                break;
            default:
                throw new NotSupportedException("Unexpected test key: " + key);
        }
        Touched();
    }

    public void PressChord(Keys modifier, Keys key)
    {
        if (modifier != Keys.ShiftKey)
            throw new NotSupportedException($"Unexpected chord: {modifier}+{key}");

        if (key == Keys.Enter)
        {
            ShiftEnterEvents++;
            RemoveSelection();
            _buffer.Insert(Cursor++, '\n');
        }
        else if (key == Keys.Left)
        {
            SelectionEvents++;
            _selectionAnchor ??= Cursor;
            if (Cursor > 0) Cursor--;
        }
        else throw new NotSupportedException($"Unexpected chord: {modifier}+{key}");
        Touched();
    }
}
