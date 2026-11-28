namespace KeyER;

// Layout descriptions are data; adding rows or extra keys requires no motor
// algorithm changes. Only non-overlapping alphabets belong in the default map.
internal sealed record KeyboardLayout(int Id, string Name, string[] Rows,
    IReadOnlyDictionary<char, HumanMotorModel.KeySite> ExtraKeys);

internal static class KeyboardLayouts
{
    public static IReadOnlyList<KeyboardLayout> All { get; } =
    [
        new(1, "QWERTY", ["qwertyuiop", "asdfghjkl", "zxcvbnm"],
            new Dictionary<char, HumanMotorModel.KeySite>()),
        new(2, "ЙЦУКЕН", ["йцукенгшщзхъ", "фывапролджэ", "ячсмитьбю"],
            new Dictionary<char, HumanMotorModel.KeySite>
            {
                ['ё'] = new(-1.0, 0.0, 0, 0, 2)
            })
    ];
}
