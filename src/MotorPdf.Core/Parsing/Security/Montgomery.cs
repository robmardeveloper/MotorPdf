using System.Numerics;

namespace MotorPdf.Core.Security;

/// <summary>
/// The X25519 and X448 functions of RFC 7748: the u-coordinate of a scalar times a point on Curve25519 or Curve448,
/// with the Montgomery ladder of section 5. .NET has neither, so they are written here for the key agreement of the
/// public-key handler. Only used to decrypt with the user's own key. The ladder does the same steps for every key and
/// swaps without branches, but BigInteger arithmetic does not take constant time, so this is not hardened against
/// timing attacks.
/// </summary>
internal static class Montgomery
{
    public const int X25519Bytes = 32;
    public const int X448Bytes = 56;

    private static readonly BigInteger P25519 = (BigInteger.One << 255) - 19;
    private static readonly BigInteger P448 = (BigInteger.One << 448) - (BigInteger.One << 224) - 1;

    /// <summary>X25519(k, u): 32-byte scalar and u-coordinate, little-endian, as in RFC 7748, 5.</summary>
    public static byte[] X25519(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> u)
    {
        if (scalar.Length != X25519Bytes || u.Length != X25519Bytes) throw new ArgumentException("X25519 takes 32 bytes");
        Span<byte> k = stackalloc byte[X25519Bytes];
        scalar.CopyTo(k);
        k[0] &= 248;
        k[31] &= 127;
        k[31] |= 64;
        Span<byte> point = stackalloc byte[X25519Bytes];
        u.CopyTo(point);
        point[31] &= 127; // the unused top bit of the u-coordinate is ignored
        try { return Ladder(k, point, 255, P25519, 121665, X25519Bytes); }
        finally { k.Clear(); }
    }

    /// <summary>X448(k, u): 56-byte scalar and u-coordinate, little-endian, as in RFC 7748, 5.</summary>
    public static byte[] X448(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> u)
    {
        if (scalar.Length != X448Bytes || u.Length != X448Bytes) throw new ArgumentException("X448 takes 56 bytes");
        Span<byte> k = stackalloc byte[X448Bytes];
        scalar.CopyTo(k);
        k[0] &= 252;
        k[55] |= 128;
        try { return Ladder(k, u, 448, P448, 39081, X448Bytes); }
        finally { k.Clear(); }
    }

    /// <summary>The public key of a private key: the scalar times the base point, u = 9 or u = 5.</summary>
    public static byte[] PublicKey(ReadOnlySpan<byte> privateKey)
    {
        Span<byte> basePoint = stackalloc byte[privateKey.Length];
        basePoint.Clear();
        basePoint[0] = privateKey.Length == X25519Bytes ? (byte)9 : (byte)5;
        return privateKey.Length == X25519Bytes ? X25519(privateKey, basePoint) : X448(privateKey, basePoint);
    }

    private static byte[] Ladder(ReadOnlySpan<byte> scalar, ReadOnlySpan<byte> u, int bits, BigInteger p, int a24, int size)
    {
        var k = new BigInteger(scalar, isUnsigned: true, isBigEndian: false);
        // Non-canonical u-coordinates (p or more) are taken modulo p.
        var x1 = new BigInteger(u, isUnsigned: true, isBigEndian: false) % p;
        BigInteger x2 = 1, z2 = 0, x3 = x1, z3 = 1;
        int swap = 0;
        for (int t = bits - 1; t >= 0; t--)
        {
            int kt = (int)((k >> t) & 1);
            swap ^= kt;
            Swap(swap, ref x2, ref x3);
            Swap(swap, ref z2, ref z3);
            swap = kt;

            var a = (x2 + z2) % p;
            var aa = a * a % p;
            var b = (x2 - z2 + p) % p;
            var bb = b * b % p;
            var e = (aa - bb + p) % p;
            var c = (x3 + z3) % p;
            var d = (x3 - z3 + p) % p;
            var da = d * a % p;
            var cb = c * b % p;
            var sum = (da + cb) % p;
            var difference = (da - cb + p) % p;
            x3 = sum * sum % p;
            z3 = x1 * (difference * difference % p) % p;
            x2 = aa * bb % p;
            z2 = e * ((aa + a24 * e) % p) % p;
        }
        Swap(swap, ref x2, ref x3);
        Swap(swap, ref z2, ref z3);

        var result = x2 * BigInteger.ModPow(z2, p - 2, p) % p;
        var bytes = new byte[size];
        result.TryWriteBytes(bytes, out _, isUnsigned: true, isBigEndian: false);
        return bytes;
    }

    /// <summary>cswap of RFC 7748: exchanges the two values when swap is 1, without a branch on it.</summary>
    private static void Swap(int swap, ref BigInteger first, ref BigInteger second)
    {
        var dummy = -swap & (first ^ second); // -1 is all ones in BigInteger's two's complement
        first ^= dummy;
        second ^= dummy;
    }
}
