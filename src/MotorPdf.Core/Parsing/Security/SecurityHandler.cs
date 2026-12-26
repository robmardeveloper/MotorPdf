using System.Runtime.CompilerServices;
using System.Text;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MotorPdf.Core.Security;

/// <summary>How a crypt filter encrypts. Locked: encrypted with a key that the file could not be opened with.</summary>
internal enum CryptMethod : byte { None, Rc4, AesV2, AesV3, Locked }

/// <summary>A crypt filter: how it encrypts and with which file key.</summary>
internal readonly record struct CryptFilter(CryptMethod Method, byte[] Key)
{
    public static CryptFilter Identity { get; } = new(CryptMethod.None, []);

    /// <summary>The filter of encrypted data whose key is not known.</summary>
    public static CryptFilter Locked { get; } = new(CryptMethod.Locked, []);
}

/// <summary>
/// Opens an encrypted file and decrypts the strings and streams of objects read from it. Two security handlers:
/// the standard one (ISO 32000-1, 7.6.3, and ISO 32000-2 for revision 6) opened with a password, RC4 from 40 to
/// 128 bits, AES-128 and AES-256, and the public-key one (7.6.5) opened with a certificate and its private key.
/// Objects inside object streams are not encrypted on their own (the object stream is), and neither are xref
/// streams nor the /Encrypt dictionary.
/// </summary>
internal sealed class SecurityHandler
{
    private static readonly byte[] Padding =
    [
        0x28, 0xBF, 0x4E, 0x5E, 0x4E, 0x75, 0x8A, 0x41, 0x64, 0x00, 0x4E, 0x56, 0xFF, 0xFA, 0x01, 0x08,
        0x2E, 0x2E, 0x00, 0xB6, 0xD0, 0x68, 0x3E, 0x80, 0x2F, 0x0C, 0xA9, 0xFE, 0x64, 0x53, 0x69, 0x7A,
    ];

    private const int MaxDepth = 256;

    private readonly IPdfResolver _resolver;
    private readonly CryptFilter _streams, _strings, _embeddedFiles;
    private readonly Dictionary<string, CryptFilter> _filters;
    private readonly bool _encryptMetadata;
    private readonly ConditionalWeakTable<PdfStream, object> _locked = new();

    private SecurityHandler(IPdfResolver resolver, CryptFilter streams, CryptFilter strings, CryptFilter embedded,
        Dictionary<string, CryptFilter> filters, bool encryptMetadata)
    {
        _resolver = resolver;
        _streams = streams;
        _strings = strings;
        _embeddedFiles = embedded;
        _filters = filters;
        _encryptMetadata = encryptMetadata;
    }

