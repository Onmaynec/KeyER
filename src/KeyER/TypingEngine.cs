namespace KeyER;

public enum TypingOutcome { Idle, Running, Completed, Cancelled, FocusLost, Failed, Interrupted }

public sealed class TargetWindowChangedException : Exception
{
    public TargetWindowChangedException()
        : base("Активное окно изменилось или потерян фокус поля ввода. Набор остановлен, чтобы не вводить текст не туда.") { }
}

public sealed class UnexpectedModifierException : Exception
{
    public UnexpectedModifierException()
        : base("Во время набора зажаты Ctrl, Alt, Shift или Win. Ввод остановлен, чтобы избежать случайных команд.") { }
}

internal interface ITypingDevice
{
    bool IsTargetActive(IntPtr target);
    bool AreModifiersHeld { get; }
    void TypeUnicode(char character);
    void TypeUnicodeElement(string element);
    void PressKey(Keys key);
    void PressChord(Keys modifier, Keys key);
}

internal sealed class WindowsTypingDevice : ITypingDevice
{
    private Native.TargetSnapshot? _boundTarget;

    internal bool BindTarget(IntPtr target, Native.TargetSnapshot? expected)
    {
        var snapshot = Native.CaptureTarget(target);
        if (snapshot is null || (expected is not null && snapshot != expected)) return false;
        _boundTarget = snapshot;
        return true;
    }

    internal void UnbindTarget() => _boundTarget = null;

    public bool IsTargetActive(IntPtr target) =>
        _boundTarget is { } bound ? bound.Window == target && Native.MatchesTarget(bound)
                                  : Native.CaptureTarget(target) is not null;

    public bool AreModifiersHeld =>
        Native.IsPressed(Keys.ControlKey) || Native.IsPressed(Keys.Menu) ||
        Native.IsPressed(Keys.ShiftKey) || Native.IsPressed(Keys.LWin) ||
        Native.IsPressed(Keys.RWin);

    public void TypeUnicode(char character) => Native.TypeUnicode(character);
    public void TypeUnicodeElement(string element) => Native.TypeUnicodeElement(element);
    public void PressKey(Keys key) => Native.PressKey(key);
    public void PressChord(Keys modifier, Keys key) => Native.PressChord(modifier, key);
}

/// <summary>
/// Keyboard input simulation. The target is revalidated before every key event.
/// An injectable device enables deterministic regression tests without emitting real input.
/// </summary>
public sealed partial class TypingEngine
{
    private readonly object _gate = new();
    private readonly ITypingDevice _device;
    private readonly Func<int, CancellationToken, Task> _wait;
    private readonly Func<Random> _randomFactory;
    private CancellationTokenSource? _cts;
    private bool _paused;
    private bool _modifiersReleased;
    private volatile TypingOutcome _outcome = TypingOutcome.Idle;
    private int _processedCharacters;
    private int _totalCharacters;
    public string LastStatus { get; private set; } = "";

    public event Action<int, int>? ProgressChanged;
    public event Action<string>? StatusChanged;

    public TypingEngine()
        : this(new WindowsTypingDevice(), Task.Delay, () => new Random()) { }

    internal TypingEngine(ITypingDevice device, Func<int, CancellationToken, Task> wait,
        Func<Random> randomFactory)
    {
        _device = device;
        _wait = wait;
        _randomFactory = randomFactory;
    }

    public bool IsRunning { get { lock (_gate) return _cts is not null; } }
    public bool IsPaused { get { lock (_gate) return _paused; } }
    public TypingOutcome LastOutcome => _outcome;
    public int LastProcessedCharacters => Volatile.Read(ref _processedCharacters);
    public int LastTotalCharacters => Volatile.Read(ref _totalCharacters);

    private void ReportProgress(int completed, int total)
    {
        Volatile.Write(ref _processedCharacters, Math.Clamp(completed, 0, Math.Max(0, total)));
        Volatile.Write(ref _totalCharacters, Math.Max(0, total));
        ProgressChanged?.Invoke(completed, total);
    }

