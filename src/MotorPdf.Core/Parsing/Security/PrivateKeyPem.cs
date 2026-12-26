using System.Formats.Asn1;
using System.Diagnostics;
using System.Security.Cryptography;

namespace MotorPdf.Core.Security;

/// <summary>
/// A private key in PEM turned into unencrypted PKCS#8, the form <see cref="RecipientKey"/> reads. It takes
/// PRIVATE KEY (PKCS#8), RSA PRIVATE KEY (PKCS#1), EC PRIVATE KEY (SEC1) and ENCRYPTED PRIVATE KEY (PKCS#8 encrypted
/// with a password, RFC 5958). Only what comes with .NET is used.
/// </summary>
internal static class PrivateKeyPem
{
    private const string Pbes2Oid = "1.2.840.113549.1.5.13";
    private const string Pbkdf2Oid = "1.2.840.113549.1.5.12";

    /// <summary>
    /// The key in unencrypted PKCS#8 DER, in a new array the caller clears with
    /// <see cref="CryptographicOperations.ZeroMemory"/> when it is done. Throws <see cref="PdfEncryptionException"/>
    /// if there is no private key in the text, the password is missing or wrong, or the key is encrypted with a scheme
    /// that is not supported.
    /// </summary>
    public static byte[] ToPkcs8(string pem, string? password)
    {
        // The first private key block: a file may hold the certificate too.
        var text = pem.AsSpan();
        PemFields fields;
        while (true)
        {
            if (!PemEncoding.TryFind(text, out fields))
                throw new PdfEncryptionException("PrivateKeyPem has no PEM block with a private key");
            if (text[fields.Label] is "PRIVATE KEY" or "ENCRYPTED PRIVATE KEY" or "RSA PRIVATE KEY" or "EC PRIVATE KEY") break;
            text = text[fields.Location.End..];
        }
        var label = text[fields.Label];
        byte[] der = new byte[fields.DecodedDataLength];
        try
        {
            if (!Convert.TryFromBase64Chars(text[fields.Base64Data], der, out int written) || written != der.Length)
                throw new PdfEncryptionException("the PEM block of PrivateKeyPem is not valid base 64");
            switch (label)
            {
                case "PRIVATE KEY":
                    // Only its outer shape is checked here: RecipientKey reads the rest.
                    var whole = new AsnReader(der, AsnEncodingRules.DER);
                    whole.ReadSequence();
                    if (whole.HasData) throw new CryptographicException();
                    var plain = der;
                    der = [];
                    return plain;
                case "RSA PRIVATE KEY":
                    using (var rsa = RSA.Create())
                    {
                        rsa.ImportRSAPrivateKey(der, out _);
                        return rsa.ExportPkcs8PrivateKey();
                    }
                case "EC PRIVATE KEY":
                    using (var ec = ECDiffieHellman.Create())
                    {
                        ec.ImportECPrivateKey(der, out _);
                        return ec.ExportPkcs8PrivateKey();
                    }
                case "ENCRYPTED PRIVATE KEY":
                    if (password is null)
                        throw new PdfEncryptionException("the private key is encrypted: give its password in PrivateKeyPassword");
                    return Decrypt(der, password);
                default:
                    throw new UnreachableException();
            }
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException)
        {
            throw new PdfEncryptionException("the private key in PrivateKeyPem is damaged", e);
        }
        finally { CryptographicOperations.ZeroMemory(der); }
    }

