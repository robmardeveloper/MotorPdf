namespace MotorPdf.Core.Security;

/// <summary>
/// RC4, the stream cipher of the older PDF security handlers (keys from 40 to 128 bits).
/// .NET has no RC4: this is the textbook algorithm, which is all PDF needs. It is not used to protect anything,
/// only to read files that were written with it.
/// </summary>
internal static class Rc4
{
    /// <summary>Encrypts or decrypts (it is the same operation) <paramref name="data"/> into a new array.</summary>
    public static byte[] Apply(ReadOnlySpan<byte> key, ReadOnlySpan<byte> data)
    {
        var output = data.ToArray();
        ApplyInPlace(key, output);
        return output;
    }

    public static void ApplyInPlace(ReadOnlySpan<byte> key, Span<byte> data)
    {
        if (key.IsEmpty) return;
        Span<byte> s = stackalloc byte[256];
        for (int i = 0; i < 256; i++) s[i] = (byte)i;
        for (int i = 0, j = 0; i < 256; i++)
        {
            j = (j + s[i] + key[i % key.Length]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
        }
        for (int k = 0, i = 0, j = 0; k < data.Length; k++)
        {
            i = (i + 1) & 255;
            j = (j + s[i]) & 255;
            (s[i], s[j]) = (s[j], s[i]);
            data[k] ^= s[(s[i] + s[j]) & 255];
        }
    }
}
