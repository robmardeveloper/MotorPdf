using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MotorPdf.Core.Security;

/// <summary>
/// The file key of the public-key security handler (ISO 32000-2, 7.6.5). Each string in /Recipients is a CMS
/// enveloped-data object (RFC 5652) that holds a 20-byte seed and 4 bytes of permissions, encrypted for one or more
/// certificates. The seed is opened with the private key of the certificate given, and the file key is the hash of
/// the seed, all the /Recipients strings and, when metadata is left plain, four 0xFF bytes.
/// Two kinds of recipient are supported: an RSA key, with key transport (PKCS#1 v1.5 or OAEP), and an elliptic curve
/// key on a prime curve such as P-256, P-384 or P-521, or an X25519 or X448 key, with ephemeral-static key agreement,
/// the X9.63 key derivation and AES key wrap (RFC 5753 and RFC 8418). .NET has no X25519 nor X448: they are in
/// <see cref="Montgomery"/>, and their private key comes apart in PKCS#8 (see <see cref="RecipientKey"/>).
/// The writer's key may be a point in compressed form, or a static key in a certificate the envelope carries.
/// </summary>
internal static class PublicKeySecurity
{
    private const string EnvelopedData = "1.2.840.113549.1.7.3";
    private static readonly Asn1Tag KeyAgree = new(TagClass.ContextSpecific, 1, isConstructed: true);
    private static readonly Asn1Tag Context0 = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag Context1 = new(TagClass.ContextSpecific, 1, isConstructed: true);

    /// <summary>Why no recipient opened the file, when it is something the message should name.</summary>
    private enum Trouble { None, Unsupported, NoOriginatorCertificate }

    public static byte[] FileKey(IReadOnlyList<byte[]> recipients, RecipientKey key, CryptMethod method,
        int keyBytes, bool encryptMetadata)
    {
        byte[]? content = null;
        var trouble = Trouble.None;
        foreach (var recipient in recipients)
        {
            content = Open(recipient, key, ref trouble);
            if (content is not null) break;
        }
        if (content is not { Length: >= 20 })
        {
            throw new PdfEncryptionException(
                trouble == Trouble.Unsupported && !HasSupportedKey(key)
                    ? "the file is encrypted for certificates that use a key agreement that is not supported"
                : trouble == Trouble.NoOriginatorCertificate
                    ? "the certificate does not open the file: the writer used a static key whose certificate is not in the file"
                : key.IsMontgomery && key.MontgomeryKey is null
                    ? "the certificate does not open the file: .NET cannot keep an X25519 or X448 private key in a "
                        + "certificate, give it with PdfOpenOptions.PrivateKeyPem or PrivateKeyPkcs8"
                : "the certificate does not open the file: it is not one of the recipients, or its private key is missing");
        }

        // Algorithm of 7.6.5.3: SHA-1, or SHA-256 when the crypt filter is AESV3.
        using var hash = IncrementalHash.CreateHash(method == CryptMethod.AesV3 ? HashAlgorithmName.SHA256 : HashAlgorithmName.SHA1);
        hash.AppendData(content.AsSpan(0, 20));
        CryptographicOperations.ZeroMemory(content);
        foreach (var recipient in recipients) hash.AppendData(recipient);
        if (!encryptMetadata) hash.AppendData([0xFF, 0xFF, 0xFF, 0xFF]);
        var digest = hash.GetHashAndReset();
        try { return digest[..Math.Min(keyBytes, digest.Length)]; }
        finally { CryptographicOperations.ZeroMemory(digest); }
    }