    /// <summary>
    /// Opens the handler named by /Filter. The standard handler tries the password first as the owner password and
    /// then as the user password, and always tries the empty password too (7.6.4). The public-key handler needs
    /// <paramref name="certificate"/> with its private key, or with <paramref name="privateKeyPkcs8"/>. Throws <see cref="PdfEncryptionException"/> if the file
    /// does not open.
    /// <para>
    /// If /StmF and /StrF are both Identity (versions 4 and 5), only embedded files can be encrypted (/EFF), so the
    /// document opens even without the key, whatever /AuthEvent says: the streams that need the key are locked and
    /// <see cref="IsLocked"/> tells them apart.
    /// </para>
    /// </summary>
    public static SecurityHandler Open(PdfDictionary encrypt, byte[] firstId, IPdfResolver r, string? password = null,
        X509Certificate2? certificate = null, byte[]? privateKeyPkcs8 = null)
    {
        var handler = encrypt.GetName(r, "Filter");
        if (handler is not ("Standard" or "Adobe.PubSec"))
            throw new PdfEncryptionException($"security handler /{handler ?? "?"} is not supported");

        int v = (int)(encrypt.GetInteger(r, "V") ?? 0);
        bool encryptMetadata = encrypt.GetBoolean(r, "EncryptMetadata", true);

        // Crypt filters: versions 4 and 5 name them in /CF. Versions 1 and 2 use RC4 for everything.
        var declared = new Dictionary<string, PdfDictionary>(StringComparer.Ordinal);
        if (v >= 4 && encrypt.GetDictionary(r, "CF") is { } cf)
            foreach (var (name, value) in cf.Entries)
                if (name.Value != "Identity" && r.Resolve(value) is PdfDictionary f) declared[name.Value] = f;
        static CryptMethod MethodOf(PdfDictionary f, IPdfResolver r) => f.GetName(r, "CFM") switch
        {
            "V2" => CryptMethod.Rc4,
            "AESV2" => CryptMethod.AesV2,
            "AESV3" => CryptMethod.AesV3,
            _ => CryptMethod.None,
        };
        string? streamFilter = v >= 4 ? encrypt.GetName(r, "StmF") : null;
        string? stringFilter = v >= 4 ? encrypt.GetName(r, "StrF") : null;
        string? embeddedFilter = v >= 4 ? encrypt.GetName(r, "EFF") ?? streamFilter : null;

        // A name that is not declared in /CF is read as Identity (see Pick below).
        bool Plain(string? name) => name is null || !declared.TryGetValue(name, out var f) || MethodOf(f, r) == CryptMethod.None;
        bool onlyEmbeddedFiles = v >= 4 && Plain(streamFilter) && Plain(stringFilter);

        var filters = new Dictionary<string, CryptFilter>(StringComparer.Ordinal) { ["Identity"] = CryptFilter.Identity };
        CryptFilter all; // the filter of versions 1 and 2
        try
        {
            all = OpenFilters();
        }
        catch (Exception e) when (onlyEmbeddedFiles && e is PdfEncryptionException or CryptographicException)
        {
            // Nothing but embedded files needs the key: open the document and lock what is encrypted.
            foreach (var (name, f) in declared)
                filters[name] = MethodOf(f, r) == CryptMethod.None ? CryptFilter.Identity : CryptFilter.Locked;
            all = CryptFilter.Identity;
        }

        CryptFilter Pick(string? name) =>
            v < 4 ? all : name is not null && filters.TryGetValue(name, out var f) ? f : CryptFilter.Identity;
        return new SecurityHandler(r, Pick(streamFilter), Pick(stringFilter), Pick(embeddedFilter), filters, encryptMetadata);

        CryptFilter OpenFilters()
        {
            if (handler == "Standard")
            {
                int revision = (int)(encrypt.GetInteger(r, "R") ?? 0);
                long? filterLength = declared.TryGetValue("StdCF", out var std) ? std.GetInteger(r, "Length") : null;
                var key = StandardKey(encrypt, r, revision, v, filterLength, firstId, encryptMetadata, password ?? "");
                foreach (var (name, f) in declared) filters[name] = new CryptFilter(MethodOf(f, r), key);
                return new CryptFilter(CryptMethod.Rc4, key);
            }
            else
            {
                if (certificate is null)
                    throw new PdfEncryptionException("the file is encrypted for certificates: open it with one and its private key");
                using var key = RecipientKey.Create(certificate, privateKeyPkcs8);
                if (v >= 4)
                {
                    foreach (var (name, f) in declared)
                    {
                        var method = MethodOf(f, r);
                        if (method == CryptMethod.None) { filters[name] = CryptFilter.Identity; continue; }
                        int bytes = method switch
                        {
                            CryptMethod.AesV2 => 16,
                            CryptMethod.AesV3 => 32,
                            _ => KeyBytes(f.GetInteger(r, "Length") ?? 128),
                        };
                        bool metadata = f.GetBoolean(r, "EncryptMetadata", encryptMetadata);
                        if (name == streamFilter) encryptMetadata = metadata;
                        var recipients = Recipients(f, r);
                        filters[name] = new CryptFilter(method, PublicKeySecurity.FileKey(recipients, key, method, bytes, metadata));
                    }
                    return CryptFilter.Identity;
                }
                int bytes1 = v == 1 ? 5 : KeyBytes(encrypt.GetInteger(r, "Length") ?? 40);
                return new CryptFilter(CryptMethod.Rc4,
                    PublicKeySecurity.FileKey(Recipients(encrypt, r), key, CryptMethod.Rc4, bytes1, encryptMetadata));
            }
        }
    }

