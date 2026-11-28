using System.Globalization;

namespace KeyER;

internal static class UnicodeElements
{
    public static bool IsWellFormed(string source)
    {
        for (var i = 0; i < source.Length; i++)
        {
            if (!char.IsSurrogate(source[i])) continue;
            if (!char.IsHighSurrogate(source[i]) || i + 1 >= source.Length ||
                !char.IsLowSurrogate(source[i + 1])) return false;
            i++;
        }
        return true;
    }

    // The map is allocated only for documents with compound text elements.
    // A zero marks the interior of an element and is never a navigation target.
    public static int[]? CompoundLengths(string source)
    {
        int[]? lengths = null;
        for (var i = 0; i < source.Length;)
        {
            var length = StringInfo.GetNextTextElementLength(source.AsSpan(i));
            if (length > 1)
            {
                if (lengths is null)
                {
                    lengths = new int[source.Length];
                    Array.Fill(lengths, 1);
                }
                lengths[i] = length;
                for (var k = 1; k < length; k++) lengths[i + k] = 0;
            }
            i += length;
        }
        return lengths;
    }

    public static int LengthAt(int[]? lengths, int index) => lengths is null ? 1 : lengths[index];
}
