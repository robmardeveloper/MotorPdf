# Packs the predefined CMaps into src/MotorPdf.Codecs/Fonts/CMaps/AdobeCMaps.bin.
# Reads: the */CMap directories of adobe-type-tools/cmap-resources (BSD-3-Clause), commit f5cf3bc
# (see DOWNLOADS.md, folder cmap-resources). Run from the repository root:
#   python -I tools/codecs/gen_cmaps.py <downloads>/cmap-resources/repo src/MotorPdf.Codecs/Fonts/CMaps/AdobeCMaps.bin
# Format, little endian: "MPCM" u16 version=1 u16 count, then per entry: u8 name length, ASCII name,
# u32 offset of the data from the start of the file, u32 compressed length, u32 original length.
# The data are the CMap files verbatim, each compressed alone with raw deflate.
import sys, os, glob, struct, zlib, re
root, out = sys.argv[1], sys.argv[2]
entries = []
for d in sorted(glob.glob(os.path.join(root, '*', 'CMap'))):
    for f in sorted(os.listdir(d)):
        assert re.fullmatch(r'[A-Za-z0-9._-]{1,64}', f), f
        raw = open(os.path.join(d, f), 'rb').read()
        c = zlib.compressobj(9, zlib.DEFLATED, -15)
        z = c.compress(raw) + c.flush()
        assert zlib.decompress(z, -15) == raw
        entries.append((f, raw, z))
names = [e[0] for e in entries]
assert len(names) == len(set(names))
header = 8 + sum(1 + len(n) + 12 for n in names)
blob = bytearray(b'MPCM' + struct.pack('<HH', 1, len(entries)))
offset = header
for name, raw, z in entries:
    blob += struct.pack('<B', len(name)) + name.encode('ascii') + struct.pack('<III', offset, len(z), len(raw))
    offset += len(z)
assert len(blob) == header
for _, _, z in entries: blob += z
open(out, 'wb').write(blob)
print(len(entries), 'CMaps', len(blob), 'bytes')
