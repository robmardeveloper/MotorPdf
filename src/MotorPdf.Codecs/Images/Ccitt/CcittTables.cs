namespace MotorPdf.Codecs.Images.Ccitt;

/// <summary>
/// The run-length codes of ITU-T T.4 (tables 2 and 3) and the two-dimensional mode codes (table 4),
/// written as bit strings and turned into lookup tables indexed by the next 13 bits.
/// </summary>
internal static class CcittTables
{
    public const int LookupBits = 13;

    /// <summary>Run length and code length packed as (run &lt;&lt; 8) | length. Zero means no code starts with those bits.</summary>
    public static readonly int[] White = Build(WhiteCodes(), CommonMakeup());
    public static readonly int[] Black = Build(BlackCodes(), CommonMakeup());

    public enum Mode : byte { Invalid, Pass, Horizontal, V0, VR1, VR2, VR3, VL1, VL2, VL3, Extension }

    /// <summary>Two-dimensional mode codes, indexed by the next 7 bits: (mode &lt;&lt; 8) | length.</summary>
    public static readonly int[] Modes = BuildModes();

    internal static IEnumerable<(string Code, int Run)> WhiteCodes()
    {
        string[] terminating =
        [
            "00110101", "000111", "0111", "1000", "1011", "1100", "1110", "1111",
            "10011", "10100", "00111", "01000", "001000", "000011", "110100", "110101",
            "101010", "101011", "0100111", "0001100", "0001000", "0010111", "0000011", "0000100",
            "0101000", "0101011", "0010011", "0100100", "0011000", "00000010", "00000011", "00011010",
            "00011011", "00010010", "00010011", "00010100", "00010101", "00010110", "00010111", "00101000",
            "00101001", "00101010", "00101011", "00101100", "00101101", "00000100", "00000101", "00001010",
            "00001011", "01010010", "01010011", "01010100", "01010101", "00100100", "00100101", "01011000",
            "01011001", "01011010", "01011011", "01001010", "01001011", "00110010", "00110011", "00110100",
        ];
        string[] makeup =
        [
            "11011", "10010", "010111", "0110111", "00110110", "00110111", "01100100", "01100101",
            "01101000", "01100111", "011001100", "011001101", "011010010", "011010011", "011010100", "011010101",
            "011010110", "011010111", "011011000", "011011001", "011011010", "011011011", "010011000", "010011001",
            "010011010", "011000", "010011011",
        ];
        for (int i = 0; i < terminating.Length; i++) yield return (terminating[i], i);
        for (int i = 0; i < makeup.Length; i++) yield return (makeup[i], 64 * (i + 1));
    }

    internal static IEnumerable<(string Code, int Run)> BlackCodes()
    {
        string[] terminating =
        [
            "0000110111", "010", "11", "10", "011", "0011", "0010", "00011",
            "000101", "000100", "0000100", "0000101", "0000111", "00000100", "00000111", "000011000",
            "0000010111", "0000011000", "0000001000", "00001100111", "00001101000", "00001101100", "00000110111", "00000101000",
            "00000010111", "00000011000", "000011001010", "000011001011", "000011001100", "000011001101", "000001101000", "000001101001",
            "000001101010", "000001101011", "000011010010", "000011010011", "000011010100", "000011010101", "000011010110", "000011010111",
            "000001101100", "000001101101", "000011011010", "000011011011", "000001010100", "000001010101", "000001010110", "000001010111",
            "000001100100", "000001100101", "000001010010", "000001010011", "000000100100", "000000110111", "000000111000", "000000100111",
            "000000101000", "000001011000", "000001011001", "000000101011", "000000101100", "000001011010", "000001100110", "000001100111",
        ];
        string[] makeup =
        [
            "0000001111", "000011001000", "000011001001", "000001011011", "000000110011", "000000110100", "000000110101", "0000001101100",
            "0000001101101", "0000001001010", "0000001001011", "0000001001100", "0000001001101", "0000001110010", "0000001110011", "0000001110100",
            "0000001110101", "0000001110110", "0000001110111", "0000001010010", "0000001010011", "0000001010100", "0000001010101", "0000001011010",
            "0000001011011", "0000001100100", "0000001100101",
        ];
        for (int i = 0; i < terminating.Length; i++) yield return (terminating[i], i);
        for (int i = 0; i < makeup.Length; i++) yield return (makeup[i], 64 * (i + 1));
    }

    /// <summary>Extended make-up codes for runs from 1792 to 2560, the same for both colours.</summary>
    internal static IEnumerable<(string Code, int Run)> CommonMakeup()
    {
        string[] codes =
        [
            "00000001000", "00000001100", "00000001101", "000000010010", "000000010011", "000000010100", "000000010101",
            "000000010110", "000000010111", "000000011100", "000000011101", "000000011110", "000000011111",
        ];
        for (int i = 0; i < codes.Length; i++) yield return (codes[i], 1792 + 64 * i);
    }

    internal static IEnumerable<(string Code, Mode Mode)> ModeCodes() =>
    [
        ("0001", Mode.Pass), ("001", Mode.Horizontal), ("1", Mode.V0),
        ("011", Mode.VR1), ("000011", Mode.VR2), ("0000011", Mode.VR3),
        ("010", Mode.VL1), ("000010", Mode.VL2), ("0000010", Mode.VL3),
        ("0000001", Mode.Extension),
    ];

    private static int[] Build(params IEnumerable<(string Code, int Run)>[] groups)
    {
        var table = new int[1 << LookupBits];
        foreach (var group in groups)
            foreach (var (code, run) in group) Fill(table, LookupBits, code, (run << 8) | code.Length);
        return table;
    }

    private static int[] BuildModes()
    {
        var table = new int[1 << 7];
        foreach (var (code, mode) in ModeCodes()) Fill(table, 7, code, ((int)mode << 8) | code.Length);
        return table;
    }

    /// <summary>Writes the value into every slot whose first bits are the code.</summary>
    private static void Fill(int[] table, int bits, string code, int value)
    {
        int prefix = Convert.ToInt32(code, 2) << (bits - code.Length);
        int count = 1 << (bits - code.Length);
        for (int i = 0; i < count; i++) table[prefix + i] = value;
    }
}