    /// <summary>
    /// True for a stream returned by <see cref="Decrypt(PdfObject, int, int)"/> whose crypt filter needs the key the
    /// file was not opened with. Its bytes are still encrypted.
    /// </summary>
    public bool IsLocked(PdfStream stream) => _locked.TryGetValue(stream, out _);

    /// <summary>A key length in bits, from 40 to 128, as bytes. Some writers give the length in bytes.</summary>
    private static int KeyBytes(long bits)
    {
        if (bits is > 0 and <= 16) bits *= 8;
        return (int)Math.Clamp(bits, 40, 128) / 8;
    }

    /// <summary>/Recipients: an array of strings, each a CMS enveloped-data object, or a single string.</summary>
    private static List<byte[]> Recipients(PdfDictionary d, IPdfResolver r)
    {
        var list = new List<byte[]>();
        switch (r.Resolve(d.GetRaw("Recipients")))
        {
            case PdfArray a:
                foreach (var item in a.Items)
                    if (r.Resolve(item) is PdfString s) list.Add(s.Bytes.ToArray());
                break;
            case PdfString one:
                list.Add(one.Bytes.ToArray());
                break;
        }
        return list;
    }

    /// <summary>The file key of the standard handler, from the password or the empty one.</summary>
    private static byte[] StandardKey(PdfDictionary encrypt, IPdfResolver r, int revision, int v, long? filterLength,
        byte[] firstId, bool encryptMetadata, string password)
    {
        byte[] o = Bytes(encrypt, r, "O"), u = Bytes(encrypt, r, "U");
        if (revision >= 5)
        {
            return OpenAes256(encrypt, r, revision, o, u, Aes256Password(password))
                ?? (password.Length > 0 ? OpenAes256(encrypt, r, revision, o, u, []) : null)
                ?? throw NoPassword(password);
        }
        if (revision < 2) throw new PdfEncryptionException($"security handler revision {revision} is not supported");
        long bits = encrypt.GetInteger(r, "Length") ?? filterLength ?? (v >= 4 ? 128 : 40);
        if (filterLength is long fl && v >= 4) bits = fl;
        if (bits is > 0 and <= 16) bits *= 8; // some writers give the length in bytes
        int n = revision == 2 ? 5 : (int)Math.Clamp(bits, 40, 128) / 8;
        int p = (int)(encrypt.GetInteger(r, "P") ?? 0);

        byte[]? TryPassword(byte[] given)
        {
            // As the owner password: /O decrypted with it gives the padded user password (algorithm 7).
            var asOwner = FileKey(UserPasswordFromOwner(Pad(given), o, n, revision), o, p, firstId, n, revision, encryptMetadata);
            if (CheckUser(asOwner, u, firstId, revision)) return asOwner;
            // As the user password (algorithms 2, 4 and 5).
            var asUser = FileKey(Pad(given), o, p, firstId, n, revision, encryptMetadata);
            return CheckUser(asUser, u, firstId, revision) ? asUser : null;
        }
        return TryPassword(Rc4Password(password))
            ?? (password.Length > 0 ? TryPassword([]) : null)
            ?? throw NoPassword(password);
    }

    // ---------------------------------------------------------------- decrypting objects

    /// <summary>Decrypts the strings and streams inside an object read from the file as object <paramref name="number"/>.</summary>
    public PdfObject Decrypt(PdfObject obj, int number, int generation) => Decrypt(obj, number, generation, 0);

