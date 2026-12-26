"""Writes the files encrypted for certificates of tests/MotorPdf.Core.Tests/Fixtures with pyHanko.

Each file has one 200x100 page filled with RGB (0.2, 0.4, 0.6), /Title "Prueba cifrada" in /Info and an XMP
metadata stream. They are written by another implementation on purpose: the reader is checked against it, not
against itself.

The certificates and their private keys are made here for these tests only and protect nothing. They are kept next
to the files (clave_publica_*.crt and .key), and made again only if they are missing. The file keys are random, so
every run writes different files that open the same way.

pyHanko 0.38.2 goes in a separate virtual environment (see DESCARGAS.md):

    VENV/bin/python -I tools/fixtures/clave_publica.py OUTPUT_FOLDER

VENV is the folder of that environment. On Windows its Python is VENV/Scripts/python.exe.
"""
import datetime
import os
import sys

from asn1crypto import x509 as asn1_x509
from cryptography import x509
from cryptography.hazmat.primitives import hashes, serialization
from cryptography.hazmat.primitives.asymmetric import ec, rsa, x448, x25519
from cryptography.x509.oid import NameOID
from pyhanko.pdf_utils import generic
from pyhanko.pdf_utils.crypt import SecurityHandlerVersion
from pyhanko.pdf_utils.crypt.pubkey import RecipientEncryptionPolicy
from pyhanko.pdf_utils.writer import PageObject, PdfFileWriter

CONTENT = b"0.2 0.4 0.6 rg 0 0 200 100 re f"
METADATA = b"<x:xmpmeta xmlns:x='adobe:ns:meta/'/>"


def certificate(out, name, key_factory, issuer=None):
    """
    A certificate for key encipherment, with its key in PKCS#8. Reused if it is already there. Self-signed, or
    signed by the key and name of another certificate of these (issuer, a name), for keys that cannot sign
    (X25519, X448). Returned as asn1crypto takes it, which is what pyHanko uses.
    """
    crt_path = os.path.join(out, f"clave_publica_{name}.crt")
    key_path = os.path.join(out, f"clave_publica_{name}.key")
    if os.path.exists(crt_path) and os.path.exists(key_path):
        with open(crt_path, "rb") as f:
            return as_asn1(x509.load_pem_x509_certificate(f.read()))
    key = key_factory()
    subject = x509.Name([x509.NameAttribute(NameOID.COMMON_NAME, f"MotorPdf prueba {name}")])
    issuer_name, signing_key = subject, key
    if issuer is not None:
        with open(os.path.join(out, f"clave_publica_{issuer}.crt"), "rb") as f:
            issuer_name = x509.load_pem_x509_certificate(f.read()).subject
        with open(os.path.join(out, f"clave_publica_{issuer}.key"), "rb") as f:
            signing_key = serialization.load_pem_private_key(f.read(), password=None)
    agreement = isinstance(key, (ec.EllipticCurvePrivateKey, x25519.X25519PrivateKey, x448.X448PrivateKey))
    start = datetime.datetime(2026, 1, 1, tzinfo=datetime.timezone.utc)
    usage = x509.KeyUsage(
        digital_signature=False, content_commitment=False, key_encipherment=True,  # pyHanko asks for it with EC too
        data_encipherment=False, key_agreement=agreement, key_cert_sign=False,
        crl_sign=False, encipher_only=False, decipher_only=False)
    cert = (x509.CertificateBuilder()
            .subject_name(subject).issuer_name(issuer_name)
            .public_key(key.public_key())
            .serial_number(x509.random_serial_number())
            .not_valid_before(start).not_valid_after(start + datetime.timedelta(days=36500))
            .add_extension(usage, critical=True)
            .add_extension(x509.SubjectKeyIdentifier.from_public_key(key.public_key()), critical=False)
            .sign(signing_key, hashes.SHA256()))
    with open(crt_path, "wb") as f:
        f.write(cert.public_bytes(serialization.Encoding.PEM))
    with open(key_path, "wb") as f:
        f.write(key.private_bytes(serialization.Encoding.PEM, serialization.PrivateFormat.PKCS8,
                                  serialization.NoEncryption()))
    return as_asn1(cert)


