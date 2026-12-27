using System.Security.Cryptography;
using System.Text;

namespace MotorPdf.Core.Tests;

/// <summary>
/// Files where only the embedded files are encrypted: /StmF and /StrF are Identity and /EFF names a crypt filter.
/// The document opens without the password, whatever /AuthEvent says, and an embedded file that needs the key is
/// locked: reading it throws, it is never read as empty.
/// </summary>
public class EmbeddedFileEncryptionTests
{
    private const string Password = "abrir";
    private static readonly byte[] Attached = "attachment text"u8.ToArray();

    [Theory]
    [InlineData("EFOpen")]
    [InlineData("DocOpen")]
    [InlineData(null)]
    public void Opens_and_draws_without_the_password(string? authEvent)
    {
        var doc = Open(File(authEvent: authEvent), password: null);
        Assert.True(doc.File.IsEncrypted);
        Assert.Equal("Hello", Title(doc));
        var device = new RecordingDevice(20, 20);
        PageRenderer.Render(doc, doc.Pages[0], device);
        Assert.Single(device.Fills);
    }

    [Theory]
    [InlineData("EFOpen")]
    [InlineData("DocOpen")]
    public void A_locked_embedded_file_throws_instead_of_reading_as_empty(string authEvent)
    {
        var doc = Open(File(authEvent: authEvent), password: null);
        var e = Assert.Throws<PdfEncryptionException>(() => doc.File.DecodeStream(Attachment(doc)));
        Assert.Contains("password", e.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void An_empty_embedded_file_is_not_locked()
    {
        // The file opened without the key, but this embedded file is stored without encryption (/Filter [/Crypt]
        // with the Identity filter): it reads as what it is, empty.
        var doc = Open(File(emptyIdentityAttachment: true), password: null);
        Assert.Empty(doc.File.DecodeStream(Attachment(doc)));
    }

    [Fact]
    public void With_the_password_the_embedded_file_is_decrypted()
    {
        var doc = Open(File(), Password);
        Assert.Equal(Attached, doc.File.DecodeStream(Attachment(doc)));
        Assert.Equal("Hello", Title(doc));
    }

    [Fact]
    public void A_wrong_password_still_opens_the_document_and_leaves_the_file_locked()
    {
        var doc = Open(File(), "otra");
        Assert.Throws<PdfEncryptionException>(() => doc.File.DecodeStream(Attachment(doc)));
    }

    [Fact]
    public void Encrypted_streams_still_need_the_password()
    {
        Assert.Throws<PdfEncryptionException>(() => Open(File(streamFilter: "StdCF"), password: null));
        var doc = Open(File(streamFilter: "StdCF"), Password);
        Assert.Equal(Attached, doc.File.DecodeStream(Attachment(doc)));
    }

    [Fact]
    public void Encrypted_strings_still_need_the_password()
    {
        Assert.Throws<PdfEncryptionException>(() => Open(File(stringFilter: "StdCF"), password: null));
    }

    [Fact]
    public void Without_EFF_embedded_files_follow_StmF_so_Identity_leaves_them_plain()
    {
        var doc = Open(File(embeddedFilter: null), password: null);
        Assert.Equal(Attached, doc.File.DecodeStream(Attachment(doc)));
        var device = new RecordingDevice(20, 20);
        PageRenderer.Render(doc, doc.Pages[0], device);
        Assert.Single(device.Fills);
    }

    [Fact]
    public void A_certificate_file_opens_without_the_certificate_and_locks_the_embedded_file()
    {
        var doc = Open(File(publicKey: true), password: null);
        Assert.Equal("Hello", Title(doc));
        Assert.Throws<PdfEncryptionException>(() => doc.File.DecodeStream(Attachment(doc)));
    }

    [Fact]
    public void A_certificate_file_with_encrypted_streams_still_needs_the_certificate()
    {
        Assert.Throws<PdfEncryptionException>(() => Open(File(publicKey: true, streamFilter: "DefaultCryptFilter"), password: null));
    }

    // ---------------------------------------------------------------- helpers

    private static ParsedDocument Open(byte[] data, string? password) => ParsedDocument.Open(data, new EngineParts
    {
        Filters = [new TestFlate()],
        ImageCodecs = [],
        Fonts = new FakeFonts(),
        Graphics = new FakeGraphics(),
        Limits = DecodeLimits.Default,
    }, password);

    private static PdfStream Attachment(ParsedDocument doc) => Assert.IsType<PdfStream>(doc.File.Resolve(new PdfReference(9, 0)));

    private static string Title(ParsedDocument doc)
    {
        var info = Assert.IsType<PdfDictionary>(doc.File.Resolve(doc.File.Trailer.GetRaw("Info")));
        return Encoding.Latin1.GetString(Assert.IsType<PdfString>(info.Get(doc.File, "Title")).Bytes.Span);
    }

    /// <summary>
    /// An AES-256 file (revision 5, ISO 32000-2 7.6.4.4) with the user password <see cref="Password"/> and an embedded
    /// file, object 9. Built here with the .NET AES and SHA-256, separately from the reader code. With
    /// <paramref name="publicKey"/> the handler is Adobe.PubSec (AESV2) and the recipients are not readable by anyone.
    /// </summary>
    private static byte[] File(string? authEvent = "EFOpen", string streamFilter = "Identity", string stringFilter = "Identity",
        string? embeddedFilter = "", bool publicKey = false, bool emptyIdentityAttachment = false)
    {
        string filter = publicKey ? "DefaultCryptFilter" : "StdCF";
        embeddedFilter = embeddedFilter == "" ? filter : embeddedFilter;
        byte[] fileKey = Enumerable.Range(1, publicKey ? 16 : 32).Select(i => (byte)(i * 7)).ToArray();

        byte[] Encrypt(byte[] plain)
        {
            using var aes = Aes.Create();
            aes.Key = fileKey;
            byte[] iv = Enumerable.Range(0, 16).Select(i => (byte)(200 - i)).ToArray();
            return [.. iv, .. aes.EncryptCbc(plain, iv, PaddingMode.PKCS7)];
        }
        string hex(byte[] b) => "<" + Convert.ToHexString(b) + ">";
        bool Encrypted(string? name) => name == filter;

        byte[] content = TestPdf.Latin1("0 0 1 rg 0 0 10 10 re f");
        if (Encrypted(streamFilter)) content = Encrypt(content);
        byte[] title = "Hello"u8.ToArray();
        if (Encrypted(stringFilter)) title = Encrypt(title);
        // Without /EFF embedded files follow /StmF.
        byte[] attached = Encrypted(embeddedFilter ?? streamFilter) ? Encrypt(Attached) : Attached;

        var pdf = new TestPdf();
        pdf.Object(1, "<< /Type /Catalog /Pages 2 0 R /Names << /EmbeddedFiles << /Names [(attachment.txt) 8 0 R] >> >> >>");
        pdf.Object(2, "<< /Type /Pages /Kids [3 0 R] /Count 1 >>");
        pdf.Object(3, "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 20 20] /Contents 4 0 R >>");
        pdf.Stream(4, $"<< /Length {content.Length} >>", content);
        pdf.Object(6, $"<< /Title {hex(title)} >>");
        string events = authEvent is null ? "" : $" /AuthEvent /{authEvent}";
        string eff = embeddedFilter is null ? "" : $" /EFF /{embeddedFilter}";
        if (publicKey)
        {
            pdf.Object(7, "<< /Filter /Adobe.PubSec /SubFilter /adbe.pkcs7.s5 /V 4"
                + $" /CF << /{filter} << /CFM /AESV2{events} /Length 16 /Recipients [<3003020100>] >> >>"
                + $" /StmF /{streamFilter} /StrF /{stringFilter}{eff} >>");
        }
        else
        {
            byte[] userValidationSalt = "uvsalt01"u8.ToArray(), userKeySalt = "uksalt01"u8.ToArray();
            byte[] ownerValidationSalt = "ovsalt01"u8.ToArray(), ownerKeySalt = "oksalt01"u8.ToArray();
            byte[] user = Encoding.UTF8.GetBytes(Password), owner = "résumé"u8.ToArray();
            byte[] u = [.. SHA256.HashData([.. user, .. userValidationSalt]), .. userValidationSalt, .. userKeySalt];
            byte[] ue = AesNoIv(SHA256.HashData([.. user, .. userKeySalt]), fileKey);
            byte[] o = [.. SHA256.HashData([.. owner, .. ownerValidationSalt, .. u]), .. ownerValidationSalt, .. ownerKeySalt];
            byte[] oe = AesNoIv(SHA256.HashData([.. owner, .. ownerKeySalt, .. u]), fileKey);
            pdf.Object(7, "<< /Filter /Standard /V 5 /R 5 /Length 256 /P -4"
                + $" /CF << /{filter} << /CFM /AESV3{events} /Length 32 >> >> /StmF /{streamFilter} /StrF /{stringFilter}{eff}"
                + $" /O {hex(o)} /U {hex(u)} /OE {hex(oe)} /UE {hex(ue)} /Perms {hex(new byte[16])} >>");
        }
        pdf.Object(8, "<< /Type /Filespec /F (attachment.txt) /EF << /F 9 0 R >> >>");
        if (emptyIdentityAttachment)
            pdf.Stream(9, "<< /Type /EmbeddedFile /Filter [/Crypt] /DecodeParms [<< /Name /Identity >>] /Length 0 >>", []);
        else
            pdf.Stream(9, $"<< /Type /EmbeddedFile /Length {attached.Length} >>", attached);
        pdf.ClassicXref("<< /Size 10 /Root 1 0 R /Info 6 0 R /Encrypt 7 0 R /ID [<0102030405060708> <0102030405060708>] >>");
        return pdf.ToArray();
    }

    private static byte[] AesNoIv(byte[] key, byte[] data)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        return aes.EncryptCbc(data, new byte[16], PaddingMode.None);
    }
}