    private PdfObject Decrypt(PdfObject obj, int number, int generation, int depth)
    {
        if (depth > MaxDepth) return obj;
        switch (obj)
        {
            case PdfString s:
                return _strings.Method == CryptMethod.None ? s : new PdfString(DecryptBytes(_strings, s.Bytes.Span, number, generation));
            case PdfArray a:
            {
                var items = new PdfObject[a.Count];
                for (int i = 0; i < items.Length; i++) items[i] = Decrypt(a[i], number, generation, depth + 1);
                return new PdfArray(items);
            }
            case PdfDictionary d:
                return DecryptDictionary(d, number, generation, depth);
            case PdfStream st:
            {
                var dict = DecryptDictionary(st.Dictionary, number, generation, depth);
                var filter = StreamFilter(st.Dictionary);
                if (filter.Method == CryptMethod.None) return new PdfStream(dict, st.Encoded);
                if (filter.Method == CryptMethod.Locked)
                {
                    var locked = new PdfStream(dict, st.Encoded);
                    _locked.AddOrUpdate(locked, locked);
                    return locked;
                }
                return new PdfStream(dict, DecryptBytes(filter, st.Encoded.Span, number, generation));
            }
            default:
                return obj;
        }
    }

    private PdfDictionary DecryptDictionary(PdfDictionary d, int number, int generation, int depth)
    {
        var entries = new Dictionary<PdfName, PdfObject>(d.Entries.Count);
        foreach (var (k, value) in d.Entries) entries[k] = Decrypt(value, number, generation, depth + 1);
        return new PdfDictionary(entries);
    }

    private CryptFilter StreamFilter(PdfDictionary d)
    {
        var type = d.GetName(_resolver, "Type");
        if (type == "XRef") return CryptFilter.Identity;
        // A /Crypt filter first in the chain picks the crypt filter for this stream (7.6.5).
        if (FirstFilterIsCrypt(d, out var name)) return _filters.TryGetValue(name, out var m) ? m : _streams;
        if (type == "Metadata" && !_encryptMetadata) return CryptFilter.Identity;
        if (type == "EmbeddedFile") return _embeddedFiles;
        return _streams;
    }

    private bool FirstFilterIsCrypt(PdfDictionary d, out string name)
    {
        name = "Identity";
        var filter = _resolver.Resolve(d.GetRaw("Filter"));
        var first = filter is PdfArray a && a.Count > 0 ? _resolver.Resolve(a[0]) : filter;
        if (first is not PdfName { Value: "Crypt" }) return false;
        var parms = _resolver.Resolve(d.GetRaw("DecodeParms"));
        if (parms is PdfArray pa && pa.Count > 0) parms = _resolver.Resolve(pa[0]);
        if (parms is PdfDictionary p && p.GetName(_resolver, "Name") is { } n) name = n;
        return true;
    }

    private static byte[] DecryptBytes(CryptFilter filter, ReadOnlySpan<byte> data, int number, int generation)
    {
        switch (filter.Method)
        {
            case CryptMethod.Rc4:
                return Rc4.Apply(ObjectKey(filter.Key, number, generation, aes: false), data);
            case CryptMethod.AesV2:
                return AesDecrypt(ObjectKey(filter.Key, number, generation, aes: true), data);
            case CryptMethod.AesV3:
                return AesDecrypt(filter.Key, data);
            default:
                return data.ToArray();
        }
    }

    /// <summary>Algorithm 1: the file key plus the object number and generation, hashed (revisions 2 to 4).</summary>
    private static byte[] ObjectKey(byte[] key, int number, int generation, bool aes)
    {
        if (key.Length == 32) return key; // AES-256 has no per-object key
        Span<byte> input = stackalloc byte[key.Length + 9];
        key.CopyTo(input);
        int at = key.Length;
        input[at++] = (byte)number;
        input[at++] = (byte)(number >> 8);
        input[at++] = (byte)(number >> 16);
        input[at++] = (byte)generation;
        input[at++] = (byte)(generation >> 8);
        if (aes) { "sAlT"u8.CopyTo(input[at..]); at += 4; }
        var hash = MD5.HashData(input[..at]);
        return hash[..Math.Min(key.Length + 5, 16)];
    }

