using System.Security.Cryptography;
using System.Text;
using MotorPdf.Core.Security;

namespace MotorPdf.Core.Tests;

public class EncryptionTests
{
    // ---------------------------------------------------------------- files written by PyMuPDF (tools/fixtures/encryption.py)

    [Theory]
    [InlineData("encrypted_rc4_40.pdf")]   // V1 R2, 40-bit RC4
    [InlineData("encrypted_rc4_128.pdf")]  // V2 R3, 128-bit RC4
    [InlineData("encrypted_aes_128.pdf")]  // V4 R4, AESV2
    [InlineData("encrypted_aes_256.pdf")]  // V5 R6, AESV3
    public void Files_from_another_writer_open_with_the_empty_password(string name)
    {
        var doc = Engine.Open(Fixture(name));
        Assert.True(doc.File.IsEncrypted);
        var info = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Info")));
        var title = Assert.IsType<PdfString>(info.Get(doc.File, "Title"));
        Assert.Equal("Encrypted test", Encoding.Latin1.GetString(title.Bytes.Span));
        Assert.Contains(".2 .4 .6 rg f", Contents(doc));
    }

    [Fact]
    public void A_user_password_that_is_not_empty_is_reported_and_not_guessed()
    {
        var e = Assert.Throws<PdfEncryptionException>(() => Engine.Open(Fixture("encrypted_with_password.pdf")));
        Assert.Contains("password", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- passwords given by the caller

    [Theory]
    [InlineData("rc4_40", "user")]
    [InlineData("rc4_40", "owner")]
    [InlineData("rc4_128", "user")]
    [InlineData("rc4_128", "owner")]
    [InlineData("aes_128", "user")]
    [InlineData("aes_128", "owner")]
    [InlineData("aes_256", "user")]
    [InlineData("aes_256", "owner")]
    public void Files_open_with_the_user_or_the_owner_password(string method, string password)
    {
        var doc = Engine.Open(Fixture($"encrypted_passwords_{method}.pdf"), password);
        Assert.Equal("Encrypted test", Title(doc));
        Assert.Contains(".2 .4 .6 rg f", Contents(doc));
    }

    [Theory]
    [InlineData("rc4_40")]
    [InlineData("rc4_128")]
    [InlineData("aes_128")]
    [InlineData("aes_256")]
    public void A_wrong_password_is_reported(string method)
    {
        var data = Fixture($"encrypted_passwords_{method}.pdf");
        var wrong = Assert.Throws<PdfEncryptionException>(() => Engine.Open(data, "Usuario"));
        Assert.Contains("does not open", wrong.Message);
        var none = Assert.Throws<PdfEncryptionException>(() => Engine.Open(data, password: null));
        Assert.Contains("needs a password", none.Message);
    }

    [Fact]
    public void The_file_that_needed_a_password_opens_with_it() =>
        Assert.Equal("Encrypted test", Title(Engine.Open(Fixture("encrypted_with_password.pdf"), "secret")));

    [Theory]
    [InlineData("café")]
    [InlineData("résumé")] // the owner password
    public void Aes_256_passwords_are_utf_8(string password)
    {
        var doc = Engine.Open(Fixture("encrypted_utf8_aes_256.pdf"), password);
        Assert.Equal("Encrypted test", Title(doc));
    }

    [Fact]
    public void Revision_5_opens_with_the_owner_password()
    {
        var doc = Engine.Open(Aes256File(revision: 5), "résumé");
        Assert.Equal("Hello", Title(doc));
    }

    [Fact]
    public void A_wrong_password_still_falls_back_to_the_empty_one()
    {
        // The user password of these files is empty: any password the caller gives must not lock them.
        Assert.Equal("Hello", Title(Engine.Open(Aes256File(revision: 5), "nothing")));
        Assert.Equal("Encrypted test", Title(Engine.Open(Fixture("encrypted_rc4_128.pdf"), "nothing")));
    }

    [Fact]
    public void The_encrypt_dictionary_itself_is_not_decrypted()
    {
        var bytes = Fixture("encrypted_rc4_128.pdf");
        var doc = Engine.Open(bytes);
        var encrypt = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Encrypt")));
        var u = Assert.IsType<PdfString>(encrypt.Get(doc.File, "U"));
        Assert.Equal(32, u.Bytes.Length);
        // /U is checked when opening, so if it had been "decrypted" the file would not have opened at all.
        // Opening it again through the cache must still give the raw /O and /U.
        var again = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Encrypt")));
        Assert.Equal(u.Bytes.ToArray(), Assert.IsType<PdfString>(again.Get(doc.File, "U")).Bytes.ToArray());
    }

    // ---------------------------------------------------------------- files built here (revision 5 and the per-stream rules)

    [Fact]
    public void Revision_5_uses_plain_SHA_256()
    {
        var doc = Engine.Open(Aes256File(revision: 5));
        Assert.Equal("0 0 1 rg 0 0 10 10 re f", Contents(doc));
        Assert.Equal("Hello", Title(doc));
    }

    [Fact]
    public void Metadata_stays_plain_when_EncryptMetadata_is_false()
    {
        var doc = Engine.Open(Aes256File(revision: 5, encryptMetadata: false));
        Assert.Equal("0 0 1 rg 0 0 10 10 re f", Contents(doc));
        var metadata = Assert.IsType<PdfStream>(doc.File.Root!.Get(doc.File, "Metadata"));
        Assert.Equal("<x:xmpmeta/>", Encoding.Latin1.GetString(doc.File.DecodeStream(metadata)));
    }

    [Fact]
    public void Identity_StmF_leaves_streams_plain_and_still_decrypts_strings()
    {
        var doc = Engine.Open(Aes256File(revision: 5, streamFilter: "Identity"));
        Assert.Equal("0 0 1 rg 0 0 10 10 re f", Contents(doc));
        Assert.Equal("Hello", Title(doc));
    }

    [Fact]
    public void A_Crypt_filter_named_Identity_leaves_its_stream_plain()
    {
        var doc = Engine.Open(Aes256File(revision: 5, identityCryptFilterOnContents: true));
        Assert.Equal("0 0 1 rg 0 0 10 10 re f", Contents(doc));
    }

    [Fact]
    public void A_wrong_key_check_is_an_error_not_garbage()
    {
        var data = Aes256File(revision: 5);
        // Change one byte of the /U hash (it is written in hex after "/U <").
        int at = IndexOf(data, "/U <"u8) + 4;
        data[at] = data[at] == (byte)'0' ? (byte)'1' : (byte)'0';
        Assert.Throws<PdfEncryptionException>(() => Engine.Open(data));
    }

    [Fact]
    public void Rc4_matches_the_known_test_vector()
    {
        // "Key" / "Plaintext" -> BBF316E8D940AF0AD3, the usual published RC4 vector.
        var output = Rc4.Apply("Key"u8.ToArray(), "Plaintext"u8.ToArray());
        Assert.Equal(Convert.FromHexString("BBF316E8D940AF0AD3"), output);
    }

    // ---------------------------------------------------------------- helpers

    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    private static string Contents(ParsedDocument doc)
    {
        var contents = doc.Pages[0].Dictionary.Get(doc.File, "Contents");
        if (contents is PdfArray list) contents = doc.File.Resolve(Assert.Single(list.Items));
        return Encoding.Latin1.GetString(doc.File.DecodeStream(Assert.IsType<PdfStream>(contents)));
    }

    private static string Title(ParsedDocument doc)
    {
        var info = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Info")));
        return Encoding.Latin1.GetString(Assert.IsType<PdfString>(info.Get(doc.File, "Title")).Bytes.Span);
    }

    private static int IndexOf(byte[] data, ReadOnlySpan<byte> what) => data.AsSpan().IndexOf(what);

    /// <summary>
    /// An AES-256 file written with the algorithms of ISO 32000-2 7.6.4.4 for revision 5 (SHA-256 of password and salt),
    /// built here with the .NET AES and SHA-256, separately from the reader code.
    /// </summary>
    private static byte[] Aes256File(int revision, bool encryptMetadata = true, string streamFilter = "StdCF",
        bool identityCryptFilterOnContents = false)
    {
        Assert.Equal(5, revision);
        byte[] fileKey = Enumerable.Range(1, 32).Select(i => (byte)(i * 7)).ToArray();
        byte[] userValidationSalt = "uvsalt01"u8.ToArray(), userKeySalt = "uksalt01"u8.ToArray();
        byte[] ownerValidationSalt = "ovsalt01"u8.ToArray(), ownerKeySalt = "oksalt01"u8.ToArray();
        byte[] ownerPassword = "résumé"u8.ToArray();

        byte[] u = [.. SHA256.HashData(userValidationSalt), .. userValidationSalt, .. userKeySalt];
        byte[] ue = AesNoIv(SHA256.HashData(userKeySalt), fileKey);
        byte[] o = [.. SHA256.HashData([.. ownerPassword, .. ownerValidationSalt, .. u]), .. ownerValidationSalt, .. ownerKeySalt];
        byte[] oe = AesNoIv(SHA256.HashData([.. ownerPassword, .. ownerKeySalt, .. u]), fileKey);

        byte[] Encrypt(byte[] plain)
        {
            using var aes = Aes.Create();
            aes.Key = fileKey;
            byte[] iv = Enumerable.Range(0, 16).Select(i => (byte)(200 - i)).ToArray();
            return [.. iv, .. aes.EncryptCbc(plain, iv, PaddingMode.PKCS7)];
        }

        byte[] content = TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f");
        byte[] metadata = TestPdf.Latin1("<x:xmpmeta/>");
        string hex(byte[] b) => "<" + Convert.ToHexString(b) + ">";

        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /Metadata 5 0 R >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 20 20] /Contents 4 0 R >>");
        if (identityCryptFilterOnContents)
            pdf.Stream(4, $"<< /Filter [/Crypt] /DecodeParms [<< /Type /CryptFilterDecodeParms /Name /Identity >>] /Length {content.Length} >>", content);
        else
        {
            byte[] data = streamFilter == "Identity" ? content : Encrypt(content);
            pdf.Stream(4, $"<< /Length {data.Length} >>", data);
        }
        byte[] meta = encryptMetadata ? Encrypt(metadata) : metadata;
        pdf.Stream(5, $"<< /Type /Metadata /Subtype /XML /Length {meta.Length} >>", meta);
        pdf.Object(6, $"<< /Title {hex(Encrypt("Hello"u8.ToArray()))} >>");
        pdf.Object(7, $"<< /Filter /Standard /V 5 /R {revision} /Length 256 /P -4 /EncryptMetadata {(encryptMetadata ? "true" : "false")}"
            + $" /CF << /StdCF << /CFM /AESV3 /AuthEvent /DocOpen /Length 32 >> >> /StmF /{streamFilter} /StrF /StdCF"
            + $" /O {hex(o)} /U {hex(u)} /OE {hex(oe)} /UE {hex(ue)} /Perms {hex(new byte[16])} >>");
        pdf.ClassicXref($"<< /Size 8 /Root 1 0 R /Info 6 0 R /Encrypt 7 0 R /ID [<0102030405060708> <0102030405060708>] >>");
        return pdf.ToArray();
    }

    private static byte[] AesNoIv(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], PaddingMode.None);
    }
}
