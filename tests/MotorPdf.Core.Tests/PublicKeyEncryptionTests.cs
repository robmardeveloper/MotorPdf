using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using MotorPdf.Core.Security;

namespace MotorPdf.Core.Tests;

/// <summary>
/// The public-key security handler (ISO 32000-2, 7.6.5). The files of the first part were written by pyHanko
/// (tools/fixtures/clave_publica.py), the others here, with the CMS envelopes made by the Microsoft package and
/// not by the engine. pyHanko does not write compressed points nor writers with a static key, and neither does the
/// Microsoft package, so those envelopes are written field by field with System.Formats.Asn1.
/// </summary>
public class PublicKeyEncryptionTests
{
    // ---------------------------------------------------------------- files written by pyHanko

    [Theory]
    [InlineData("rc4_40")]      // adbe.pkcs7.s4, V1: 40-bit RC4, /Recipients in /Encrypt
    [InlineData("rc4_128")]     // adbe.pkcs7.s4, V2: 128-bit RC4
    [InlineData("rc4_128_cf")]  // adbe.pkcs7.s5, V4: RC4 in a crypt filter with its own /Recipients
    [InlineData("aes_128")]     // adbe.pkcs7.s5, V4: AESV2
    [InlineData("aes_256")]     // adbe.pkcs7.s5, V5: AESV3, the key hashed with SHA-256
    [InlineData("aes_256_mac")] // with an ISO 32004 MAC, which is not checked
    [InlineData("oaep")]        // the envelope key encrypted with RSAES-OAEP
    [InlineData("dos")]         // two recipients: the certificate is the second one
    [InlineData("metadatos")]   // EncryptMetadata false: four 0xFF bytes in the key hash
    public void Files_from_another_writer_open_with_the_certificate(string name)
    {
        using var certificate = Certificate("rsa");
        var doc = Engine.Open(Fixture($"clave_publica_{name}.pdf"), certificate);
        Assert.True(doc.File.IsEncrypted);
        Assert.Equal("Prueba cifrada", Title(doc));
        Assert.Contains("0.2 0.4 0.6 rg", Contents(doc));
        // pyHanko writes its own XMP packet in place of ours: plain text either way.
        Assert.StartsWith("<?xpacket begin=", Metadata(doc));
    }

