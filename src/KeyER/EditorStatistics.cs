namespace KeyER;

internal sealed class EditorStatistics
{
    private long _revision = -1;
    public string Content { get; private set; } = "";
    public int Words { get; private set; }
    public int Scans { get; private set; }

    public void Refresh(long revision, Func<string> read)
    {
        if (_revision == revision) return;
        var content = read();
        var words = 0;
        var inside = false;
        foreach (var c in content)
        {
            var letter = char.IsLetterOrDigit(c);
            if (letter && !inside) words++;
            inside = letter;
        }
        Content = content;
        Words = words;
        _revision = revision;
        Scans++;
    }
}