    /// <summary>
    /// The content of one enveloped-data object, or null if the certificate is not among its recipients, its private
    /// key is missing or does not decrypt, or the object is damaged.
    /// </summary>
    private static byte[]? Open(byte[] der, RecipientKey key, ref Trouble trouble)
    {
        try
        {
            // ContentInfo { contentType, [0] EXPLICIT EnvelopedData }. BER, because some writers use indefinite lengths.
            var contentInfo = new AsnReader(der, AsnEncodingRules.BER).ReadSequence();
            if (contentInfo.ReadObjectIdentifier() != EnvelopedData) return null;
            var envelope = contentInfo.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)).ReadSequence();
            envelope.ReadInteger(); // version
            var certificates = new List<ReadOnlyMemory<byte>>();
            if (envelope.PeekTag().HasSameClassAndValue(Context0))
            {
                // originatorInfo [0] IMPLICIT { certs [0] IMPLICIT CertificateSet OPTIONAL, crls [1] OPTIONAL }: the
                // certificate of a writer with a static key is here.
                var originatorInfo = envelope.ReadSequence(Context0);
                if (originatorInfo.HasData && originatorInfo.PeekTag().HasSameClassAndValue(Context0))
                {
                    var set = originatorInfo.ReadSetOf(skipSortOrderValidation: true, expectedTag: Context0);
                    while (set.HasData)
                    {
                        bool isCertificate = set.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence); // not an attribute certificate
                        var value = set.ReadEncodedValue();
                        if (isCertificate) certificates.Add(value);
                    }
                }
            }

            byte[]? contentKey = null;
            var recipientInfos = envelope.ReadSetOf(skipSortOrderValidation: true);
            while (recipientInfos.HasData)
            {
                var tag = recipientInfos.PeekTag();
                // Read every recipient, even after the key is found, or the loop would not move on.
                if (tag.HasSameClassAndValue(Asn1Tag.Sequence))
                {
                    var info = recipientInfos.ReadSequence();
                    if (contentKey is null) contentKey = KeyTransport(info, key);
                }
                else if (tag.HasSameClassAndValue(KeyAgree))
                {
                    var info = recipientInfos.ReadSequence(KeyAgree);
                    if (contentKey is null) contentKey = KeyAgreement(info, key, certificates, ref trouble);
                }
                else recipientInfos.ReadEncodedValue(); // [2] KEK, [3] password, [4] other: not for certificates
            }

            // EncryptedContentInfo { contentType, contentEncryptionAlgorithm, [0] IMPLICIT encryptedContent }
            var encrypted = envelope.ReadSequence();
            encrypted.ReadObjectIdentifier();
            var algorithm = encrypted.ReadSequence();
            string oid = algorithm.ReadObjectIdentifier();
            ReadOnlyMemory<byte>? parameters = algorithm.HasData ? algorithm.ReadEncodedValue() : null;
            if (!encrypted.HasData) return null;
            byte[] data = encrypted.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0));
            if (contentKey is null) return null;
            try { return DecryptContent(oid, parameters, contentKey, data); }
            finally { CryptographicOperations.ZeroMemory(contentKey); }
        }
        catch (AsnContentException) { return null; }
        catch (CryptographicException) { return null; }
        // A damaged writer's point off the curve: Windows says the curve is "not valid for this platform".
        catch (PlatformNotSupportedException) { return null; }
    }

    /// <summary>KeyTransRecipientInfo: the content key, if this recipient is the certificate and its key decrypts it.</summary>
    private static byte[]? KeyTransport(AsnReader info, RecipientKey key)
    {
        var certificate = key.Certificate;
        info.ReadInteger(); // version
        // RecipientIdentifier: IssuerAndSerialNumber or [0] SubjectKeyIdentifier
        bool isThisCertificate = info.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence)
            ? IsIssuerAndSerial(info.ReadSequence(), certificate)
            : HasKeyIdentifier(certificate, info.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
        var algorithm = info.ReadSequence();
        string oid = algorithm.ReadObjectIdentifier();
        var parameters = algorithm.HasData ? algorithm.ReadEncodedValue() : default;
        byte[] encryptedKey = info.ReadOctetString();
        if (!isThisCertificate) return null;

        var padding = oid switch
        {
            "1.2.840.113549.1.1.1" => RSAEncryptionPadding.Pkcs1,
            "1.2.840.113549.1.1.7" => Oaep(parameters),
            _ => null,
        };
        if (padding is null) return null;
        return key.Rsa?.Decrypt(encryptedKey, padding);
    }

    private static bool IsIssuerAndSerial(AsnReader id, X509Certificate2 certificate)
    {
        var issuer = id.ReadEncodedValue();
        var serial = id.ReadInteger();
        return serial == new BigInteger(certificate.SerialNumberBytes.Span, isUnsigned: false, isBigEndian: true)
            && (issuer.Span.SequenceEqual(certificate.IssuerName.RawData)
                || new X500DistinguishedName(issuer.Span).Name == certificate.IssuerName.Name);
    }

    private static bool HasKeyIdentifier(X509Certificate2 certificate, ReadOnlySpan<byte> keyId) =>
        certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().FirstOrDefault()
            is { } ski && ski.SubjectKeyIdentifierBytes.Span.SequenceEqual(keyId);

    private static bool HasSupportedKey(RecipientKey key) => key.KeyAlgorithm is RecipientKey.RsaOid
        or RecipientKey.EcOid or RecipientKey.X25519Oid or RecipientKey.X448Oid;

    /// <summary>
    /// KeyAgreeRecipientInfo (RFC 5652, 6.2.2, and RFC 5753): the content key, if one of its recipients is the
    /// certificate. The writer used a key on the curve of the certificate: an ephemeral one, or a static one whose
    /// certificate is among <paramref name="certificates"/>. ECDH (or X25519, X448) of that key with the private key of
    /// the certificate gives a shared secret, the X9.63 derivation turns it into the key-encryption key, and that key
    /// unwraps the content key with AES key wrap (RFC 3394).
    /// </summary>
    private static byte[]? KeyAgreement(AsnReader info, RecipientKey key, List<ReadOnlyMemory<byte>> certificates,
        ref Trouble trouble)
    {
        var certificate = key.Certificate;
        info.ReadInteger(); // version 3

        // originator [0] EXPLICIT: [1] OriginatorPublicKey, an ephemeral key, or the writer's certificate named by
        // IssuerAndSerialNumber or [0] SubjectKeyIdentifier.
        var originator = info.ReadSequence(Context0);
        string? keyAlgorithm = null;
        byte[]? point = null;
        bool noOriginatorCertificate = false;
        var tag = originator.PeekTag();
        if (tag.HasSameClassAndValue(Context1))
        {
            var publicKey = originator.ReadSequence(Context1);
            keyAlgorithm = publicKey.ReadSequence().ReadObjectIdentifier();
            point = publicKey.ReadBitString(out _);
        }
        else
        {
            var id = originator.ReadEncodedValue();
            using var writerCertificate = OriginatorCertificate(id, certificates);
            if (writerCertificate is null) noOriginatorCertificate = true;
            else
            {
                keyAlgorithm = writerCertificate.PublicKey.Oid.Value;
                point = writerCertificate.PublicKey.EncodedKeyValue.RawData;
            }
        }

        // ukm [1] EXPLICIT OCTET STRING OPTIONAL
        byte[]? ukm = null;
        if (info.PeekTag().HasSameClassAndValue(Context1))
            ukm = info.ReadSequence(Context1).ReadOctetString();

        // keyEncryptionAlgorithm { dhSinglePass-stdDH-sha*kdf-scheme, KeyWrapAlgorithm }
        var scheme = info.ReadSequence();
        var hash = AgreementHash(scheme.ReadObjectIdentifier());
        var wrap = scheme.HasData ? scheme.ReadEncodedValue() : default;
        int kekBytes = wrap.IsEmpty ? 0 : new AsnReader(wrap, AsnEncodingRules.BER).ReadSequence().ReadObjectIdentifier() switch
        {
            "2.16.840.1.101.3.4.1.5" => 16,  // id-aes128-wrap
            "2.16.840.1.101.3.4.1.25" => 24, // id-aes192-wrap
            "2.16.840.1.101.3.4.1.45" => 32, // id-aes256-wrap
            _ => 0,
        };

        // recipientEncryptedKeys: SEQUENCE OF { rid, encryptedKey }
        var keys = info.ReadSequence();
        byte[]? encryptedKey = null;
        while (keys.HasData)
        {
            var entry = keys.ReadSequence();
            bool isThisCertificate;
            if (entry.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
                isThisCertificate = IsIssuerAndSerial(entry.ReadSequence(), certificate);
            else
            {
                // [0] RecipientKeyIdentifier { subjectKeyIdentifier, date OPTIONAL, other OPTIONAL }
                var id = entry.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true));
                isThisCertificate = HasKeyIdentifier(certificate, id.ReadOctetString());
            }
            var encrypted = entry.ReadOctetString();
            if (isThisCertificate) encryptedKey ??= encrypted;
        }

        if (noOriginatorCertificate)
        {
            if (encryptedKey is not null) trouble = Trouble.NoOriginatorCertificate;
            return null;
        }
        if (keyAlgorithm is not (RecipientKey.EcOid or RecipientKey.X25519Oid or RecipientKey.X448Oid)
            || point is null || hash is null || kekBytes == 0)
        {
            if (trouble == Trouble.None) trouble = Trouble.Unsupported;
            return null;
        }
        if (encryptedKey is null || keyAlgorithm != key.KeyAlgorithm) return null;
        byte[]? secret = keyAlgorithm == RecipientKey.EcOid ? Ecdh(key.Ecdh, point) : X25519OrX448(key.MontgomeryKey, point);
        if (secret is null) return null;

        // ECC-CMS-SharedInfo { keyInfo, entityUInfo [0] EXPLICIT OPTIONAL, suppPubInfo [2] EXPLICIT }
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteEncodedValue(wrap.Span);
            if (ukm is not null)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
                    writer.WriteOctetString(ukm);
            }
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true)))
                writer.WriteOctetString([0, 0, (byte)(kekBytes * 8 >> 8), (byte)(kekBytes * 8)]);
        }
        var kek = X963(secret, writer.Encode(), hash.Value, kekBytes);
        CryptographicOperations.ZeroMemory(secret);
        try { return AesKeyUnwrap(kek, encryptedKey); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>
    /// The certificate of a writer with a static key, among those of originatorInfo, named by
    /// <paramref name="id"/>: an IssuerAndSerialNumber or a [0] SubjectKeyIdentifier. Null if it is not there.
    /// </summary>
    private static X509Certificate2? OriginatorCertificate(ReadOnlyMemory<byte> id, List<ReadOnlyMemory<byte>> certificates)
    {
        var tag = new AsnReader(id, AsnEncodingRules.BER).PeekTag();
        foreach (var der in certificates)
        {
            X509Certificate2 candidate;
            try { candidate = X509CertificateLoader.LoadCertificate(der.Span); }
            catch (CryptographicException) { continue; }
            var reader = new AsnReader(id, AsnEncodingRules.BER);
            bool match = tag.HasSameClassAndValue(Asn1Tag.Sequence)
                ? IsIssuerAndSerial(reader.ReadSequence(), candidate)
                : tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0))
                    && HasKeyIdentifier(candidate, reader.ReadOctetString(new Asn1Tag(TagClass.ContextSpecific, 0)));
            if (match) return candidate;
            candidate.Dispose();
        }
        return null;
    }

    /// <summary>The hash of the X9.63 derivation for a dhSinglePass scheme. Cofactor ECDH is the same on prime curves.</summary>
    private static HashAlgorithmName? AgreementHash(string oid) => oid switch
    {
        "1.3.133.16.840.63.0.2" or "1.3.133.16.840.63.0.3" => HashAlgorithmName.SHA1,
        "1.3.132.1.11.1" or "1.3.132.1.14.1" => HashAlgorithmName.SHA256,
        "1.3.132.1.11.2" or "1.3.132.1.14.2" => HashAlgorithmName.SHA384,
        "1.3.132.1.11.3" or "1.3.132.1.14.3" => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>
    /// ECDH of the private key with the writer's point: the X coordinate. The point is uncompressed (0x04, X, Y) or
    /// compressed (0x02 or 0x03 for an even or odd Y, then X).
    /// </summary>
    private static byte[]? Ecdh(ECDiffieHellman? privateKey, byte[] point)
    {
        if (privateKey is null) return null;
        var curve = privateKey.ExportParameters(includePrivateParameters: false);
        int size = curve.Q.X!.Length;
        byte[] x, y;
        if (point.Length == 1 + 2 * size && point[0] == 0x04)
        {
            x = point[1..(1 + size)];
            y = point[(1 + size)..];
        }
        else if (point.Length == 1 + size && point[0] is 0x02 or 0x03)
        {
            x = point[1..];
            if (Decompress(privateKey.ExportExplicitParameters(includePrivateParameters: false).Curve, x, point[0] == 0x03)
                is not { } found) return null;
            y = found;
        }
        else return null;
        using var writer = ECDiffieHellman.Create(new ECParameters { Curve = curve.Curve, Q = new ECPoint { X = x, Y = y } });
        return privateKey.DeriveRawSecretAgreement(writer.PublicKey);
    }

    /// <summary>
    /// The Y of a compressed point on y² = x³ + ax + b over the prime p (SEC 1, 2.3.4), big-endian as long as p, or
    /// null if X is not on the curve. The square root is a power, (p + 1) / 4, so only primes with p mod 4 = 3, which
    /// are those of P-256, P-384 and P-521.
    /// </summary>
    internal static byte[]? Decompress(ECCurve curve, byte[] x, bool oddY)
    {
        if (!curve.IsPrime || curve.Prime is null || curve.A is null || curve.B is null) return null;
        static BigInteger Number(byte[] bytes) => new(bytes, isUnsigned: true, isBigEndian: true);
        var p = Number(curve.Prime);
        if (p % 4 != 3) return null;
        var u = Number(x);
        if (u >= p) return null;
        var right = (BigInteger.ModPow(u, 3, p) + Number(curve.A) * u + Number(curve.B)) % p;
        var v = BigInteger.ModPow(right, (p + 1) / 4, p);
        if (BigInteger.ModPow(v, 2, p) != right) return null; // not a square: X is not on the curve
        if (v.IsZero && oddY) return null; // y = 0 has no odd form
        if (!v.IsEven != oddY) v = p - v;
        var y = new byte[curve.Prime.Length];
        v.TryWriteBytes(y.AsSpan(y.Length - v.GetByteCount(isUnsigned: true)), out _, isUnsigned: true, isBigEndian: true);
        return y;
    }

    /// <summary>
    /// X25519 or X448 of the private key with the writer's public key (RFC 8418). An all-zero result means the
    /// writer's key was a point of small order, and is refused as RFC 7748, 6, asks.
    /// </summary>
    private static byte[]? X25519OrX448(byte[]? privateKey, byte[] point)
    {
        if (privateKey is null || point.Length != privateKey.Length) return null;
        var secret = privateKey.Length == Montgomery.X25519Bytes
            ? Montgomery.X25519(privateKey, point)
            : Montgomery.X448(privateKey, point);
        if (secret.AsSpan().IndexOfAnyExcept((byte)0) >= 0) return secret;
        return null;
    }

    /// <summary>The key derivation of ANSI X9.63: Hash(Z || counter || SharedInfo), counter from 1, until there is enough.</summary>
    internal static byte[] X963(byte[] secret, byte[] sharedInfo, HashAlgorithmName name, int length)
    {
        var key = new byte[length];
        using var hash = IncrementalHash.CreateHash(name);
        Span<byte> counter = stackalloc byte[4];
        for (int done = 0, i = 1; done < length; i++)
        {
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(counter, i);
            hash.AppendData(secret);
            hash.AppendData(counter);
            hash.AppendData(sharedInfo);
            var block = hash.GetHashAndReset();
            int n = Math.Min(block.Length, length - done);
            block.AsSpan(0, n).CopyTo(key.AsSpan(done));
            done += n;
        }
        return key;
    }

    /// <summary>AES key unwrap (RFC 3394, 2.2.2), or null if the integrity check fails.</summary>
    internal static byte[]? AesKeyUnwrap(byte[] kek, byte[] wrapped)
    {
        if (wrapped.Length < 24 || wrapped.Length % 8 != 0) return null;
        int n = wrapped.Length / 8 - 1;
        var a = wrapped[..8];
        var r = wrapped[8..];
        using var aes = Aes.Create();
        aes.Key = kek;
        Span<byte> block = stackalloc byte[16];
        Span<byte> plain = stackalloc byte[16];
        for (int j = 5; j >= 0; j--)
        {
            for (int i = n; i >= 1; i--)
            {
                long t = (long)n * j + i;
                a.CopyTo(block);
                for (int k = 0; k < 8; k++) block[7 - k] ^= (byte)(t >> (8 * k));
                r.AsSpan((i - 1) * 8, 8).CopyTo(block[8..]);
                aes.DecryptEcb(block, plain, PaddingMode.None);
                plain[..8].CopyTo(a);
                plain[8..].CopyTo(r.AsSpan((i - 1) * 8, 8));
            }
        }
        ReadOnlySpan<byte> iv = [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6];
        return CryptographicOperations.FixedTimeEquals(a, iv) ? r : null;
    }

    /// <summary>
    /// RSAES-OAEP-params: the hash, SHA-1 when absent. .NET uses the same hash for the mask and no label, so other
    /// choices are refused.
    /// </summary>
    private static RSAEncryptionPadding? Oaep(ReadOnlyMemory<byte> parameters)
    {
        var hash = HashAlgorithmName.SHA1;
        if (parameters.IsEmpty) return RSAEncryptionPadding.OaepSHA1;
        var reader = new AsnReader(parameters, AsnEncodingRules.BER);
        if (reader.PeekTag().HasSameClassAndValue(Asn1Tag.Null)) return RSAEncryptionPadding.OaepSHA1;
        var p = reader.ReadSequence();
        var explicit0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        if (p.HasData && p.PeekTag().HasSameClassAndValue(explicit0))
        {
            var name = HashName(p.ReadSequence(explicit0).ReadSequence().ReadObjectIdentifier());
            if (name is null) return null;
            hash = name.Value;
        }
        var explicit1 = new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true);
        if (p.HasData && p.PeekTag().HasSameClassAndValue(explicit1))
        {
            // MaskGenAlgorithm { id-mgf1, hash AlgorithmIdentifier }
            var mgf = p.ReadSequence(explicit1).ReadSequence();
            if (mgf.ReadObjectIdentifier() != "1.2.840.113549.1.1.8") return null;
            if (HashName(mgf.ReadSequence().ReadObjectIdentifier()) != hash) return null;
        }
        // [2] pSourceAlgorithm: a label, which writers leave empty. A label that is not empty fails to decrypt.
        return RSAEncryptionPadding.CreateOaep(hash);
    }

    private static HashAlgorithmName? HashName(string oid) => oid switch
    {
        "1.3.14.3.2.26" => HashAlgorithmName.SHA1,
        "2.16.840.1.101.3.4.2.1" => HashAlgorithmName.SHA256,
        "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
        "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
        _ => null,
    };

    /// <summary>The content, decrypted with the content key: AES, triple DES, DES or RC2, all in CBC mode.</summary>
    private static byte[]? DecryptContent(string oid, ReadOnlyMemory<byte>? parameters, byte[] key, byte[] data)
    {
        if (parameters is not { } p) return null;
        using SymmetricAlgorithm? cipher = oid switch
        {
            "2.16.840.1.101.3.4.1.2" or "2.16.840.1.101.3.4.1.22" or "2.16.840.1.101.3.4.1.42" => Aes.Create(),
            "1.2.840.113549.3.7" => TripleDES.Create(),
#pragma warning disable CA5351 // DES and RC2 are weak, but old files use them and they are only read
            "1.3.14.3.2.7" => DES.Create(),
            "1.2.840.113549.3.2" => RC2.Create(),
#pragma warning restore CA5351
            _ => null,
        };
        if (cipher is null) return null;
        var reader = new AsnReader(p, AsnEncodingRules.BER);
        byte[] iv;
        if (reader.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
        {
            // RC2-CBC parameters { rc2ParameterVersion INTEGER OPTIONAL, iv OCTET STRING }
            var rc2 = reader.ReadSequence();
            if (rc2.PeekTag().HasSameClassAndValue(Asn1Tag.Integer)) rc2.ReadInteger();
            iv = rc2.ReadOctetString();
        }
        else iv = reader.ReadOctetString();
        if (cipher is RC2) cipher.KeySize = key.Length * 8;
        cipher.Key = key;
        return cipher.DecryptCbc(data, iv, PaddingMode.PKCS7);
    }
}