    /// <summary>
    /// An EncryptedPrivateKeyInfo. .NET opens the RSA and elliptic curve keys with every scheme it knows. The others
    /// (X25519, X448) are opened here, with PBES2 only.
    /// </summary>
    private static byte[] Decrypt(byte[] encrypted, string password)
    {
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportEncryptedPkcs8PrivateKey(password, encrypted, out _);
            return rsa.ExportPkcs8PrivateKey();
        }
        catch (CryptographicException) { }
        try
        {
            using var ec = ECDiffieHellman.Create();
            ec.ImportEncryptedPkcs8PrivateKey(password, encrypted, out _);
            return ec.ExportPkcs8PrivateKey();
        }
        catch (CryptographicException) { }
        return DecryptPbes2(encrypted, password);
    }

    /// <summary>
    /// EncryptedPrivateKeyInfo ::= SEQUENCE { encryptionAlgorithm, encryptedData OCTET STRING } (RFC 5958, 3) with
    /// PBES2 (RFC 8018, 6.2): a key from PBKDF2 with HMAC-SHA-1, SHA-256, SHA-384 or SHA-512, and AES-CBC.
    /// </summary>
    private static byte[] DecryptPbes2(byte[] encrypted, string password)
    {
        var info = new AsnReader(encrypted, AsnEncodingRules.DER).ReadSequence();
        var algorithm = info.ReadSequence();
        string scheme = algorithm.ReadObjectIdentifier();
        if (scheme != Pbes2Oid) throw Unsupported($"the scheme {scheme}");
        byte[] data = info.ReadOctetString();

        var parameters = algorithm.ReadSequence();
        var kdf = parameters.ReadSequence();
        string kdfOid = kdf.ReadObjectIdentifier();
        if (kdfOid != Pbkdf2Oid) throw Unsupported($"the key derivation {kdfOid}");
        var kdfParameters = kdf.ReadSequence();
        if (kdfParameters.PeekTag() != Asn1Tag.PrimitiveOctetString) throw Unsupported("a PBKDF2 salt that is not a string of bytes");
        byte[] salt = kdfParameters.ReadOctetString();
        if (!kdfParameters.TryReadInt32(out int iterations) || iterations < 1)
            throw new PdfEncryptionException("the private key in PrivateKeyPem has a wrong PBKDF2 iteration count");
        int? keyLength = null;
        if (kdfParameters.HasData && kdfParameters.PeekTag() == Asn1Tag.Integer)
        {
            if (!kdfParameters.TryReadInt32(out int length)) throw Unsupported("a PBKDF2 key length that is too large");
            keyLength = length;
        }
        var prf = HashAlgorithmName.SHA1; // the default of PBKDF2-params
        if (kdfParameters.HasData)
        {
            string prfOid = kdfParameters.ReadSequence().ReadObjectIdentifier();
            prf = prfOid switch
            {
                "1.2.840.113549.2.7" => HashAlgorithmName.SHA1,
                "1.2.840.113549.2.9" => HashAlgorithmName.SHA256,
                "1.2.840.113549.2.10" => HashAlgorithmName.SHA384,
                "1.2.840.113549.2.11" => HashAlgorithmName.SHA512,
                _ => throw Unsupported($"the PBKDF2 hash {prfOid}"),
            };
        }

        var cipher = parameters.ReadSequence();
        string cipherOid = cipher.ReadObjectIdentifier();
        int aesBytes = cipherOid switch
        {
            "2.16.840.1.101.3.4.1.2" => 16,
            "2.16.840.1.101.3.4.1.22" => 24,
            "2.16.840.1.101.3.4.1.42" => 32,
            _ => throw Unsupported($"the cipher {cipherOid}"),
        };
        byte[] iv = cipher.ReadOctetString();
        if (iv.Length != 16) throw new PdfEncryptionException("the private key in PrivateKeyPem has a wrong AES-CBC IV");
        if (keyLength is { } k && k != aesBytes)
            throw new PdfEncryptionException("the private key in PrivateKeyPem asks for a key length that is not the one of its cipher");

        byte[] key = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, prf, aesBytes);
        byte[]? plain = null;
        try
        {
            using var aes = Aes.Create();
            aes.Key = key;
            plain = aes.DecryptCbc(data, iv);
            // A wrong password gives a wrong padding nearly always. When the padding happens to fit, the bytes are not
            // a PrivateKeyInfo.
            var check = new AsnReader(plain, AsnEncodingRules.BER);
            check.ReadSequence();
            if (check.HasData) throw new CryptographicException();
            var result = plain;
            plain = null;
            return result;
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException)
        {
            throw new PdfEncryptionException("the password in PrivateKeyPassword does not open the private key");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            if (plain is not null) CryptographicOperations.ZeroMemory(plain);
        }
    }

    private static PdfEncryptionException Unsupported(string what) => new(
        $"the private key in PrivateKeyPem cannot be decrypted: the password may be wrong, or it uses {what}. " +
        "RSA and elliptic curve keys open with the schemes of .NET, and the others only with PBES2, PBKDF2 " +
        "(HMAC-SHA-1, SHA-256, SHA-384 or SHA-512) and AES-CBC");
}
