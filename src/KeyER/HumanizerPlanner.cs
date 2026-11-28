namespace KeyER;

// Actions contain no HWND, device, clock, or side effects. A plan may be streamed
// to a real executor or a local simulator without buffering all its actions.
internal enum PlanActionKind { Character, Element, Key, Chord, Delay, Progress, Checkpoint }

internal readonly record struct PlanAction(PlanActionKind Kind, char Character = default,
    string? Element = null, Keys Key = Keys.None, Keys Modifier = Keys.None,
    int Milliseconds = 0, int Completed = 0, int Total = 0);

internal sealed class TypingPlan
{
    private readonly string _source;
    private readonly TypingMode _mode;
    private readonly TypingProfile _profile;
    private readonly string? _fileName;
    private readonly CodeAnalyzer.Language _language;

    public TypingPlan(string source, TypingMode mode, TypingProfile profile,
        string? fileName = null, string? selectedLanguage = null)
    {
        if (!UnicodeElements.IsWellFormed(source))
            throw new ArgumentException("Исходник содержит некорректный UTF-16.", nameof(source));
        _source = source.Replace("\r\n", "\n").Replace('\r', '\n');
        _mode = mode;
        _profile = profile.Clone();
        _profile.Validate();
        if (!_profile.EnableCorrections) _profile.TypoPercent = 0;
        if (!_profile.EnableReviews) { _profile.LookbackPercent = 0; _profile.CodeReviewPercent = 0; }
        if (!_profile.EnableContextPauses) _profile.LongPausePercent = 0;
        _fileName = fileName;
        _language = CodeAnalyzer.Language.Auto;
        if (!string.IsNullOrWhiteSpace(selectedLanguage) &&
            Enum.TryParse<CodeAnalyzer.Language>(selectedLanguage, true, out var language))
            _language = language;
    }

    public string ExpectedText => _mode == TypingMode.Text && _profile.TextTab == TextTabMode.Spaces
        ? _source.Replace("\t", new string(' ', _profile.TabSpaces)) : _source;

    public Task StreamAsync(int seed, Func<PlanAction, CancellationToken, Task> sink,
        CancellationToken token = default) => StreamAsync(new Random(seed), sink, token);

    internal Task StreamAsync(Random random, Func<PlanAction, CancellationToken, Task> sink,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return new HumanizerPlanner(random, sink).BuildAsync(
            _source, _mode, _profile.Clone(), _fileName, _language, token);
    }
}

internal sealed partial class HumanizerPlanner
{
    private readonly Random _random;
    private readonly Func<PlanAction, CancellationToken, Task> _sink;

    public HumanizerPlanner(Random random, Func<PlanAction, CancellationToken, Task> sink)
    {
        _random = random;
        _sink = sink;
    }

    public Task BuildAsync(string source, TypingMode mode, TypingProfile profile,
        string? fileName, CodeAnalyzer.Language language, CancellationToken token) =>
        mode == TypingMode.Text ? RunHumanTextAsync(source, profile, token) :
            RunCodeAsync(source, profile, fileName, language, token);

    private Task EmitAsync(PlanAction action, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return _sink(action, token);
    }

    private Task CharacterAsync(char c, CancellationToken token) =>
        c == '\t' ? KeyAsync(Keys.Tab, token) :
            EmitAsync(new(PlanActionKind.Character, Character: c), token);
    private Task ElementAsync(string element, CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Element, Element: element), token);
    private Task KeyAsync(Keys key, CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Key, Key: key), token);
    private Task ChordAsync(Keys modifier, Keys key, CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Chord, Key: key, Modifier: modifier), token);
    private Task PauseAsync(int milliseconds, CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Delay, Milliseconds: milliseconds), token);
    private Task CheckpointAsync(CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Checkpoint), token);
    private Task ReportProgressAsync(int completed, int total, CancellationToken token) =>
        EmitAsync(new(PlanActionKind.Progress, Completed: completed, Total: total), token);

    private async Task<int> MistypeAndCorrectAsync(string line, int index, int done,
        TypingProfile profile, TypingMode mode, Random random, bool burst,
        CancellationToken token, HumanMotorModel motor)
    {
        // All error types stay inside one uninterrupted word.
        var kind = motor.NextErrorKind(); // 0 replace, 1 omit, 2 double, 3 transpose
        if (kind == 3 && (index + 1 >= line.Length || !CanMistype(line[index + 1])))
            kind = 0;

        var consumed = kind == 3 ? 2 : 1;
        var maxLag = Math.Min(profile.CorrectionLagCharacters, line.Length - index - consumed);
        var available = 0;
        while (available < maxLag && CanMistype(line[index + consumed + available]))
            available++;
        var lag = available > 0 && random.Next(100) < profile.LateCorrectionPercent
            ? random.Next(1, available + 1) : 0;

        switch (kind)
        {
            case 0:
                await CharacterAsync(WrongLetter(line[index], random), token);
                break;
            case 1:
                break; // omitted original character
            case 2:
                await CharacterAsync(line[index], token);
                await DelayAsync(line[index], done, profile, mode, random, burst, token, motor);
                await CharacterAsync(line[index], token);
                break;
            case 3:
                await CharacterAsync(line[index + 1], token);
                await DelayAsync(line[index + 1], done, profile, mode, random, burst, token, motor);
                await CharacterAsync(line[index], token);
                break;
        }

        await DelayAsync(line[index], done, profile, mode, random, burst, token, motor);

        for (var j = 0; j < lag; j++)
        {
            var c = line[index + consumed + j];
            await CharacterAsync(c, token);
            await DelayAsync(c, done + consumed + j, profile, mode, random, burst, token, motor);
        }

        // Move from end of typed lag to the damaged segment, repair, and return.
        for (var j = 0; j < lag; j++)
        {
            await KeyAsync(Keys.Left, token);
            await PauseAsync(random.Next(35, 100), token);
        }

        switch (kind)
        {
            case 0:
                await KeyAsync(Keys.Back, token);
                await CharacterAsync(line[index], token);
                break;
            case 1:
                await CharacterAsync(line[index], token);
                break;
            case 2:
                await KeyAsync(Keys.Back, token);
                break;
            case 3:
                await KeyAsync(Keys.Back, token);
                await KeyAsync(Keys.Back, token);
                await CharacterAsync(line[index], token);
                await CharacterAsync(line[index + 1], token);
                break;
        }

        await PauseAsync(random.Next(60, 160), token);
        for (var j = 0; j < lag; j++)
        {
            await KeyAsync(Keys.Right, token);
            await PauseAsync(random.Next(35, 100), token);
        }

        return consumed + lag;
    }

    private static bool CanMistype(char c) =>
        c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= 'а' and <= 'я' or >= 'А' and <= 'Я';

    private static char WrongLetter(char source, Random random) =>
        HumanMotorModel.NearbyLetter(source, random);

    private async Task DelayAsync(char c, int index, TypingProfile profile,
        TypingMode mode, Random random, bool burst, CancellationToken token,
        HumanMotorModel motor)
    {
        // Corrections are short, deliberate bursts with the same session
        // motor characteristics as ordinary source characters.
        var delay = motor.NextDelay(c, '\0', wordLength: 0,
            contextFactor: burst ? 0.82 : 1.12);
        await PauseAsync(delay, token);

        if (random.NextDouble() * 100 < (double)profile.LongPausePercent)
        {
            var ms = random.Next(profile.PauseMinMilliseconds,
                profile.PauseMaxMilliseconds + 1);
            if (ms > 0)
            {
                await PauseAsync(ms, token);
                motor.OnRest(ms);
            }
        }
    }

}
