"""Independent T2-01 EXIF fixtures: Pillow/hand-patched TIFF, never ImageMagick.

Run with the F: development environment; output only these dedicated metadata fixtures.
"""
import hashlib
import struct
import sys
from pathlib import Path
from PIL import Image, ImageCms, TiffImagePlugin

out = Path(sys.argv[1])
out.mkdir(parents=True, exist_ok=True)
R = TiffImagePlugin.IFDRational
image = Image.new("RGB", (64, 48), (120, 180, 220))
exif = Image.Exif()
exif[271] = "Picvium fixture camera"
exif[272] = "Independent model"
exif[274] = 6
exif[305] = "Pillow fixture writer"
exif[34665] = {
    33434: R(1, 125), 33437: R(28, 10), 34850: 3, 34855: 800,
    36867: "2024:02:29 13:45:06", 36868: "2024:02:29 13:46:07",
    36881: "+09:00", 36882: "-05:30", 37380: R(-1, 3), 37383: 5,
    37385: 0, 37386: R(35, 1), 40961: 1, 41987: 0,
    42036: "Independent 35 mm f/2.8 lens",
}
exif[34853] = {1: "N", 2: (R(37, 1), R(29, 1), R(5245, 100)),
               3: "E", 4: (R(127, 1), R(6, 1), R(2092, 100)), 5: 1, 6: R(125, 10)}
icc = ImageCms.ImageCmsProfile(ImageCms.createProfile("sRGB")).tobytes()
valid = out / "metadata-independent.jpg"
image.save(valid, quality=95, exif=exif, icc_profile=icc)

# Replace ExposureTime's TIFF type/value with invalid ASCII and Aperture's denominator with zero.
# Other known fields remain valid, so optional-tag errors must be isolated.
data = bytearray(valid.read_bytes())
base = data.index(b"Exif\0\0") + 6
endian = "<" if data[base:base+2] == b"II" else ">"
u16 = lambda p: struct.unpack_from(endian + "H", data, p)[0]
u32 = lambda p: struct.unpack_from(endian + "I", data, p)[0]
root = base + u32(base+4)
sub = None
for i in range(u16(root)):
    p = root + 2 + i*12
    if u16(p) == 34665:
        sub = base + u32(p+8)
assert sub
for i in range(u16(sub)):
    p = sub + 2 + i*12
    if u16(p) == 33434:
        struct.pack_into(endian + "HI", data, p+2, 2, 4)
        data[p+8:p+12] = b"bad\0"
    if u16(p) == 33437:
        struct.pack_into(endian + "I", data, base + u32(p+8) + 4, 0)
(out / "metadata-invalid-tags.jpg").write_bytes(data)

# A malformed optional EXIF IFD must not stop a valid JPEG raster from opening.
data = bytearray(valid.read_bytes())
struct.pack_into(endian + "I", data, base+4, 0x7FFFFFF0)
(out / "metadata-corrupt-profile.jpg").write_bytes(data)

exif[271] = "X" * 12000 + "\n\x01"
image.save(out / "metadata-long-tag.jpg", exif=exif, quality=95)
image.save(out / "metadata-none.jpg", quality=95)
for name in ["metadata-independent.jpg", "metadata-invalid-tags.jpg", "metadata-corrupt-profile.jpg", "metadata-long-tag.jpg", "metadata-none.jpg"]:
    file = out / name
    print(hashlib.sha256(file.read_bytes()).hexdigest(), file.stat().st_size, name)
