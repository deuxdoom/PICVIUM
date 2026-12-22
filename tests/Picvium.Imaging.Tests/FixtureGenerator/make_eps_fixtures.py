"""Adobe EPSF 3.0 DOS header + existing independent TIFF/WMF fixtures; no PostScript renderer."""
from pathlib import Path
import struct

folder = Path(__file__).resolve().parent.parent / 'Fixtures'
ps = (b'%!PS-Adobe-3.0 EPSF-3.0\n%%BoundingBox: 0 0 640 480\n%%EndComments\n'
      b'(pv-must-not-create) (w) file closefile\nshowpage\n%%EOF\n')
for name, preview_name, tiff in [('eps-tiff.eps', 'pillow-3page.tif', True),
                                 ('eps-wmf.eps', 'vector-hand.wmf', False),
                                 ('eps-orientation.eps', 'orient-6.tif', True)]:
    preview = (folder / preview_name).read_bytes()
    offset = 30 + len(ps)
    header = b'\xc5\xd0\xd3\xc6' + struct.pack('<IIIIIIH', 30, len(ps),
        0 if tiff else offset, 0 if tiff else len(preview),
        offset if tiff else 0, len(preview) if tiff else 0, 0xffff)
    (folder / name).write_bytes(header + ps + preview)
