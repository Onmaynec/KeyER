using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace KeyER;

internal sealed record PlanSummary(long DurationMilliseconds, long InputActions,
    long DelayActions, long NavigationActions, int Seed, bool ExactResult, string Fingerprint);

/// <summary>Local plain-buffer simulation: no native input, persistence, or IDE calls.</summary>
internal sealed class PlanSimulator
{
    private readonly StringBuilder _buffer = new();
    private int _cursor;
    private int? _anchor;
    private long _duration, _inputs, _delays, _navigation;

    public static async Task<PlanSummary> PreviewAsync(TypingPlan plan, int seed,
        CancellationToken token = default)
    {
        var simulator = new PlanSimulator();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await plan.StreamAsync(seed, (action, ct) =>
        {
            ct.ThrowIfCancellationRequested();
            simulator.Accept(action);
            AppendHash(hash, action);
            return Task.CompletedTask;
        }, token);
        token.ThrowIfCancellationRequested();
        return new(simulator._duration, simulator._inputs, simulator._delays,
            simulator._navigation, seed,
            simulator._buffer.ToString() == plan.ExpectedText &&
                simulator._cursor == simulator._buffer.Length &&
                (simulator._anchor is null || simulator._anchor == simulator._cursor),
            Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static void AppendHash(IncrementalHash hash, PlanAction action)
    {
        Span<byte> data = stackalloc byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(data, (int)action.Kind);
        BinaryPrimitives.WriteInt32LittleEndian(data[4..], action.Character);
        BinaryPrimitives.WriteInt32LittleEndian(data[8..], (int)action.Key);
        BinaryPrimitives.WriteInt32LittleEndian(data[12..], (int)action.Modifier);
        BinaryPrimitives.WriteInt32LittleEndian(data[16..], action.Milliseconds);
        BinaryPrimitives.WriteInt32LittleEndian(data[20..], action.Completed);
        BinaryPrimitives.WriteInt32LittleEndian(data[24..], action.Total);
        var element = action.Element is null ? null : Encoding.UTF8.GetBytes(action.Element);
        BinaryPrimitives.WriteInt32LittleEndian(data[28..], element?.Length ?? 0);
        hash.AppendData(data);
        if (element is not null) hash.AppendData(element);
    }

    private void Accept(PlanAction action)
    {
        switch (action.Kind)
        {
            case PlanActionKind.Character:
                Insert(action.Character.ToString()); break;
            case PlanActionKind.Element:
                Insert(action.Element!); break;
            case PlanActionKind.Key:
                Key(action.Key, false); break;
            case PlanActionKind.Chord:
                if (action.Modifier != Keys.ShiftKey)
                    throw new InvalidOperationException("Unsupported plan modifier.");
                Key(action.Key, true); break;
            case PlanActionKind.Delay:
                _duration += action.Milliseconds;
                _delays++;
                return;
            case PlanActionKind.Checkpoint:
            case PlanActionKind.Progress: return;
            default: throw new InvalidOperationException("Unsupported plan action.");
        }
        _inputs++;
    }

    private bool RemoveSelection()
    {
        if (_anchor is null) return false;
        var start = Math.Min(_cursor, _anchor.Value);
        var length = Math.Abs(_cursor - _anchor.Value);
        _buffer.Remove(start, length);
        _cursor = start;
        _anchor = null;
        return length > 0;
    }

    private void Insert(string value)
    {
        RemoveSelection();
        _buffer.Insert(_cursor, value);
        _cursor += value.Length;
    }

    private void Key(Keys key, bool shift)
    {
        if (key == Keys.Enter) { Insert("\n"); return; }
        if (!shift && key == Keys.Tab) { Insert("\t"); return; }
        _navigation++;
        if (!shift && key is Keys.Back or Keys.Delete)
        {
            if (RemoveSelection()) return;
            if (key == Keys.Back && _cursor > 0) _buffer.Remove(--_cursor, 1);
            if (key == Keys.Delete && _cursor < _buffer.Length) _buffer.Remove(_cursor, 1);
            return;
        }
        if (shift) _anchor ??= _cursor;
        else _anchor = null;
        switch (key)
        {
            case Keys.Left: _cursor = Math.Max(0, _cursor - 1); break;
            case Keys.Right: _cursor = Math.Min(_buffer.Length, _cursor + 1); break;
            case Keys.Home:
                while (_cursor > 0 && _buffer[_cursor - 1] != '\n') _cursor--;
                break;
            case Keys.End:
                while (_cursor < _buffer.Length && _buffer[_cursor] != '\n') _cursor++;
                break;
            default: throw new InvalidOperationException("Unsupported plan key.");
        }
    }
}
