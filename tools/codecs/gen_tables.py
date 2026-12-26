# Generates Encodings.g.cs, CffStandardStrings.g.cs, AdobeGlyphList.g.cs and MacGlyphOrder.g.cs in src/MotorPdf.Codecs/Fonts/Encodings.
# Reads: fontTools 4.66.1 and pypdf 6.12.1 (pip packages, used only as data sources and cross-checked), and
# Adobe Technical Note 5176 (5176.CFF.pdf, see DESCARGAS.md, folder tn5176) for the Expert encoding of Appendix B, and
# ISO 32000-1 (PDF32000_2008.pdf, see DESCARGAS.md, folder iso32000-1) for MacExpertEncoding, Annex D.4.
# Run from the repository root:
#   python -I tools/codecs/gen_tables.py src/MotorPdf.Codecs/Fonts/Encodings <downloads>/tn5176/5176.CFF.pdf <downloads>/iso32000-1/PDF32000_2008.pdf
import sys, re
from fontTools.cffLib import cffStandardStrings as S, cffIExpertStrings as EXP, cffExpertSubsetStrings as EXPSUB
from fontTools.encodings.StandardEncoding import StandardEncoding as STD
from fontTools.agl import UV2AGL, toUnicode
from fontTools.ttLib.standardGlyphOrder import standardGlyphOrder as MACGLYPHS
import fontTools.agl as agl_mod
import pypdf, pypdf._codecs as pc
out = sys.argv[1]

# Names used by the PDF specification where the glyph list offers several.
PREFERRED = {0x00B2: 'twosuperior', 0x00B3: 'threesuperior', 0x00B9: 'onesuperior', 0x03A9: 'Omega', 0xFB01: 'fi', 0xFB02: 'fl'}

def name_for(u):
    return PREFERRED.get(u) or UV2AGL.get(u, 'uni%04X' % u)

# WinAnsiEncoding (ISO 32000 Annex D): cp1252 with unused codes above 0x28 shown as bullet, nbsp as space, soft hyphen as hyphen.
win = []
for i in range(256):
    if i < 0x20: win.append(None); continue
    try: ch = bytes([i]).decode('cp1252')
    except UnicodeDecodeError: ch = None
    if i in (0x7F, 0x81, 0x8D, 0x8F, 0x90, 0x9D): win.append('bullet'); continue
    if i == 0xA0: win.append('space'); continue
    if i == 0xAD: win.append('hyphen'); continue
    win.append(name_for(ord(ch)))
# cross-check against pypdf
for i in range(0x20, 256):
    p = pc._win_encoding[i]
    if win[i] in ('bullet','space','hyphen') and i in (0x7F,0x81,0x8D,0x8F,0x90,0x9D,0xA0,0xAD): continue
    assert toUnicode(win[i]) == p, (hex(i), win[i], p)

# MacRomanEncoding (Annex D): Mac OS Roman, 0xDB is currency, no apple logo, nbsp shown as space.
mac = []
for i in range(256):
    if i < 0x20 or i == 0x7F: mac.append(None); continue
    ch = bytes([i]).decode('mac_roman')
    if i == 0xDB: mac.append('currency'); continue
    if i == 0xF0: mac.append(None); continue
    if i == 0xCA: mac.append('space'); continue
    mac.append(name_for(ord(ch)))
for i in range(0x20, 256):
    p = pc._mac_encoding[i]
    if mac[i] is None or i in (0xCA, 0xDB, 0xBD): continue  # the glyph list maps Omega to the ohm sign
    assert toUnicode(mac[i]) == p, (hex(i), mac[i], p)

std = [None if n == '.notdef' else n for n in STD]

# PDFDocEncoding as Unicode code points (text strings). Undefined codes are 0.
pdfdoc = []
for i in range(256):
    ch = pc._pdfdoc_encoding[i]
    pdfdoc.append(0 if ch in (None, '\x00', '�') else ord(ch))
for i in (9, 10, 13): pdfdoc[i] = i
for i in range(0x20): 
    if pdfdoc[i] == 0 and i not in (0,): pdfdoc[i] = i  # control codes pass through, as most readers do

def cs_names(arr, per=8):
    items = ['null' if n is None else '"%s"' % n for n in arr]
    return '\n'.join('        ' + ', '.join(items[i:i+per]) + ',' for i in range(0, len(items), per))

def cs_ints(arr, per=12):
    items = ['0x%04X' % v for v in arr]
    return '\n'.join('        ' + ', '.join(items[i:i+per]) + ',' for i in range(0, len(items), per))

sid = {n: i for i, n in enumerate(S)}
exp_sids = [sid[n] if n in sid else None for n in EXP]
expsub_sids = [sid[n] if n in sid else None for n in EXPSUB]
assert None not in exp_sids and None not in expsub_sids, "expert names not in standard strings"

