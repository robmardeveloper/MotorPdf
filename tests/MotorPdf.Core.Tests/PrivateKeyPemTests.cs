using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MotorPdf.Core.Security;

namespace MotorPdf.Core.Tests;

/// <summary>
/// A private key given in PEM (PdfOpenOptions.PrivateKeyPem): plain, PKCS#1, SEC1 and encrypted PKCS#8. The encrypted
/// keys are written by the Microsoft package, not by the engine, so the test does not check the engine against
/// itself.
/// </summary>
public class PrivateKeyPemTests
{
    private const string Password = "secreta";

    [Theory]
    [InlineData("rsa")]
    [InlineData("ec")]
    [InlineData("ec_p521")]
    [InlineData("x25519")]
    [InlineData("x448")]
    public void A_plain_pkcs8_pem_opens_the_file(string name) => AssertOpens(name, KeyFile(name), null);

    [Fact]
    public void An_rsa_key_in_pkcs1_opens_the_file()
    {
        using var rsa = RSA.Create();
        rsa.ImportPkcs8PrivateKey(Pkcs8("rsa"), out _);
        AssertOpens("rsa", rsa.ExportRSAPrivateKeyPem(), null);
    }

    [Theory]
    [InlineData("ec")]
    [InlineData("ec_p384")]
    public void An_elliptic_curve_key_in_sec1_opens_the_file(string name)
    {
        using var ec = ECDiffieHellman.Create();
        ec.ImportPkcs8PrivateKey(Pkcs8(name), out _);
        AssertOpens(name, ec.ExportECPrivateKeyPem(), null);
    }

    [Theory]
    [InlineData("rsa")]
    [InlineData("ec")]
    [InlineData("x25519")]
    [InlineData("x448")]
    public void An_encrypted_key_opens_with_its_password_and_not_with_another(string name)
    {
        string pem = Encrypted(name, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 2048));
        AssertOpens(name, pem, Password);

        var e = Assert.Throws<PdfEncryptionException>(() => PrivateKeyPem.ToPkcs8(pem, "otra"));
        Assert.Contains("does not open the private key", e.Message);
    }

    [Theory]
    [InlineData("x25519", PbeEncryptionAlgorithm.Aes128Cbc, "SHA1")]   // SHA-1 is the default and may be left out
    [InlineData("x25519", PbeEncryptionAlgorithm.Aes192Cbc, "SHA384")]
    [InlineData("x448", PbeEncryptionAlgorithm.Aes256Cbc, "SHA512")]
    [InlineData("x448", PbeEncryptionAlgorithm.Aes128Cbc, "SHA256")]
    public void An_x25519_or_x448_key_opens_with_every_pbes2_cipher_and_hash(string name, PbeEncryptionAlgorithm cipher, string hash)
    {
        string pem = Encrypted(name, new PbeParameters(cipher, new HashAlgorithmName(hash), 1000));
        AssertOpens(name, pem, Password);
    }

    [Fact]
    public void An_rsa_key_opens_with_the_older_schemes_dotnet_knows()
    {
        string pem = Encrypted("rsa", new PbeParameters(PbeEncryptionAlgorithm.TripleDes3KeyPkcs12, HashAlgorithmName.SHA1, 2048));
        AssertOpens("rsa", pem, Password);
    }

    [Fact]
    public void An_x25519_key_with_a_scheme_other_than_pbes2_says_what_is_supported()
    {
        string pem = Encrypted("x25519", new PbeParameters(PbeEncryptionAlgorithm.TripleDes3KeyPkcs12, HashAlgorithmName.SHA1, 2048));
        var e = Assert.Throws<PdfEncryptionException>(() => PrivateKeyPem.ToPkcs8(pem, Password));
        Assert.Contains("cannot be decrypted", e.Message);
        Assert.Contains("PBES2", e.Message);
    }

    [Fact]
    public void An_encrypted_key_without_a_password_says_where_it_goes()
    {
        string pem = Encrypted("x25519", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
        var e = Assert.Throws<PdfEncryptionException>(() => PrivateKeyPem.ToPkcs8(pem, null));
        Assert.Contains("PrivateKeyPassword", e.Message);
    }

    [Fact]
    public void The_key_is_found_after_a_certificate_in_the_same_text()
    {
        string pem = File.ReadAllText(FixturePath("clave_publica_x25519.crt")) + "\n" + KeyFile("x25519");
        AssertOpens("x25519", pem, null);
    }

    [Fact]
    public void A_broken_pem_is_an_encryption_error()
    {
        string good = KeyFile("rsa");
        string body = good[PemEncoding.Find(good).Base64Data];
        string encrypted = Encrypted("rsa", new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
        string encryptedBody = encrypted[PemEncoding.Find(encrypted).Base64Data];
        var broken = new[]
        {
            "",
            "hola",
            File.ReadAllText(FixturePath("clave_publica_rsa.crt")),                      // a certificate, no key
            "-----BEGIN PRIVATE KEY-----\n" + body[..40] + "\n-----END PRIVATE KEY-----",   // cut short
            PemEncoding.WriteString("PRIVATE KEY", "hola"u8),                                // not DER
            "-----BEGIN RSA PRIVATE KEY-----\nAAAA\n-----END RSA PRIVATE KEY-----",          // not PKCS#1
            "-----BEGIN EC PRIVATE KEY-----\nMAA=\n-----END EC PRIVATE KEY-----",            // an empty sequence
            PemEncoding.WriteString("ENCRYPTED PRIVATE KEY", Convert.FromBase64String(encryptedBody).AsSpan(0, 60)),
        };
        foreach (var pem in broken)
            Assert.Throws<PdfEncryptionException>(() => PrivateKeyPem.ToPkcs8(pem, Password));
    }

    [Fact]
    public void A_well_formed_key_of_another_certificate_is_refused_when_the_file_is_opened()
    {
        using var certificate = PublicCertificate("x25519");
        byte[] pkcs8 = PrivateKeyPem.ToPkcs8(KeyFile("x448"), null);
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("clave_publica_x25519.pdf"), certificate, pkcs8));
        Assert.Contains("not the key of the certificate", e.Message);
    }

    private static void AssertOpens(string name, string pem, string? password)
    {
        using var certificate = PublicCertificate(name);
        byte[] pkcs8 = PrivateKeyPem.ToPkcs8(pem, password);
        string file = name == "rsa" ? "aes_256" : name;
        var doc = Engine.Open(Fixture($"clave_publica_{file}.pdf"), certificate, pkcs8);
        var info = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Info")));
        Assert.Equal("Prueba cifrada", Encoding.Latin1.GetString(Assert.IsType<PdfString>(info.Get(doc.File, "Title")).Bytes.Span));
    }

    /// <summary>The fixture key encrypted with <see cref="Password"/> by the Microsoft package.</summary>
    private static string Encrypted(string name, PbeParameters parameters)
    {
        var info = Pkcs8PrivateKeyInfo.Decode(Pkcs8(name), out _);
        return PemEncoding.WriteString("ENCRYPTED PRIVATE KEY", info.Encrypt(Password, parameters));
    }

    private static string KeyFile(string name) => File.ReadAllText(FixturePath($"clave_publica_{name}.key"));

    private static byte[] Pkcs8(string name)
    {
        string pem = KeyFile(name);
        return Convert.FromBase64String(pem[PemEncoding.Find(pem).Base64Data]);
    }

    private static X509Certificate2 PublicCertificate(string name) =>
        X509CertificateLoader.LoadCertificateFromFile(FixturePath($"clave_publica_{name}.crt"));

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));
}