    public Task StartAsync(string content, TypingMode mode, TypingProfile sourceProfile,
        IntPtr target, string? sourceFileName = null, string? selectedLanguage = null,
        CancellationToken cancellationToken = default) =>
        StartCoreAsync(content, mode, sourceProfile, target, sourceFileName, selectedLanguage, cancellationToken, null);

    internal Task StartBoundAsync(string content, TypingMode mode, TypingProfile sourceProfile,
        Native.TargetSnapshot target, string? sourceFileName, string? selectedLanguage,
        CancellationToken cancellationToken) =>
        StartCoreAsync(content, mode, sourceProfile, target.Window, sourceFileName, selectedLanguage,
            cancellationToken, target);

    private void PublishStatus(string message)
    {
        LastStatus = message;
        StatusChanged?.Invoke(message);
    }

    private async Task StartCoreAsync(string content, TypingMode mode, TypingProfile sourceProfile,
        IntPtr target, string? sourceFileName, string? selectedLanguage,
        CancellationToken cancellationToken, Native.TargetSnapshot? expectedTarget)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!UnicodeElements.IsWellFormed(content))
            throw new ArgumentException("Исходник содержит неполную последовательность UTF-16.");
        if (string.IsNullOrEmpty(content)) throw new ArgumentException("Нет текста для ввода.");

        var profile = sourceProfile.Clone();
        profile.Validate();

        CancellationTokenSource local;
        lock (_gate)
        {
            if (_cts is not null) throw new InvalidOperationException("Набор уже запущен.");
            if (!_device.IsTargetActive(target))
                throw new InvalidOperationException("Выберите активное окно другого приложения и установите курсор.");
            cancellationToken.ThrowIfCancellationRequested();
            local = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _cts = local;
            _paused = false;
            _modifiersReleased = false;
            _outcome = TypingOutcome.Running;
            Volatile.Write(ref _processedCharacters, 0);
            Volatile.Write(ref _totalCharacters, content.Replace("\r\n", "\n").Replace('\r', '\n').Length);
        }

        try
        {
            if (_device is WindowsTypingDevice windowsDevice &&
                !windowsDevice.BindTarget(target, expectedTarget))
                throw new TargetWindowChangedException();
            PublishStatus("Набор текста...");
            await Task.Run(() => RunAsync(content, mode, profile, target, sourceFileName,
                selectedLanguage, local.Token));
            local.Token.ThrowIfCancellationRequested();
            _outcome = TypingOutcome.Completed;
            PublishStatus("Готово. Ввод завершён.");
        }
        catch (OperationCanceledException)
        {
            _outcome = TypingOutcome.Cancelled;
            PublishStatus("Остановлено пользователем.");
        }
        catch (TargetWindowChangedException ex)
        {
            _outcome = TypingOutcome.FocusLost;
            PublishStatus(ex.Message);
        }
        catch (UnexpectedModifierException ex)
        {
            _outcome = TypingOutcome.Interrupted;
            PublishStatus(ex.Message);
        }
        catch (Exception ex)
        {
            _outcome = TypingOutcome.Failed;
            DiagnosticLog.Error("typing", ex);
            PublishStatus("Ошибка ввода: " + ex.Message);
        }
        finally
        {
            if (_device is WindowsTypingDevice windowsDevice) windowsDevice.UnbindTarget();
            lock (_gate)
            {
                if (ReferenceEquals(_cts, local))
                {
                    _cts = null;
                    _paused = false;
                    _modifiersReleased = false;
                }
            }
            local.Dispose();
        }
    }

    public void TogglePause()
    {
        string? status = null;
        lock (_gate)
        {
            if (_cts is null || _cts.IsCancellationRequested) return;
            _paused = !_paused;
            status = _paused ? "Пауза. Для продолжения вернитесь в целевое окно." : "Продолжение...";
        }
        PublishStatus(status);
    }

    public void Stop()
    {
        lock (_gate) _cts?.Cancel();
    }

    private async Task RunAsync(string source, TypingMode mode, TypingProfile profile,
        IntPtr target, string? fileName, string? selectedLanguage, CancellationToken token)
    {
        var random = profile.UseFixedSeed ? new Random(profile.FixedSeed) : _randomFactory();
        var plan = new TypingPlan(source, mode, profile, fileName, selectedLanguage);
        await WaitForHotkeyReleaseAsync(target, token);
        await plan.StreamAsync(random, (action, ct) => ExecuteActionAsync(action, target, ct), token);
    }

    // Only this executor has access to the bound target and the physical device.
    private Task ExecuteActionAsync(PlanAction action, IntPtr target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        switch (action.Kind)
        {
            case PlanActionKind.Character: return CharacterAsync(action.Character, target, token);
            case PlanActionKind.Element: return ElementAsync(action.Element!, target, token);
            case PlanActionKind.Key: return KeyAsync(action.Key, target, token);
            case PlanActionKind.Chord: return ChordAsync(action.Modifier, action.Key, target, token);
            case PlanActionKind.Delay: return _wait(action.Milliseconds, token);
            case PlanActionKind.Checkpoint: return EnsureActiveAsync(target, token);
            case PlanActionKind.Progress:
                ReportProgress(action.Completed, action.Total);
                return Task.CompletedTask;
            default: throw new InvalidOperationException("Unknown plan action.");
        }
    }

    private Task CharacterAsync(char character, IntPtr target, CancellationToken token) =>
        SendCheckedAsync(target, token, () =>
        {
            if (character == '\t') _device.PressKey(Keys.Tab);
            else _device.TypeUnicode(character);
        });

    private Task ElementAsync(string element, IntPtr target, CancellationToken token) =>
        SendCheckedAsync(target, token, () => _device.TypeUnicodeElement(element));

    private Task KeyAsync(Keys key, IntPtr target, CancellationToken token) =>
        SendCheckedAsync(target, token, () => _device.PressKey(key));

    private Task ChordAsync(Keys modifier, Keys key, IntPtr target, CancellationToken token) =>
        SendCheckedAsync(target, token, () => _device.PressChord(modifier, key));

    private async Task SendCheckedAsync(IntPtr target, CancellationToken token, Action send)
    {
        while (true)
        {
            await EnsureActiveAsync(target, token);
            lock (_gate)
            {
                token.ThrowIfCancellationRequested();
                if (_paused) continue;
                if (!_device.IsTargetActive(target)) throw new TargetWindowChangedException();
                if (_modifiersReleased && _device.AreModifiersHeld) throw new UnexpectedModifierException();
                send();
                return;
            }
        }
    }

    private async Task EnsureActiveAsync(IntPtr target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        while (true)
        {
            bool paused;
            lock (_gate) paused = _paused;
            if (!paused) break;
            await Task.Delay(50, token);
        }
        token.ThrowIfCancellationRequested();
        if (!_device.IsTargetActive(target)) throw new TargetWindowChangedException();
        if (_modifiersReleased && _device.AreModifiersHeld)
            throw new UnexpectedModifierException();
    }

    private async Task WaitForHotkeyReleaseAsync(IntPtr target, CancellationToken token)
    {
        var start = Environment.TickCount64;
        while (_device.AreModifiersHeld)
        {
            await EnsureActiveAsync(target, token);
            if (Environment.TickCount64 - start > 4000)
                throw new InvalidOperationException(
                    "Отпустите Ctrl, Alt, Shift и Win перед началом ввода.");
            await Task.Delay(20, token);
        }
        // The initial start hotkey has now been released. Later physical
        // modifiers could transform navigation/repair into unintended shortcuts.
        _modifiersReleased = true;
    }


}