    /// <summary>
    /// AES-CBC with the IV in the first 16 bytes and PKCS#7 padding. Broken lengths and padding are tolerated.
    /// A new AES object each time, because pages may be read from several threads at once.
    /// </summary>
    private static byte[] AesDecrypt(byte[] key, ReadOnlySpan<byte> data)
    {
        if (data.Length < 32) return data.Length == 16 ? [] : data.ToArray(); // an IV alone is an empty string
        var iv = data[..16];
        var body = data[16..];
        body = body[..(body.Length - body.Length % 16)];
        using var aes = Aes.Create();
        aes.Key = key;
        var plain = aes.DecryptCbc(body, iv, PaddingMode.None);
        int pad = plain.Length > 0 ? plain[^1] : 0;
        if (pad is >= 1 and <= 16 && pad <= plain.Length)
        {
            bool valid = true;
            for (int i = plain.Length - pad; i < plain.Length; i++) valid &= plain[i] == pad;
            if (valid) return plain[..^pad];
        }
        return plain;
    }

    // ---------------------------------------------------------------- revisions 2 to 4

    /// <summary>Algorithm 2: the file key from a padded password.</summary>
    private static byte[] FileKey(byte[] paddedPassword, byte[] o, int p, byte[] firstId, int n, int revision, bool encryptMetadata)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(paddedPassword);
        md5.AppendData(Fit(o, 32));
        Span<byte> pBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(pBytes, p);
        md5.AppendData(pBytes);
        md5.AppendData(firstId);
        if (revision >= 4 && !encryptMetadata) md5.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);
        var hash = md5.GetHashAndReset();
        if (revision >= 3)
            for (int i = 0; i < 50; i++) hash = MD5.HashData(hash.AsSpan(0, n));
        return hash[..n];
    }

    /// <summary>Algorithms 4 and 5 run backwards: does this key produce /U?</summary>
    private static bool CheckUser(byte[] key, byte[] u, byte[] firstId, int revision)
    {
        if (revision == 2) return u.Length >= 32 && Rc4.Apply(key, Padding).AsSpan().SequenceEqual(u.AsSpan(0, 32));
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(Padding);
        md5.AppendData(firstId);
        var x = md5.GetHashAndReset();
        Rc4.ApplyInPlace(key, x);
        var k = new byte[key.Length];
        for (int i = 1; i <= 19; i++)
        {
            for (int j = 0; j < k.Length; j++) k[j] = (byte)(key[j] ^ i);
            Rc4.ApplyInPlace(k, x);
        }
        return u.Length >= 16 && x.AsSpan().SequenceEqual(u.AsSpan(0, 16));
    }

    /// <summary>Algorithm 7: /O decrypted with the padded owner password gives the padded user password.</summary>
    private static byte[] UserPasswordFromOwner(byte[] paddedOwner, byte[] o, int n, int revision)
    {
        var hash = MD5.HashData(paddedOwner);
        if (revision >= 3)
            for (int i = 0; i < 50; i++) hash = MD5.HashData(hash.AsSpan(0, n));
        var key = hash[..n];
        var x = Fit(o, 32).ToArray(); // a copy: RC4 below works in place and /O is used again
        if (revision == 2) return Rc4.Apply(key, x);
        var k = new byte[n];
        for (int i = 19; i >= 0; i--)
        {
            for (int j = 0; j < n; j++) k[j] = (byte)(key[j] ^ i);
            Rc4.ApplyInPlace(k, x);
        }
        return x;
    }

    private static byte[] Pad(byte[] password)
    {
        var padded = new byte[32];
        int n = Math.Min(password.Length, 32);
        password.AsSpan(0, n).CopyTo(padded);
        Padding.AsSpan(0, 32 - n).CopyTo(padded.AsSpan(n));
        return padded;
    }

    // ---------------------------------------------------------------- revisions 5 and 6 (AES-256)

    /// <summary>Algorithms 2.A, 11 and 12: tries the password as the owner one, then as the user one. Null if neither opens.</summary>
    private static byte[]? OpenAes256(PdfDictionary encrypt, IPdfResolver r, int revision, byte[] o, byte[] u, byte[] password)
    {
        if (o.Length < 48 || u.Length < 48) return null;
        var uData = u.AsSpan(0, 48).ToArray();

        if (Hash(revision, password, o.AsSpan(32, 8), uData).AsSpan().SequenceEqual(o.AsSpan(0, 32))
            && Bytes(encrypt, r, "OE") is { Length: >= 32 } oe)
            return UnwrapKey(Hash(revision, password, o.AsSpan(40, 8), uData), oe);

        if (Hash(revision, password, u.AsSpan(32, 8), []).AsSpan().SequenceEqual(u.AsSpan(0, 32))
            && Bytes(encrypt, r, "UE") is { Length: >= 32 } ue)
            return UnwrapKey(Hash(revision, password, u.AsSpan(40, 8), []), ue);

        return null;
    }

    private static byte[] UnwrapKey(byte[] intermediate, byte[] wrapped)
    {
        using var aes = Aes.Create();
        aes.Key = intermediate;
        return aes.DecryptCbc(wrapped.AsSpan(0, 32), new byte[16], PaddingMode.None);
    }

    /// <summary>The password hash: SHA-256 for revision 5, algorithm 2.B for revision 6.</summary>
    private static byte[] Hash(int revision, byte[] password, ReadOnlySpan<byte> salt, byte[] userData)
    {
        var input = new byte[password.Length + salt.Length + userData.Length];
        password.CopyTo(input, 0);
        salt.CopyTo(input.AsSpan(password.Length));
        userData.CopyTo(input, password.Length + salt.Length);
        var k = SHA256.HashData(input);
        if (revision < 6) return k;

        using var aes = Aes.Create();
        for (int round = 1; ; round++)
        {
            // K1 = (password + K + user data) 64 times.
            int unit = password.Length + k.Length + userData.Length;
            var k1 = new byte[unit * 64];
            for (int i = 0; i < 64; i++)
            {
                password.CopyTo(k1, i * unit);
                k.CopyTo(k1, i * unit + password.Length);
                userData.CopyTo(k1, i * unit + password.Length + k.Length);
            }
            aes.Key = k[..16];
            var e = aes.EncryptCbc(k1, k.AsSpan(16, 16), PaddingMode.None);
            int sum = 0;
            for (int i = 0; i < 16; i++) sum += e[i];
            k = (sum % 3) switch
            {
                0 => SHA256.HashData(e),
                1 => SHA384.HashData(e),
                _ => SHA512.HashData(e),
            };
            if (round >= 64 && e[^1] <= round - 32) break;
        }
        return k[..32];
    }

    // ---------------------------------------------------------------- passwords

    private static PdfEncryptionException NoPassword(string password) => new(password.Length == 0
        ? "the file needs a password (the empty password does not open it)"
        : "the password does not open the file");

    /// <summary>
    /// Revisions 2 to 4 take the password in PDFDocEncoding (7.6.4.3.2). It matches Latin-1 for letters and digits,
    /// which is what passwords use. Characters outside Latin-1 cannot be typed in that encoding and become '?'.
    /// </summary>
    private static byte[] Rc4Password(string password) => Encoding.Latin1.GetBytes(password);

    /// <summary>
    /// Revisions 5 and 6 take the password as UTF-8 cut to 127 bytes (7.6.4.3.3). The norm asks for SASLprep first,
    /// but with invariant globalisation .NET has no Unicode normalisation tables, so the password is used as given,
    /// as MuPDF does. Passwords typed in composed form, which is what keyboards produce, are not affected.
    /// </summary>
    private static byte[] Aes256Password(string password)
    {
        var bytes = Encoding.UTF8.GetBytes(password);
        return bytes.Length > 127 ? bytes[..127] : bytes;
    }

    // ---------------------------------------------------------------- helpers

    private static byte[] Bytes(PdfDictionary d, IPdfResolver r, string key) =>
        r.Resolve(d.GetRaw(key)) is PdfString s ? s.Bytes.ToArray() : [];

    private static byte[] Fit(byte[] data, int length)
    {
        if (data.Length == length) return data;
        var result = new byte[length];
        data.AsSpan(0, Math.Min(length, data.Length)).CopyTo(result);
        return result;
    }
}