    [Fact]
    public void Without_a_certificate_it_says_one_is_needed()
    {
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("clave_publica_aes_256.pdf"), password: "usuario"));
        Assert.Contains("certificates", e.Message);
    }

    [Theory]
    [InlineData("rc4_40")]
    [InlineData("aes_256")]
    public void A_certificate_that_is_not_a_recipient_does_not_open_it(string name)
    {
        using var other = Certificate("otro");
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture($"clave_publica_{name}.pdf"), other));
        Assert.Contains("does not open", e.Message);
    }

    [Fact]
    public void The_right_certificate_without_its_private_key_does_not_open_it()
    {
        using var publicOnly = X509CertificateLoader.LoadCertificateFromFile(FixturePath("clave_publica_rsa.crt"));
        Assert.False(publicOnly.HasPrivateKey);
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("clave_publica_aes_256.pdf"), publicOnly));
        Assert.Contains("does not open", e.Message);
    }

    [Theory]
    [InlineData("ec", "ec")]             // P-256: X9.63 with SHA-256, AES-128 key wrap, AESV3 file
    [InlineData("ec_p384", "ec_p384")]   // P-384: SHA-384, AES-192 key wrap
    [InlineData("ec_p521", "ec_p521")]   // P-521: SHA-512, AES-256 key wrap
    [InlineData("ec_aes_128", "ec")]     // the same agreement in an AESV2 file
    [InlineData("ec_rsa", "ec")]         // one envelope with key agreement and key transport: either opens it
    [InlineData("ec_rsa", "rsa")]
    public void Elliptic_curve_recipients_open_with_their_certificate(string file, string certificate)
    {
        using var key = Certificate(certificate);
        var doc = Engine.Open(Fixture($"clave_publica_{file}.pdf"), key);
        Assert.Equal("Prueba cifrada", Title(doc));
        Assert.Contains("0.2 0.4 0.6 rg", Contents(doc));
        Assert.StartsWith("<?xpacket begin=", Metadata(doc));
    }

    [Theory]
    [InlineData("ec_p384")] // another curve
    [InlineData("aes_256")] // only an RSA recipient
    public void An_elliptic_curve_certificate_that_is_not_a_recipient_does_not_open_it(string file)
    {
        using var curve = Certificate("ec");
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture($"clave_publica_{file}.pdf"), curve));
        Assert.Contains("does not open", e.Message);
    }

    [Fact]
    public void An_elliptic_curve_certificate_without_its_private_key_does_not_open_it()
    {
        using var publicOnly = X509CertificateLoader.LoadCertificateFromFile(FixturePath("clave_publica_ec.crt"));
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("clave_publica_ec.pdf"), publicOnly));
        Assert.Contains("does not open", e.Message);
    }

    [Theory]
    [InlineData("x25519")] // RFC 8418: X25519, X9.63 with SHA-256, AES-128 key wrap
    [InlineData("x448")]   // X448, SHA-512, AES-256 key wrap
    [InlineData("ec")]     // the key apart works for the other kinds too
    [InlineData("rsa")]
    public void A_private_key_given_apart_in_pkcs8_opens_the_file(string name)
    {
        using var certificate = PublicCertificate(name);
        byte[] pkcs8 = Pkcs8(name), copy = [.. pkcs8];
        string file = name == "rsa" ? "aes_256" : name;
        var doc = Engine.Open(Fixture($"clave_publica_{file}.pdf"), certificate, pkcs8);
        Assert.Equal("Prueba cifrada", Title(doc));
        Assert.Contains("0.2 0.4 0.6 rg", Contents(doc));
        Assert.Equal(copy, pkcs8); // the caller's array is only read
    }

    [Theory]
    [InlineData("x25519", "x448")]   // another kind of key
    [InlineData("ec", "ec_p384")]    // another curve
    [InlineData("rsa", "otro")]      // another RSA key: it would not open the file, and is refused before
    [InlineData("x25519", "ec")]
    public void A_private_key_that_is_not_the_one_of_the_certificate_is_refused(string name, string key)
    {
        using var certificate = PublicCertificate(name);
        string file = name == "rsa" ? "aes_256" : name;
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture($"clave_publica_{file}.pdf"), certificate, Pkcs8(key)));
        Assert.Equal("the private key does not open the file: it is not the key of the certificate", e.Message);
    }

    [Fact]
    public void Bytes_that_are_not_pkcs8_are_refused_like_a_wrong_key()
    {
        using var certificate = PublicCertificate("x25519");
        byte[] x25519 = Pkcs8("x25519");
        foreach (var bad in new[] { Array.Empty<byte>(), "hola"u8.ToArray(), x25519[..^1], x25519[..20] })
        {
            var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("clave_publica_x25519.pdf"), certificate, bad));
            Assert.Contains("not the key of the certificate", e.Message);
        }
    }

    [Theory]
    [InlineData("x25519")]
    [InlineData("x448")]
    public void An_x25519_or_x448_certificate_without_its_key_says_where_the_key_goes(string name)
    {
        // .NET cannot load an X25519 or X448 private key into a certificate, so the certificate goes alone.
        using var certificate = PublicCertificate(name);
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture($"clave_publica_{name}.pdf"), certificate));
        Assert.Contains("PrivateKeyPkcs8", e.Message);
    }

    [Fact]
    public void An_x25519_key_that_is_not_a_recipient_does_not_open_the_file()
    {
        // The X448 file has only an X448 recipient: the X25519 certificate and its own key are not among them.
        using var certificate = PublicCertificate("x25519");
        var e = Assert.Throws<PdfEncryptionException>(() =>
            Engine.Open(Fixture("clave_publica_x448.pdf"), certificate, Pkcs8("x25519")));
        Assert.Contains("does not open", e.Message);
    }

    private static X509Certificate2 PublicCertificate(string name) =>
        X509CertificateLoader.LoadCertificateFromFile(FixturePath($"clave_publica_{name}.crt"));

    /// <summary>The key file in DER, the way the documentation of PrivateKeyPkcs8 shows.</summary>
    private static byte[] Pkcs8(string name)
    {
        string pem = File.ReadAllText(FixturePath($"clave_publica_{name}.key"));
        return Convert.FromBase64String(pem[PemEncoding.Find(pem).Base64Data]);
    }

    [Fact]
    public void Aes_key_unwrap_matches_rfc_3394_and_refuses_a_changed_key()
    {
        // RFC 3394, 4.1: 128-bit key data with a 128-bit KEK.
        var kek = Convert.FromHexString("000102030405060708090A0B0C0D0E0F");
        var wrapped = Convert.FromHexString("1FA68B0A8112B447AEF34BD8FB5A7B829D3E862371D2CFE5");
        Assert.Equal(Convert.FromHexString("00112233445566778899AABBCCDDEEFF"), PublicKeySecurity.AesKeyUnwrap(kek, wrapped));
        // RFC 3394, 4.6: 256-bit key data with a 256-bit KEK.
        var kek256 = Convert.FromHexString("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F");
        var wrapped256 = Convert.FromHexString(
            "28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21");
        Assert.Equal(Convert.FromHexString("00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F"),
            PublicKeySecurity.AesKeyUnwrap(kek256, wrapped256));
        Assert.Equal(wrapped, AesKeyWrap(kek, Convert.FromHexString("00112233445566778899AABBCCDDEEFF"))); // the wrap of the tests
        wrapped[5] ^= 1;
        Assert.Null(PublicKeySecurity.AesKeyUnwrap(kek, wrapped));
    }

    [Fact]
    public void The_x963_derivation_runs_the_counter_past_one_hash()
    {
        // Two blocks of SHA-1 for 32 bytes: Hash(Z || 00000001 || info) then Hash(Z || 00000002 || info).
        byte[] z = [1, 2, 3], info = [9, 9];
        var first = SHA1.HashData([.. z, 0, 0, 0, 1, .. info]);
        var second = SHA1.HashData([.. z, 0, 0, 0, 2, .. info]);
        Assert.Equal([.. first, .. second[..12]], PublicKeySecurity.X963(z, info, HashAlgorithmName.SHA1, 32));
    }

    [Fact]
    public void A_certificate_does_not_get_in_the_way_of_a_password_file()
    {
        using var certificate = Certificate("rsa");
        Assert.Equal("Prueba cifrada", Title(Engine.Open(Fixture("cifrado_aes_256.pdf"), certificate)));
    }

    // ---------------------------------------------------------------- envelopes made by System.Security.Cryptography.Pkcs

    public static TheoryData<string, int> ContentAlgorithms => new()
    {
        { "2.16.840.1.101.3.4.1.2", 0 },  // AES-128-CBC
        { "2.16.840.1.101.3.4.1.22", 0 }, // AES-192-CBC
        { "2.16.840.1.101.3.4.1.42", 0 }, // AES-256-CBC
        { "1.2.840.113549.3.7", 0 },      // DES-EDE3-CBC
        { "1.3.14.3.2.7", 0 },            // DES-CBC
        { "1.2.840.113549.3.2", 128 },    // RC2-CBC, 128 bits
    };

    [Theory]
    [MemberData(nameof(ContentAlgorithms))]
    public void Every_content_cipher_of_the_envelope_opens(string oid, int keyLength)
    {
        using var certificate = NewCertificate("contenido");
        var recipient = new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, certificate);
        var envelope = Envelope(Seed, recipient, keyLength == 0 ? new AlgorithmIdentifier(new Oid(oid)) : new AlgorithmIdentifier(new Oid(oid), keyLength));
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), certificate)));
    }

    [Theory]
    [InlineData("SHA1")]
    [InlineData("SHA256")]
    [InlineData("SHA384")]
    [InlineData("SHA512")]
    public void Oaep_with_any_hash_opens(string hash)
    {
        using var certificate = NewCertificate("oaep");
        var padding = RSAEncryptionPadding.CreateOaep(new HashAlgorithmName(hash));
        var envelope = Envelope(Seed, new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, certificate, padding));
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), certificate)));
    }

    [Fact]
    public void A_recipient_named_by_its_subject_key_identifier_opens()
    {
        using var certificate = NewCertificate("ski");
        var envelope = Envelope(Seed, new CmsRecipient(SubjectIdentifierType.SubjectKeyIdentifier, certificate));
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), certificate)));
    }

    [Fact]
    public void The_key_hashes_every_recipients_string_not_only_the_one_that_opens()
    {
        // Two envelopes for two certificates. Both open the file, because the key is the hash of the seed and both
        // strings, in order. A key made from the matching string alone would garble the title.
        using var first = NewCertificate("primero");
        using var second = NewCertificate("segundo");
        byte[][] envelopes =
        [
            Envelope(Seed, new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, first)),
            Envelope(Seed, new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, second)),
        ];
        var file = PubSecFile(envelopes);
        Assert.Equal("Hola", Title(Engine.Open(file, first)));
        Assert.Equal("Hola", Title(Engine.Open(file, second)));
    }

    [Fact]
    public void One_envelope_for_several_certificates_opens_with_each()
    {
        using var first = NewCertificate("uno");
        using var second = NewCertificate("dos");
        var envelope = Envelope(Seed, new CmsRecipientCollection
        {
            new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, first),
            new CmsRecipient(SubjectIdentifierType.SubjectKeyIdentifier, second),
        });
        var file = PubSecFile([envelope]);
        Assert.Equal("Hola", Title(Engine.Open(file, first)));
        Assert.Equal("Hola", Title(Engine.Open(file, second)));
    }

    [Fact]
    public void A_certificate_with_the_same_name_but_another_key_does_not_open_it()
    {
        using var certificate = NewCertificate("gemelo");
        using var twin = NewCertificate("gemelo");
        var file = PubSecFile([Envelope(Seed, new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, certificate))]);
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(file, twin));
        Assert.Contains("does not open", e.Message);
    }

    [Fact]
    public void A_cut_envelope_is_an_error()
    {
        using var certificate = NewCertificate("roto");
        var envelope = Envelope(Seed, new CmsRecipient(SubjectIdentifierType.IssuerAndSerialNumber, certificate));
        Assert.Throws<PdfEncryptionException>(() => Engine.Open(PubSecFile([envelope[..40]]), certificate));
        Assert.Throws<PdfEncryptionException>(() => Engine.Open(PubSecFile([envelope[..^20]]), certificate));
    }

    // ---------------------------------------------------------------- key agreement envelopes written here

    public static TheoryData<string> Curves => ["nistP256", "nistP384", "nistP521"];

    [Theory]
    [MemberData(nameof(Curves))]
    public void A_compressed_point_gives_back_its_y(string name)
    {
        // A point of the curve, compressed to X and the parity of Y, comes back whole. An X that is not on the curve
        // gives nothing: about half of them are not, so some of the first twenty X are refused.
        using var key = ECDiffieHellman.Create(ECCurve.CreateFromFriendlyName(name));
        var point = key.ExportParameters(false).Q;
        var curve = key.ExportExplicitParameters(false).Curve;
        Assert.Equal(point.Y, PublicKeySecurity.Decompress(curve, point.X!, (point.Y![^1] & 1) == 1));
        int refused = 0;
        for (int x = 1; x <= 20; x++)
        {
            var bytes = new byte[point.X!.Length];
            bytes[^1] = (byte)x;
            if (PublicKeySecurity.Decompress(curve, bytes, oddY: false) is not { } y) { refused++; continue; }
            Assert.Equal(0, y[^1] & 1);
            // .NET checks that the point is on the curve when it takes it
            using var _ = ECDiffieHellman.Create(new ECParameters { Curve = key.ExportParameters(false).Curve, Q = new ECPoint { X = bytes, Y = y } });
        }
        Assert.InRange(refused, 1, 19);
    }

    [Theory]
    [MemberData(nameof(Curves))]
    public void An_ephemeral_key_in_a_compressed_point_opens(string name)
    {
        using var recipient = NewEcCertificate("comprimido", ECCurve.CreateFromFriendlyName(name), out _);
        using var writer = ECDiffieHellman.Create(ECCurve.CreateFromFriendlyName(name));
        var q = writer.ExportParameters(false).Q;
        byte[] compressed = [(byte)(2 | (q.Y![^1] & 1)), .. q.X!];
        var envelope = KeyAgreeEnvelope(recipient, EcSecret(writer, recipient), w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.2.840.10045.2.1");
                    w.WriteEncodedValue(recipient.PublicKey.EncodedParameters!.RawData);
                }
                w.WriteBitString(compressed);
            }
        });
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), recipient)));
    }

    [Theory]
    [MemberData(nameof(Curves))]
    public void A_damaged_point_off_the_curve_is_an_encryption_error(string name)
    {
        // On Windows .NET throws PlatformNotSupportedException for a point that is not on the curve.
        using var recipient = NewEcCertificate("roto", ECCurve.CreateFromFriendlyName(name), out _);
        using var writer = ECDiffieHellman.Create(ECCurve.CreateFromFriendlyName(name));
        var q = writer.ExportParameters(false).Q;
        byte[] damaged = [0x04, .. q.X!, .. q.Y!];
        damaged[^1] ^= 0x01;
        var envelope = KeyAgreeEnvelope(recipient, EcSecret(writer, recipient), w =>
        {
            using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.2.840.10045.2.1");
                    w.WriteEncodedValue(recipient.PublicKey.EncodedParameters!.RawData);
                }
                w.WriteBitString(damaged);
            }
        });
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(PubSecFile([envelope]), recipient));
        Assert.Contains("does not open", e.Message);
    }

    [Theory]
    [InlineData(false)] // the writer's certificate named by issuer and serial number
    [InlineData(true)]  // by its subject key identifier
    public void A_writer_with_a_static_key_opens_with_its_certificate_in_the_envelope(bool byKeyIdentifier)
    {
        var curve = ECCurve.NamedCurves.nistP256;
        using var recipient = NewEcCertificate("destino", curve, out _);
        using var writerCertificate = NewEcCertificate("emisor", curve, out var writerKey);
        using var writer = ECDiffieHellman.Create(writerKey);
        var envelope = KeyAgreeEnvelope(recipient, EcSecret(writer, recipient),
            w => WriteCertificateId(w, writerCertificate, byKeyIdentifier), writerCertificate);
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), recipient)));
    }

    [Fact]
    public void A_writer_with_a_static_key_whose_certificate_is_missing_is_named_in_the_error()
    {
        var curve = ECCurve.NamedCurves.nistP256;
        using var recipient = NewEcCertificate("destino", curve, out _);
        using var writerCertificate = NewEcCertificate("emisor", curve, out var writerKey);
        using var writer = ECDiffieHellman.Create(writerKey);
        using var other = NewEcCertificate("otro", curve, out _);
        // Another certificate in the envelope, not the writer's
        var envelope = KeyAgreeEnvelope(recipient, EcSecret(writer, recipient),
            w => WriteCertificateId(w, writerCertificate, byKeyIdentifier: false), other);
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(PubSecFile([envelope]), recipient));
        Assert.Contains("static key whose certificate is not in the file", e.Message);
    }

    [Fact]
    public void A_writer_with_a_static_x25519_key_opens()
    {
        using var recipient = PublicCertificate("x25519");
        byte[] writerKey = RandomNumberGenerator.GetBytes(32);
        // A certificate for the writer's X25519 key, signed by an RSA key: .NET cannot sign with X25519.
        using var issuer = RSA.Create(2048);
        var request = new CertificateRequest(new X500DistinguishedName("CN=MotorPdf prueba emisor x25519"),
            new PublicKey(new Oid("1.3.101.110"), null, new AsnEncodedData(Montgomery.PublicKey(writerKey))),
            HashAlgorithmName.SHA256);
        using var writerCertificate = request.Create(new X500DistinguishedName("CN=MotorPdf prueba emisora"),
            X509SignatureGenerator.CreateForRSA(issuer, RSASignaturePadding.Pkcs1),
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30), [1, 2, 3]);
        var secret = Montgomery.X25519(writerKey, recipient.PublicKey.EncodedKeyValue.RawData);
        var envelope = KeyAgreeEnvelope(recipient, secret,
            w => WriteCertificateId(w, writerCertificate, byKeyIdentifier: false), writerCertificate);
        Assert.Equal("Hola", Title(Engine.Open(PubSecFile([envelope]), recipient, Pkcs8("x25519"))));
    }

    /// <summary>
    /// An EC certificate with its private key, and that key to agree with. Its key usage has digitalSignature as well,
    /// or .NET does not see an ECDsa key in it and will not make the certificate.
    /// </summary>
    private static X509Certificate2 NewEcCertificate(string name, ECCurve curve, out ECParameters key)
    {
        using var ecdsa = ECDsa.Create(curve);
        key = ecdsa.ExportParameters(includePrivateParameters: true);
        var request = new CertificateRequest($"CN=MotorPdf prueba {name}", ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyAgreement | X509KeyUsageFlags.DigitalSignature, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    private static byte[] EcSecret(ECDiffieHellman writer, X509Certificate2 recipient)
    {
        using var recipientKey = recipient.GetECDiffieHellmanPublicKey()!;
        return writer.DeriveRawSecretAgreement(recipientKey.PublicKey);
    }

    /// <summary>The originator as the writer's certificate: IssuerAndSerialNumber or [0] SubjectKeyIdentifier.</summary>
    private static void WriteCertificateId(AsnWriter w, X509Certificate2 certificate, bool byKeyIdentifier)
    {
        if (byKeyIdentifier)
        {
            var ski = certificate.Extensions.OfType<X509SubjectKeyIdentifierExtension>().Single();
            w.WriteOctetString(ski.SubjectKeyIdentifierBytes.Span, new Asn1Tag(TagClass.ContextSpecific, 0));
            return;
        }
        WriteIssuerAndSerial(w, certificate);
    }

    private static void WriteIssuerAndSerial(AsnWriter w, X509Certificate2 certificate)
    {
        using (w.PushSequence())
        {
            w.WriteEncodedValue(certificate.IssuerName.RawData);
            w.WriteInteger(certificate.SerialNumberBytes.Span);
        }
    }

    /// <summary>
    /// A CMS enveloped-data with one KeyAgreeRecipientInfo for <paramref name="recipient"/> (RFC 5652 and RFC 5753),
    /// written field by field: dhSinglePass-stdDH-sha256kdf with AES-128 key wrap, the seed in AES-256-CBC.
    /// <paramref name="secret"/> is the agreement the writer worked out, <paramref name="originator"/> writes what goes
    /// inside originator [0], and <paramref name="certificate"/>, when given, goes in originatorInfo.
    /// </summary>
    private static byte[] KeyAgreeEnvelope(X509Certificate2 recipient, byte[] secret, Action<AsnWriter> originator,
        X509Certificate2? certificate = null)
    {
        var wrap = new AsnWriter(AsnEncodingRules.DER);
        using (wrap.PushSequence()) wrap.WriteObjectIdentifier("2.16.840.1.101.3.4.1.5"); // id-aes128-wrap
        var sharedInfo = new AsnWriter(AsnEncodingRules.DER);
        using (sharedInfo.PushSequence())
        {
            sharedInfo.WriteEncodedValue(wrap.Encode());
            using (sharedInfo.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 2, isConstructed: true)))
                sharedInfo.WriteOctetString([0, 0, 0, 128]);
        }
        var kek = PublicKeySecurity.X963(secret, sharedInfo.Encode(), HashAlgorithmName.SHA256, 16);
        byte[] contentKey = RandomNumberGenerator.GetBytes(32), iv = RandomNumberGenerator.GetBytes(16);
        using var aes = Aes.Create();
        aes.Key = contentKey;
        var encrypted = aes.EncryptCbc(Seed, iv, PaddingMode.PKCS7);

        var w = new AsnWriter(AsnEncodingRules.DER);
        var context0 = new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.3"); // envelopedData
            using (w.PushSequence(context0))
            using (w.PushSequence())
            {
                w.WriteInteger(2);
                if (certificate is not null)
                {
                    using (w.PushSequence(context0)) // originatorInfo
                    using (w.PushSetOf(context0))    // certs
                        w.WriteEncodedValue(certificate.RawData);
                }
                using (w.PushSetOf())
                using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true))) // kari
                {
                    w.WriteInteger(3);
                    using (w.PushSequence(context0)) originator(w);
                    using (w.PushSequence())
                    {
                        w.WriteObjectIdentifier("1.3.132.1.11.1"); // dhSinglePass-stdDH-sha256kdf-scheme
                        w.WriteEncodedValue(wrap.Encode());
                    }
                    using (w.PushSequence())
                    using (w.PushSequence())
                    {
                        WriteIssuerAndSerial(w, recipient);
                        w.WriteOctetString(AesKeyWrap(kek, contentKey));
                    }
                }
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier("1.2.840.113549.1.7.1"); // data
                    using (w.PushSequence())
                    {
                        w.WriteObjectIdentifier("2.16.840.1.101.3.4.1.42"); // aes256-CBC
                        w.WriteOctetString(iv);
                    }
                    w.WriteOctetString(encrypted, new Asn1Tag(TagClass.ContextSpecific, 0));
                }
            }
        }
        return w.Encode();
    }

    /// <summary>AES key wrap (RFC 3394, 2.2.1), for the envelopes of the tests.</summary>
    private static byte[] AesKeyWrap(byte[] kek, byte[] key)
    {
        int n = key.Length / 8;
        byte[] a = [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6], r = [.. key];
        using var aes = Aes.Create();
        aes.Key = kek;
        var block = new byte[16];
        for (int j = 0; j <= 5; j++)
        {
            for (int i = 1; i <= n; i++)
            {
                a.CopyTo(block, 0);
                Array.Copy(r, (i - 1) * 8, block, 8, 8);
                var b = aes.EncryptEcb(block, PaddingMode.None);
                long t = (long)n * j + i;
                for (int k = 0; k < 8; k++) a[k] = (byte)(b[k] ^ (byte)(t >> (8 * (7 - k))));
                Array.Copy(b, 8, r, (i - 1) * 8, 8);
            }
        }
        return [.. a, .. r];
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The 20-byte seed and 4 bytes of permissions that each envelope holds.</summary>
    private static readonly byte[] Seed = [.. Enumerable.Range(1, 20).Select(i => (byte)(i * 11)), 0xFF, 0xFF, 0xFF, 0xFC];

    private static byte[] Envelope(byte[] content, CmsRecipient recipient, AlgorithmIdentifier? algorithm = null) =>
        Envelope(content, new CmsRecipientCollection(recipient), algorithm);

    private static byte[] Envelope(byte[] content, CmsRecipientCollection recipients, AlgorithmIdentifier? algorithm = null)
    {
        var cms = new EnvelopedCms(new ContentInfo(content), algorithm ?? new AlgorithmIdentifier(new Oid("2.16.840.1.101.3.4.1.42")));
        cms.Encrypt(recipients);
        return cms.Encode();
    }

    private static X509Certificate2 NewCertificate(string name)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=MotorPdf prueba {name}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyEncipherment, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>
    /// A file encrypted with AESV3 for the envelopes given, built here with the algorithm of 7.6.5.3: the file key is
    /// SHA-256 of the seed and every /Recipients string.
    /// </summary>
    private static byte[] PubSecFile(byte[][] recipients)
    {
        byte[] key = SHA256.HashData([.. Seed[..20], .. recipients.SelectMany(r => r)]);
        byte[] Encrypt(byte[] plain)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            byte[] iv = [.. Enumerable.Range(0, 16).Select(i => (byte)(100 + i))];
            return [.. iv, .. aes.EncryptCbc(plain, iv, PaddingMode.PKCS7)];
        }
        static string Hex(byte[] b) => "<" + Convert.ToHexString(b) + ">";

        byte[] content = Encrypt(TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f"));
        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 20 20] /Contents 4 0 R >>");
        pdf.Stream(4, $"<< /Length {content.Length} >>", content);
        pdf.Object(5, $"<< /Title {Hex(Encrypt("Hola"u8.ToArray()))} >>");
        pdf.Object(6, "<< /Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s5 /V 5 /Length 256"
            + $" /CF << /DefaultCryptFilter << /CFM /AESV3 /AuthEvent /DocOpen /Recipients [{string.Join(" ", recipients.Select(Hex))}] >> >>"
            + " /StmF /DefaultCryptFilter /StrF /DefaultCryptFilter >>");
        pdf.ClassicXref("<< /Size 7 /Root 1 0 R /Info 5 0 R /Encrypt 6 0 R /ID [<0102030405060708> <0102030405060708>] >>");
        return pdf.ToArray();
    }

    private static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);

    private static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));

    /// <summary>A certificate of tools/fixtures/clave_publica.py with its private key.</summary>
    private static X509Certificate2 Certificate(string name) =>
        X509Certificate2.CreateFromPemFile(FixturePath($"clave_publica_{name}.crt"), FixturePath($"clave_publica_{name}.key"));

    private static string Contents(ParsedDocument doc)
    {
        var contents = doc.Pages[0].Dictionary.Get(doc.File, "Contents");
        if (contents is PdfArray list) contents = doc.File.Resolve(Assert.Single(list.Items));
        return Encoding.Latin1.GetString(doc.File.DecodeStream(Assert.IsType<PdfStream>(contents)));
    }

    private static string Metadata(ParsedDocument doc)
    {
        var root = Assert.IsType<PdfDictionary>(doc.File.Root);
        var stream = Assert.IsType<PdfStream>(root.Get(doc.File, "Metadata"));
        return Encoding.Latin1.GetString(doc.File.DecodeStream(stream));
    }

    private static string Title(ParsedDocument doc)
    {
        var info = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Info")));
        return Encoding.Latin1.GetString(Assert.IsType<PdfString>(info.Get(doc.File, "Title")).Bytes.Span);
    }
}
