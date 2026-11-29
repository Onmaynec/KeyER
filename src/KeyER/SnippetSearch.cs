using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace KeyER;

/// <summary>Bounded, side-effect free search and replacement planning.</summary>
internal sealed class SnippetSearch
{
    private const int MaximumMatches = 10_000;
    private const int MaximumRegexSource = 2_000_000;
    private const int MaximumOutput = 10_000_000;
    private readonly List<int> _offsets = [];
    private readonly List<int> _lengths = [];
    private readonly List<Match?> _regexMatches = [];
    private string _source = "";
    public IReadOnlyList<int> Offsets => _offsets;
    public bool Truncated { get; private set; }
    public int Length { get; private set; }
    public string? Error { get; private set; }

    public void Update(string source, string query, bool matchCase, bool wholeWord = false, bool regex = false)
    {
        _source = source;
        _offsets.Clear();
        _lengths.Clear();
        _regexMatches.Clear();
        Truncated = false;
        Error = null;
        Length = query.Length;
        if (string.IsNullOrEmpty(query) || string.IsNullOrEmpty(source)) return;
        if (!UnicodeElements.IsWellFormed(query))
        { Error = "Некорректный Unicode в запросе."; return; }
        if (query.Length > 4096 || (regex && source.Length > MaximumRegexSource))
        { Error = "Слишком большой запрос или документ для регулярного поиска."; return; }
        try
        {
            var watch = Stopwatch.StartNew();
            var at = 0;
            var comparison = matchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var pattern = regex ? new Regex(query,
                RegexOptions.CultureInvariant | (matchCase ? RegexOptions.None : RegexOptions.IgnoreCase),
                TimeSpan.FromMilliseconds(150)) : null;
            while (at <= source.Length)
            {
                Match? match = pattern?.Match(source, at);
                int start = pattern is not null ? (match!.Success ? match.Index : -1) :
                    source.IndexOf(query, at, comparison);
                if (start < 0) break;
                var length = match?.Length ?? query.Length;
                if (length == 0)
                {
                    Error = "Совпадения нулевой длины не поддерживаются.";
                    ClearMatches();
                    return;
                }
                if ((!wholeWord || (!WordAt(source, start - 1) && !WordAt(source, start + length))) &&
                    IsScalarBoundary(source, start) && IsScalarBoundary(source, start + length))
                {
                    if (_offsets.Count == MaximumMatches) { Truncated = true; break; }
                    _offsets.Add(start);
                    _lengths.Add(length);
                    _regexMatches.Add(match);
                    at = start + length;
                }
                else at = start + 1;
                if (regex && watch.ElapsedMilliseconds > 350)
                {
                    Error = "Поиск прерван: слишком сложное выражение.";
                    ClearMatches();
                    return;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        { Error = "Поиск прерван: превышено время регулярного выражения."; ClearMatches(); }
        catch (ArgumentException)
        { Error = "Некорректное регулярное выражение."; ClearMatches(); }
    }

    private void ClearMatches()
    {
        _offsets.Clear(); _lengths.Clear(); _regexMatches.Clear(); Truncated = false;
    }

    private static bool IsScalarBoundary(string text, int index) =>
        index <= 0 || index >= text.Length ||
        !(char.IsHighSurrogate(text[index - 1]) && char.IsLowSurrogate(text[index]));

    private static bool WordAt(string value, int index)
    {
        if (index < 0 || index >= value.Length) return false;
        if (char.IsLowSurrogate(value[index]) && index > 0 && char.IsHighSurrogate(value[index - 1])) index--;
        var category = CharUnicodeInfo.GetUnicodeCategory(value, index);
        return category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or
            UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or
            UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.NonSpacingMark or
            UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
    }

    public int Next(int currentPosition, bool forward, bool includeCurrent = false)
    {
        if (_offsets.Count == 0) return -1;
        var index = _offsets.BinarySearch(currentPosition);
        if (index >= 0) index += includeCurrent ? 0 : forward ? 1 : -1;
        else index = forward ? ~index : ~index - 1;
        return index < 0 ? _offsets[^1] : index >= _offsets.Count ? _offsets[0] : _offsets[index];
    }

    public int OrdinalAt(int position)
    {
        var index = _offsets.BinarySearch(position);
        return index < 0 ? 0 : index + 1;
    }

    public int LengthAt(int position)
    {
        var index = _offsets.BinarySearch(position);
        return index < 0 ? 0 : _lengths[index];
    }

    public bool TryReplacement(int position, int length, string replacement, out string text)
    {
        text = "";
        var index = _offsets.BinarySearch(position);
        if (Error is not null || index < 0 || _lengths[index] != length) return false;
        try
        {
            text = _regexMatches[index]?.Result(replacement) ?? replacement;
            return UnicodeElements.IsWellFormed(text) && text.Length <= MaximumOutput &&
                _source.Length - length <= MaximumOutput - text.Length;
        }
        catch (ArgumentException) { return false; }
    }

    public bool TryReplaceAll(string replacement, out string result)
    {
        result = _source;
        if (Error is not null || Truncated || _offsets.Count == 0) return false;
        var builder = new StringBuilder(Math.Min(_source.Length, MaximumOutput));
        var last = 0;
        for (var i = 0; i < _offsets.Count; i++)
        {
            var start = _offsets[i];
            if (!TryReplacement(start, _lengths[i], replacement, out var value) ||
                builder.Length + (long)(start - last) + value.Length > MaximumOutput)
                return false;
            builder.Append(_source, last, start - last);
            builder.Append(value);
            last = start + _lengths[i];
        }
        if (builder.Length + (long)(_source.Length - last) > MaximumOutput) return false;
        builder.Append(_source, last, _source.Length - last);
        result = builder.ToString();
        return true;
    }
}