# ExpertEncoding (code -> SID) from Appendix B of Adobe TN 5176, read from the PDF text.
# The same parser reads the Standard Encoding listed just before it, which must equal StandardEncoding,
# and every name must equal the standard string of its SID.
def tn5176_encodings(path):
    reader = pypdf.PdfReader(path)
    text = ''.join((p.extract_text() or '') + '\n' for p in reader.pages[36:44])
    cut = text.index('ExpertEncoding (code')
    row = re.compile(r'^\s*(\d+)\s+(\d+)\s*([A-Za-z.][A-Za-z0-9. ]*)$')
    tables = []
    for body in (text[:cut], text[cut:]):
        t = {}
        for line in body.splitlines():
            m = row.match(line)
            if not m: continue
            code, sid, name = int(m[1]), int(m[2]), m[3].replace(' ', '')
            if name == '.notdef': continue
            assert 0 <= code < 256 and code not in t, line
            assert S[sid] == name, (line, S[sid])
            t[code] = sid
        tables.append(t)
    return tables
tn_std, tn_exp = tn5176_encodings(sys.argv[2])
assert tn_std == {c: S.index(n) for c, n in enumerate(STD) if n != '.notdef'}
assert set(tn_exp.values()) == set(exp_sids[1:]) and len(tn_exp) == 165   # same glyphs as the Expert charset
expert_enc = [tn_exp.get(c, 0) for c in range(256)]

# MacExpertEncoding (code -> glyph name) from the table of Annex D.4 of ISO 32000-1, read from the PDF text.
# Each row is a sample glyph, its name and its octal code. The text extraction sometimes puts the code on the
# next line, and the page footers are left out. The table must hold exactly the 165 glyphs of the Expert charset,
# each with its own code.
def iso_mac_expert(path):
    reader = pypdf.PdfReader(path)
    text = ''.join((p.extract_text() or '') + '\n' for p in reader.pages[672:676])
    text = text[text.index('D.4 Expert Set and MacExpertEncoding'):text.index('D.5 Symbol Set')]
    text = '\n'.join(l for l in text.splitlines() if '©' not in l)  # page footers carry the copyright sign
    t = {}
    for name, code in re.findall(r'(?<![A-Za-z0-9.])([A-Za-z][A-Za-z0-9.]*)\s+([0-7]{3})(?![0-9])', text):
        c = int(code, 8)
        assert 0x20 <= c < 256 and c not in t and name not in t.values(), (name, code)
        t[c] = name
    return t
iso_macexp = iso_mac_expert(sys.argv[3])
assert sorted(iso_macexp.values()) == sorted(EXP[1:]) and len(iso_macexp) == 165
macexpert = [iso_macexp.get(c) for c in range(256)]

def header(lines):
    return "// <auto-generated>\n" + "".join("// %s\n" % l for l in lines) + "// Do not edit by hand. See THIRD-PARTY-NOTICES.md.\n// </auto-generated>\n\n#nullable enable\n\n"

hdr_enc = header([
    "Encoding tables of ISO 32000-2 Annex D (StandardEncoding, WinAnsiEncoding, MacRomanEncoding, MacExpertEncoding,",
    "PDFDocEncoding).",
    "Data taken from fontTools 4.66.1 (MIT: fontTools.encodings.StandardEncoding, and fontTools.agl for glyph names)",
    "and from pypdf 6.12.1 (BSD-3-Clause: pypdf._codecs), cross-checked against each other.",
    "WinAnsi and MacRoman start from the cp1252 and mac_roman code pages with the Annex D exceptions.",
    "MacExpertEncoding read from the table of Annex D.4 of ISO 32000-1 (PDF32000_2008.pdf) and checked against the",
    "glyph names of the CFF Expert charset.",
    "No code was copied, only the table values."])
hdr_cff = header([
    "CFF standard strings and predefined Expert charsets of Adobe Technical Note 5176 (Appendices A and C).",
    "Strings and charsets taken from fontTools 4.66.1 (MIT: fontTools.cffLib) and checked against StandardEncoding.",
    "ExpertEncoding read from Appendix B of the Adobe specification (5176.CFF.pdf, 4 Dec 2003) and checked",
    "against the standard strings and the Expert charset.",
    "No code was copied, only the table values."])
hdr_agl = header([
    "Adobe Glyph List 2.0 (glyphlist.txt, Copyright 2002-2019 Adobe, BSD-3-Clause).",
    "Data taken from the verbatim copy in fontTools 4.66.1 (fontTools.agl) and checked against pypdf 6.12.1.",
    "No code was copied, only the table values."])

# Adobe Glyph List: name -> Unicode text (81 names map to sequences of two code points).
agl = []
for l in agl_mod._aglText.splitlines():
    if not l or l.startswith('#'): continue
    n, v = l.split(';')
    agl.append((n, ''.join(chr(int(h, 16)) for h in v.split())))
agl.sort(key=lambda e: e[0].encode('ascii'))  # ordinal order, as string.CompareOrdinal
assert len(agl) == 4281 and len({n for n, _ in agl}) == 4281
from pypdf._codecs.adobe_glyphs import adobe_glyphs as PG
for n, v in agl:
    assert PG['/' + n][0] == v[0], (n, v, PG['/' + n])  # pypdf keeps only the first code point