def as_asn1(cert):
    return asn1_x509.Certificate.load(cert.public_bytes(serialization.Encoding.DER))


def write(path, recipients, **options):
    w = PdfFileWriter()
    contents = w.add_object(generic.StreamObject(stream_data=CONTENT))
    w.insert_page(PageObject(contents=contents, media_box=[0, 0, 200, 100]))
    metadata = generic.StreamObject(
        {generic.pdf_name("/Type"): generic.pdf_name("/Metadata"), generic.pdf_name("/Subtype"): generic.pdf_name("/XML")},
        stream_data=METADATA)
    w.root[generic.pdf_name("/Metadata")] = w.add_object(metadata)
    w.set_info(generic.DictionaryObject({generic.pdf_name("/Title"): generic.TextStringObject("Prueba cifrada")}))
    w.encrypt_pubkey(recipients, **options)
    with open(path, "wb") as f:
        w.write(f)


def main(out):
    os.makedirs(out, exist_ok=True)
    rsa_key = lambda: rsa.generate_private_key(public_exponent=65537, key_size=2048)
    ours = certificate(out, "rsa", rsa_key)
    other = certificate(out, "otro", rsa_key)
    # Elliptic curves: pyHanko picks SHA-256 and AES-128 wrap for P-256, SHA-384 and AES-192 for P-384, and SHA-512
    # and AES-256 for P-521.
    curve = certificate(out, "ec", lambda: ec.generate_private_key(ec.SECP256R1()))
    p384 = certificate(out, "ec_p384", lambda: ec.generate_private_key(ec.SECP384R1()))
    p521 = certificate(out, "ec_p521", lambda: ec.generate_private_key(ec.SECP521R1()))
    # X25519 and X448 cannot sign their own certificate: the RSA one signs it. pyHanko picks SHA-256 and AES-128 wrap
    # for X25519 and SHA-512 and AES-256 for X448.
    montgomery = certificate(out, "x25519", x25519.X25519PrivateKey.generate, issuer="rsa")
    montgomery448 = certificate(out, "x448", x448.X448PrivateKey.generate, issuer="rsa")

    def name(n):
        return os.path.join(out, f"clave_publica_{n}.pdf")

    # adbe.pkcs7.s4: RC4 for everything and /Recipients in /Encrypt (versions 1 and 2).
    write(name("rc4_40"), [ours], version=SecurityHandlerVersion.RC4_40, use_crypt_filters=False)
    write(name("rc4_128"), [ours], version=SecurityHandlerVersion.RC4_LONGER_KEYS, keylen_bytes=16, use_crypt_filters=False)
    # adbe.pkcs7.s5: crypt filters with their own /Recipients (versions 4 and 5).
    write(name("rc4_128_cf"), [ours], version=SecurityHandlerVersion.RC4_OR_AES128, keylen_bytes=16, use_aes=False)
    write(name("aes_128"), [ours], version=SecurityHandlerVersion.RC4_OR_AES128, use_aes=True)
    write(name("aes_256"), [ours], pdf_mac=False)
    # An ISO 32004 MAC: the reader does not check it, but the file must still open.
    write(name("aes_256_mac"), [ours])
    write(name("oaep"), [ours], pdf_mac=False, policy=RecipientEncryptionPolicy(prefer_oaep=True))
    write(name("dos"), [other, ours], pdf_mac=False)
    write(name("metadatos"), [ours], pdf_mac=False, encrypt_metadata=False)
    # Key agreement (ECDH) with elliptic curve keys.
    write(name("ec"), [curve], pdf_mac=False)
    write(name("ec_p384"), [p384], pdf_mac=False)
    write(name("ec_p521"), [p521], pdf_mac=False)
    write(name("ec_aes_128"), [curve], version=SecurityHandlerVersion.RC4_OR_AES128, use_aes=True)
    write(name("ec_rsa"), [curve, ours], pdf_mac=False)  # key agreement and key transport in one envelope
    # X25519 and X448 (RFC 8418): .NET cannot keep their private key in a certificate, the reader gets it apart.
    write(name("x25519"), [montgomery], pdf_mac=False)
    write(name("x448"), [montgomery448], pdf_mac=False)


if __name__ == "__main__":
    main(sys.argv[1])
