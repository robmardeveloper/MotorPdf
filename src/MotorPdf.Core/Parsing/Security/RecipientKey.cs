using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MotorPdf.Core.Security;

/// <summary>
/// The certificate a file encrypted for certificates is opened with, and its private key: the one inside the
/// certificate, or the one given apart in PKCS#8 for the keys .NET cannot put in a certificate (X25519 and X448).
/// A key given apart must be the key of the certificate. It lives only while the file key is worked out: Dispose
/// clears the engine's copies.
/// </summary>
internal sealed class RecipientKey : IDisposable
{
    public const string RsaOid = "1.2.840.113549.1.1.1";
    public const string EcOid = "1.2.840.10045.2.1";
    public const string X25519Oid = "1.3.101.110";
    public const string X448Oid = "1.3.101.111";

    public const string NotTheKey = "the private key does not open the file: it is not the key of the certificate";

    private RecipientKey(X509Certificate2 certificate) => Certificate = certificate;

    public X509Certificate2 Certificate { get; }
    public RSA? Rsa { get; private set; }
    public ECDiffieHellman? Ecdh { get; private set; }

    /// <summary>An X25519 or X448 private key, little-endian as in RFC 7748, or null.</summary>
    public byte[]? MontgomeryKey { get; private set; }

    /// <summary>The algorithm of the public key in the certificate.</summary>
    public string KeyAlgorithm => Certificate.PublicKey.Oid.Value ?? "";

    public bool IsMontgomery => KeyAlgorithm is X25519Oid or X448Oid;

    /// <summary>
    /// The key of the certificate, or <paramref name="privateKeyPkcs8"/> when given. Throws
    /// <see cref="PdfEncryptionException"/> if that is not an unencrypted PKCS#8 key or not the key of the certificate.
    /// The array given is only read.
    /// </summary>
    public static RecipientKey Create(X509Certificate2 certificate, byte[]? privateKeyPkcs8)
    {
        var key = new RecipientKey(certificate);
        try
        {
            if (privateKeyPkcs8 is null) key.FromCertificate();
            else if (!key.FromPkcs8(privateKeyPkcs8)) throw new PdfEncryptionException(NotTheKey);
            return key;
        }
        catch (Exception e) when (e is AsnContentException or CryptographicException)
        {
            key.Dispose();
            throw new PdfEncryptionException(NotTheKey);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>A key the certificate cannot hand over leaves the file closed, as a certificate without a key does.</summary>
    private void FromCertificate()
    {
        try
        {
            if (KeyAlgorithm == RsaOid) Rsa = Certificate.GetRSAPrivateKey();
            else if (KeyAlgorithm == EcOid) Ecdh = EcdhPrivateKey(Certificate);
        }
        catch (CryptographicException) { }
    }

    /// <summary>
    /// PrivateKeyInfo (RFC 5208) or OneAsymmetricKey (RFC 5958): { version, algorithm, privateKey, ... }. False if it is
    /// not the key of the certificate.
    /// </summary>
    private bool FromPkcs8(byte[] pkcs8)
    {
        var info = new AsnReader(pkcs8, AsnEncodingRules.BER).ReadSequence();
        info.ReadInteger();
        string algorithm = info.ReadSequence().ReadObjectIdentifier();
        if (algorithm != KeyAlgorithm) return false;
        switch (algorithm)
        {
            case RsaOid:
                Rsa = RSA.Create();
                Rsa.ImportPkcs8PrivateKey(pkcs8, out _);
                return SamePublicKey(Rsa.ExportSubjectPublicKeyInfo());
            case EcOid:
                Ecdh = ECDiffieHellman.Create();
                Ecdh.ImportPkcs8PrivateKey(pkcs8, out _);
                return SamePublicKey(Ecdh.ExportSubjectPublicKeyInfo());
            case X25519Oid or X448Oid:
                // privateKey is an OCTET STRING that holds CurvePrivateKey, another OCTET STRING (RFC 8410, 7).
                byte[] wrapped = info.ReadOctetString();
                try
                {
                    MontgomeryKey = new AsnReader(wrapped, AsnEncodingRules.BER).ReadOctetString();
                }
                finally { CryptographicOperations.ZeroMemory(wrapped); }
                int size = algorithm == X25519Oid ? Montgomery.X25519Bytes : Montgomery.X448Bytes;
                return MontgomeryKey.Length == size
                    && CryptographicOperations.FixedTimeEquals(Montgomery.PublicKey(MontgomeryKey),
                        Certificate.PublicKey.EncodedKeyValue.RawData);
            default:
                return false;
        }
    }

    private bool SamePublicKey(byte[] subjectPublicKeyInfo) =>
        subjectPublicKeyInfo.AsSpan().SequenceEqual(Certificate.PublicKey.ExportSubjectPublicKeyInfo());

    /// <summary>
    /// The private key of the certificate for ECDH. Some keys only come out as ECDSA, the same key on the same
    /// curve, so they are copied across.
    /// </summary>
    private static ECDiffieHellman? EcdhPrivateKey(X509Certificate2 certificate)
    {
        try
        {
            if (certificate.GetECDiffieHellmanPrivateKey() is { } ecdh) return ecdh;
        }
        catch (CryptographicException) { }
        using var ecdsa = certificate.GetECDsaPrivateKey();
        if (ecdsa is null) return null;
        var parameters = ecdsa.ExportParameters(includePrivateParameters: true);
        try { return ECDiffieHellman.Create(parameters); }
        finally { CryptographicOperations.ZeroMemory(parameters.D); }
    }

    public void Dispose()
    {
        Rsa?.Dispose();
        Rsa = null;
        Ecdh?.Dispose();
        Ecdh = null;
        if (MontgomeryKey is not null) CryptographicOperations.ZeroMemory(MontgomeryKey);
        MontgomeryKey = null;
    }
}