def cs_str(s):
    return '"' + ''.join(c if 0x20 <= ord(c) < 0x7F and c not in '"\\' else '\\u%04X' % ord(c) for c in s) + '"'

with open(out + '/Encodings.g.cs', 'w', encoding='utf-8', newline='\n') as f:
    f.write(hdr_enc + "namespace MotorPdf.Codecs.Fonts;\n\n")
    f.write("/// <summary>The simple font encodings of the PDF specification: glyph name per code, null when undefined.</summary>\n")
    f.write("internal static partial class Encodings\n{\n")
    for nm, arr, doc in (("Standard", std, "StandardEncoding (Adobe standard Latin)"),
                         ("WinAnsi", win, "WinAnsiEncoding (Windows code page 1252)"),
                         ("MacRoman", mac, "MacRomanEncoding (Mac OS Roman)"),
                         ("MacExpert", macexpert, "MacExpertEncoding (expert set: small capitals, old style figures, fractions)")):
        f.write("    /// <summary>%s.</summary>\n    public static readonly string?[] %s =\n    [\n%s\n    ];\n\n" % (doc, nm, cs_names(arr)))
    f.write("    /// <summary>PDFDocEncoding for text strings: Unicode code point per code, 0 when undefined.</summary>\n")
    f.write("    public static readonly ushort[] PdfDocToUnicode =\n    [\n%s\n    ];\n}\n" % cs_ints(pdfdoc))

with open(out + '/CffStandardStrings.g.cs', 'w', encoding='utf-8', newline='\n') as f:
    f.write(hdr_cff + "namespace MotorPdf.Codecs.Fonts;\n\n")
    f.write("/// <summary>The 391 standard strings of CFF (SID 0 to 390) and the predefined Expert charsets as SIDs.</summary>\n")
    f.write("internal static class CffStandardStrings\n{\n")
    f.write("    public static readonly string[] Names =\n    [\n%s\n    ];\n\n" % cs_names(S, 6))
    f.write("    /// <summary>Predefined charset 1 (Expert): SID per glyph, glyph 0 is .notdef.</summary>\n")
    f.write("    public static readonly ushort[] ExpertCharset =\n    [\n%s\n    ];\n\n" % cs_ints(exp_sids))
    f.write("    /// <summary>Predefined charset 2 (ExpertSubset): SID per glyph, glyph 0 is .notdef.</summary>\n")
    f.write("    public static readonly ushort[] ExpertSubsetCharset =\n    [\n%s\n    ];\n\n" % cs_ints(expsub_sids))
    f.write("    /// <summary>Predefined encoding 1 (ExpertEncoding): SID per code, 0 when the code has none.</summary>\n")
    f.write("    public static readonly ushort[] ExpertEncoding =\n    [\n%s\n    ];\n}\n" % cs_ints(expert_enc))
def rows(items, per):
    return '\n'.join('        ' + ', '.join(items[i:i+per]) + ',' for i in range(0, len(items), per))

with open(out + '/AdobeGlyphList.g.cs', 'w', encoding='utf-8', newline='\n') as f:
    f.write(hdr_agl + "namespace MotorPdf.Codecs.Fonts;\n\n")
    f.write("internal static partial class GlyphNames\n{\n")
    f.write("    /// <summary>Glyph names of the Adobe Glyph List in ordinal order.</summary>\n")
    f.write("    private static readonly string[] AglNames =\n    [\n%s\n    ];\n\n" % rows(['"%s"' % n for n, _ in agl], 6))
    f.write("    /// <summary>Unicode text of each name in AglNames, at the same position.</summary>\n")
    f.write("    private static readonly string[] AglValues =\n    [\n%s\n    ];\n}\n" % rows([cs_str(v) for _, v in agl], 8))


# The 258 glyph names of the Macintosh standard order, used by the TrueType post table (versions 1, 2 and 2.5).
assert len(MACGLYPHS) == 258 and MACGLYPHS[0] == '.notdef' and MACGLYPHS[257] == 'dcroat'
hdr_mac = header([
    "The 258 glyph names of the Macintosh standard order (Apple TrueType Reference Manual, post table).",
    "Names taken from fontTools 4.66.1 (MIT: fontTools.ttLib.standardGlyphOrder).",
    "No code was copied, only the table values."])
with open(out + '/MacGlyphOrder.g.cs', 'w', encoding='utf-8', newline='\n') as f:
    f.write(hdr_mac + "namespace MotorPdf.Codecs.Fonts;\n\n")
    f.write("internal static class MacGlyphOrder\n{\n")
    f.write("    /// <summary>Glyph name per index 0 to 257 of the standard order.</summary>\n")
    f.write("    public static readonly string[] Names =\n    [\n%s\n    ];\n}\n" % rows(['"%s"' % n for n in MACGLYPHS], 6))

print("ok", len(agl), len(S), len(exp_sids), len(expsub_sids), win[0x80], win[0x27], win[0x60], win[0xB5], mac[0xBD], std[0x27])
