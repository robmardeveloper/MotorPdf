"""Writes the encrypted test files of tests/MotorPdf.Core.Tests/Fixtures with PyMuPDF.

Each file has one 200x100 page filled with RGB (0.2, 0.4, 0.6) and /Title "Encrypted test" in /Info.
The files are written by another implementation on purpose: the reader is checked against it, not against itself.

    python -I tools/fixtures/encryption.py OUTPUT_FOLDER
"""
import os
import sys

import pymupdf

METHODS = {
    "rc4_40": pymupdf.PDF_ENCRYPT_RC4_40,
    "rc4_128": pymupdf.PDF_ENCRYPT_RC4_128,
    "aes_128": pymupdf.PDF_ENCRYPT_AES_128,
    "aes_256": pymupdf.PDF_ENCRYPT_AES_256,
}


def write(path, method, user_pw="", owner_pw="owner"):
    doc = pymupdf.open()
    page = doc.new_page(width=200, height=100)
    page.draw_rect(page.rect, color=None, fill=(0.2, 0.4, 0.6))
    doc.set_metadata({"title": "Encrypted test"})
    doc.save(path, encryption=method, owner_pw=owner_pw, user_pw=user_pw, deflate=False, garbage=0)


def main(out):
    os.makedirs(out, exist_ok=True)
    for name, method in METHODS.items():
        write(os.path.join(out, f"encrypted_{name}.pdf"), method)
    write(os.path.join(out, "encrypted_with_password.pdf"), pymupdf.PDF_ENCRYPT_AES_128, user_pw="secret")
    # User and owner passwords that are both not empty: the reader must open them with either one.
    for name, method in METHODS.items():
        write(os.path.join(out, f"encrypted_passwords_{name}.pdf"), method, user_pw="user", owner_pw="owner")
    # AES-256 takes the password as UTF-8 (after SASLprep).
    write(os.path.join(out, "encrypted_utf8_aes_256.pdf"), pymupdf.PDF_ENCRYPT_AES_256, user_pw="café", owner_pw="résumé")


if __name__ == "__main__":
    main(sys.argv[1])
