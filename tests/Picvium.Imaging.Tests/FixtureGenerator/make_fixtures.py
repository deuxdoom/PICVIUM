"""Independent T1-FMT-B1 fixtures: Pillow encoders and hand-written bytes, never ImageMagick.

Usage: python make_fixtures.py <output dir>   (called by make-fixtures.ps1, which adds the WIC HEIC files)

Every still image uses the same pattern so the tests can check pixels, not only sizes:
quadrants top-left red, top-right green, bottom-left blue, bottom-right white.
"""
import io
import struct
import sys
import importlib.util
from pathlib import Path

from PIL import Image

RED, GREEN, BLUE, WHITE = (255, 0, 0), (0, 255, 0), (0, 0, 255), (255, 255, 255)


def quadrants(width, height):
    image = Image.new("RGB", (width, height))
    hw, hh = width // 2, height // 2
    image.paste(RED, (0, 0, hw, hh))
    image.paste(GREEN, (hw, 0, width, hh))
    image.paste(BLUE, (0, hh, hw, height))
    image.paste(WHITE, (hw, hh, width, height))
    return image


def solid(width, height, color):
    return Image.new("RGB", (width, height), color)


def rows(image):
    """Pixel rows top to bottom as lists of RGB tuples."""
    width, height = image.size
    pixels = image.convert("RGB").load()
    return [[pixels[x, y] for x in range(width)] for y in range(height)]


def pillow_fixtures(out):
    q = quadrants(64, 48)
    q.save(out / "pillow.bmp")
    q.save(out / "pillow.dib", format="BMP")
    q.save(out / "pillow.gif")
    frames = [q, solid(64, 48, (200, 120, 40)), solid(64, 48, (40, 120, 200))]
    frames[0].save(out / "pillow-anim.gif", save_all=True, append_images=frames[1:], duration=100, loop=0)
    q.save(out / "pillow-3page.tif", save_all=True, append_images=frames[1:], compression="tiff_lzw")
    q.save(out / "pillow-lossless.webp", lossless=True)
    frames[0].save(out / "pillow-anim.webp", save_all=True, append_images=frames[1:], duration=100, lossless=True)
    q.save(out / "pillow.avif", quality=95, subsampling="4:4:4")
    q.save(out / "pillow.jp2")
    q.save(out / "pillow.j2k")
    q.save(out / "pillow.pcx")
    q.save(out / "pillow-rle.tga", compression="tga_rle")
    quadrants(256, 256).save(out / "pillow-png.ico", sizes=[(16, 16), (32, 32), (256, 256)])


def bmp_rle8(out):
    """BI_RLE8 bitmap, bottom-up rows, 4-entry palette (encoded runs + end-of-line + end-of-bitmap)."""
    width, height = 64, 48
    palette = [RED, GREEN, BLUE, WHITE]
    data = bytearray()
    for y in range(height - 1, -1, -1):
        top = y < height // 2
        left, right = (0, 1) if top else (2, 3)
        data += bytes([32, left, 32, right, 0, 0])
    data += bytes([0, 1])
    colors = b"".join(bytes([b, g, r, 0]) for r, g, b in palette)
    offset = 14 + 40 + len(colors)
    info = struct.pack("<IiiHHIIiiII", 40, width, height, 1, 8, 1, len(data), 2835, 2835, 4, 4)
    header = b"BM" + struct.pack("<IHHI", offset + len(data), 0, 0, offset)
    (out / "hand-rle8.rle").write_bytes(header + info + colors + data)


def pcx_bytes(image):
    buffer = io.BytesIO()
    image.save(buffer, format="PCX")
    return buffer.getvalue()


def dcx(out):
    """DCX: magic 987654321, page offset table ending with 0, then PCX pages."""
    pages = [pcx_bytes(quadrants(64, 48)), pcx_bytes(solid(64, 48, (200, 120, 40)))]
    table_size = 4 + 4 * (len(pages) + 1)
    offsets, position = [], table_size
    for page in pages:
        offsets.append(position)
        position += len(page)
    blob = struct.pack("<I", 987654321) + b"".join(struct.pack("<I", o) for o in offsets) + struct.pack("<I", 0)
    (out / "hand.dcx").write_bytes(blob + b"".join(pages))


def tga(out):
    """Type 2, 24 bpp, bottom-left origin (descriptor 0), BGR pixels."""
    image = quadrants(64, 48)
    header = struct.pack("<BBBHHBHHHHBB", 0, 0, 2, 0, 0, 0, 0, 0, 64, 48, 24, 0)
    pixels = b"".join(bytes([b, g, r]) for row in reversed(rows(image)) for r, g, b in row)
    (out / "hand.tga").write_bytes(header + pixels)


def wbmp(out):
    """Type 0 WBMP, 1 bpp (1 = white), rows padded to bytes. Top-left/bottom-right white."""
    width, height = 64, 48
    data = bytearray([0, 0, width, height])
    for y in range(height):
        bits = [(x < width // 2) == (y < height // 2) for x in range(width)]
        for x in range(0, width, 8):
            data.append(sum(1 << (7 - i) for i in range(8) if bits[x + i]))
    (out / "hand.wbmp").write_bytes(bytes(data))


def psd(out, version):
    """Composite-only RGB file: no color mode data, resources or layers; raw planar channels."""
    width, height = 64, 48
    image = rows(quadrants(width, height))
    header = b"8BPS" + struct.pack(">H6xHIIHH", version, 3, height, width, 8, 3)
    layer_info = struct.pack(">I", 0) if version == 1 else struct.pack(">Q", 0)
    planes = b"".join(bytes(px[c] for row in image for px in row) for c in range(3))
    blob = header + struct.pack(">I", 0) + struct.pack(">I", 0) + layer_info + struct.pack(">H", 0) + planes
    (out / ("hand.psd" if version == 1 else "hand.psb")).write_bytes(blob)


def packbits_literal(data):
    out = bytearray()
    for start in range(0, len(data), 128):
        chunk = data[start:start + 128]
        out.append(len(chunk) - 1)
        out += chunk
    return bytes(out)


def pict(out):
    """PICT version 2 with one DirectBitsRect (32 bpp, packType 4: planar R/G/B rows, PackBits)."""
    width, height = 32, 24
    image = rows(quadrants(width, height))
    rect = struct.pack(">hhhh", 0, 0, height, width)
    body = bytearray()
    body += rect                                              # picFrame
    body += struct.pack(">HH", 0x0011, 0x02FF)                # version 2
    body += struct.pack(">HhhIIhhhhI", 0x0C00, -2, 0, 0x00480000, 0x00480000, 0, 0, height, width, 0)
    body += struct.pack(">H", 0x001E)                         # DefHilite
    body += struct.pack(">HH", 0x0001, 10) + rect             # Clip region
    body += struct.pack(">H", 0x009A)                         # DirectBitsRect
    body += struct.pack(">IH", 0x000000FF, 0x8000 | (width * 4))  # baseAddr, rowBytes
    body += rect                                              # bounds
    body += struct.pack(">HHIIIHHHHIII", 0, 4, 0, 0x00480000, 0x00480000, 16, 32, 3, 8, 0, 0, 0)
    body += rect + rect + struct.pack(">H", 0)                # srcRect, dstRect, mode srcCopy
    for row in image:
        planar = bytes(px[c] for c in range(3) for px in row)
        packed = packbits_literal(planar)
        body += bytes([len(packed)]) + packed                  # rowBytes <= 250: byte counts
    if len(body) % 2:
        body.append(0)
    body += struct.pack(">H", 0x00FF)                         # OpEndPic
    pic = struct.pack(">H", (len(body) + 2) & 0xFFFF) + body
    (out / "hand.pict").write_bytes(bytes(512) + pic)


def icon_entry(size):
    """32-bit BITMAPINFOHEADER entry (height doubled for the AND mask), bottom-up BGRA, opaque."""
    image = rows(quadrants(size, size))
    xor = b"".join(bytes([b, g, r, 255]) for row in reversed(image) for r, g, b in row)
    and_stride = (size + 31) // 32 * 4
    mask = bytes(and_stride * size)
    info = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, len(xor) + len(mask), 0, 0, 0, 0)
    return info + xor + mask


def icon_file(path, kind, sizes):
    entries = [icon_entry(s) for s in sizes]
    blob = bytearray(struct.pack("<HHH", 0, kind, len(sizes)))
    offset = 6 + 16 * len(sizes)
    for size, entry in zip(sizes, entries):
        planes_or_x, bits_or_y = (1, 32) if kind == 1 else (size // 2, size // 2)
        blob += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, planes_or_x, bits_or_y, len(entry), offset)
        offset += len(entry)
    for entry in entries:
        blob += entry
    path.write_bytes(bytes(blob))


def block(size, color, rect, alpha=255):
    """Transparent canvas with one filled rectangle (x0, y0, x1, y1)."""
    image = Image.new("RGBA", size, (0, 0, 0, 0))
    image.paste(color + (alpha,), rect)
    return image


def animation_fixtures(out):
    """T1-FMT-B2a animations on a 32x24 canvas. The expected composited frames are written out by hand in
    tests/Picvium.Imaging.Tests/AnimationDecodeTests.cs from the format specifications (browser behaviour):
    Pillow's readers fill GIF "restore to background" with the background colour and blend APNG frames with a
    mask paste, so their output is not used as the reference."""
    size = (32, 24)
    red = Image.new("RGBA", size, (255, 0, 0, 255))

    # Full-canvas frames (optimize=False): disposal none, background, previous, none; a zero delay; loop 2.
    gif_frames = [red, block(size, (0, 255, 0), (4, 4, 12, 12)), block(size, (0, 0, 255), (16, 4, 24, 12)),
                  block(size, (255, 255, 255), (4, 12, 12, 20))]
    gif_frames[0].save(out / "anim-dispose.gif", save_all=True, append_images=gif_frames[1:],
                       duration=[100, 200, 0, 300], loop=2, disposal=[1, 2, 3, 1], optimize=False)

    # Optimized frames are sub-rectangles: (4,4,8,8) none, (16,4,8,8) background, full canvas previous,
    # (4,12,24,8) none. The intended picture is each input frame, holes are transparent.
    f1 = red.copy()
    f1.paste((0, 255, 0, 255), (4, 4, 12, 12))
    f2 = f1.copy()
    f2.paste((0, 0, 255, 255), (16, 4, 24, 12))
    f3 = f1.copy()
    f3.paste((0, 0, 0, 0), (16, 4, 24, 12))
    f3.paste((255, 255, 255, 255), (4, 12, 12, 20))
    f4 = f3.copy()
    f4.paste((0, 0, 0, 0), (4, 12, 12, 20))
    f4.paste((255, 255, 0, 255), (20, 14, 28, 20))
    red.save(out / "anim-partial.gif", save_all=True, append_images=[f1, f2, f3, f4], duration=100, loop=0,
             disposal=[1, 1, 2, 3, 1])

    # APNG whose default image (grey) is not part of the animation; blend source/over, disposal
    # none/background/previous/none, 3 plays.
    default = Image.new("RGBA", size, (128, 128, 128, 255))
    apng_frames = [red, block(size, (0, 255, 0), (4, 4, 12, 12)), block(size, (0, 0, 255), (0, 0, 32, 24), alpha=128),
                   block(size, (255, 255, 255), (16, 12, 28, 20))]
    default.save(out / "anim-blend.png", save_all=True, append_images=apng_frames, default_image=True,
                 duration=[100, 150, 200, 250], loop=3, disposal=[0, 1, 2, 0], blend=[0, 1, 1, 1])

    # The B1 engine defect case: the first frame is an opaque block on a transparent canvas. The lossless
    # encoder reproduces each input frame exactly, so the input frames are the expected output.
    webp_frames = [block(size, (0, 255, 0), (4, 6, 12, 12)), block(size, (0, 0, 255), (0, 0, 32, 24), alpha=128),
                   block(size, (255, 255, 255), (16, 12, 28, 20))]
    webp_frames[0].save(out / "anim-alpha.webp", save_all=True, append_images=webp_frames[1:],
                        duration=[120, 80, 200], loop=0, lossless=True)


def ani_fixtures(out):
    """RIFF ACON, PNG-backed multi-entry CURs; independently encoded by Pillow/struct.

    Three solid-colour frames, each has 16px and 32px entries. seq/rate express a four-step
    red/green/blue/green cycle with 100/200/100/500ms delays. No seq/rate means natural order, 200ms.
    """
    def chunk(kind, data):
        return kind + struct.pack("<I", len(data)) + data + (b"\0" if len(data) & 1 else b"")

    cursors = []
    for color in [RED, GREEN, BLUE]:
        images = []
        for size in [16, 32]:
            stream = io.BytesIO()
            solid(size, size, color).save(stream, format="PNG")
            images.append(stream.getvalue())
        cursor = bytearray(struct.pack("<HHH", 0, 2, 2))
        offset = 38
        for size, image in zip([16, 32], images):
            cursor += struct.pack("<BBBBHHII", size, size, 0, 0, size // 2, size // 2, len(image), offset)
            offset += len(image)
        cursors.append(bytes(cursor) + b"".join(images))

    for name, sequence in [("anim-sequence.ani", True), ("anim-natural.ani", False)]:
        header = struct.pack("<9I", 36, 3, 4 if sequence else 3, 0, 0, 0, 0, 12, 3 if sequence else 1)
        data = b"ACON" + chunk(b"anih", header) + chunk(b"JUNK", b"x")
        if sequence:
            data += chunk(b"seq ", struct.pack("<4I", 0, 1, 2, 1))
            data += chunk(b"rate", struct.pack("<4I", 6, 12, 6, 30))
        data += chunk(b"LIST", b"fram" + b"".join(chunk(b"icon", cursor) for cursor in cursors))
        (out / name).write_bytes(b"RIFF" + struct.pack("<I", len(data)) + data)


def vector_fixtures(out):
    """Hand-written SVG/SVGZ + placeable WMF; no ImageMagick writer involved."""
    import gzip
    import base64
    svg = b'''<svg xmlns="http://www.w3.org/2000/svg" width="64" height="48">
      <style>.white {fill: #fff}</style><defs><rect id="white" width="32" height="24" class="white"/>
      <linearGradient id="gradient"><stop stop-color="red"/><stop offset="1" stop-color="blue"/></linearGradient></defs>
      <rect width="32" height="24" fill="red"/><rect x="32" width="32" height="24" fill="lime"/>
      <rect y="24" width="32" height="24" fill="blue"/><use href="#white" x="32" y="24"/>
      <rect x="28" y="20" width="8" height="8" fill="url(#gradient)"/></svg>'''
    (out / "vector-shapes.svg").write_bytes(svg)
    (out / "vector-shapes.svgz").write_bytes(gzip.compress(svg, mtime=0))
    png = io.BytesIO()
    solid(2, 2, RED).save(png, format="PNG")
    inline = '<svg xmlns="http://www.w3.org/2000/svg" width="64" height="48"><image width="64" height="48" href="data:image/png;base64,' + base64.b64encode(png.getvalue()).decode() + '"/></svg>'
    (out / "vector-inline.svg").write_text(inline, encoding="utf-8")
    # MS-WMF META_PLACEABLE, META_HEADER and standard mapping/brush/rectangle records.
    def record(function, params=b""):
        return struct.pack("<IH", 3 + len(params) // 2, function) + params
    records = [record(0x0103, struct.pack("<H", 8)), record(0x020B, struct.pack("<hh", 0, 0)),
               record(0x020C, struct.pack("<hh", 48, 64))]
    for i, (color, box) in enumerate(zip([RED, GREEN, BLUE, WHITE], [(24,32,0,0),(24,64,0,32),(48,32,24,0),(48,64,24,32)])):
        colorref = color[0] | color[1] << 8 | color[2] << 16
        records += [record(0x02FC, struct.pack("<HIH", 0, colorref, 0)), record(0x012D, struct.pack("<H", i)),
                    record(0x041B, struct.pack("<4h", *box))]
    records.append(record(0))
    body = b"".join(records)
    header = struct.pack("<HHHIHIH", 1, 9, 0x300, 9 + len(body) // 2, 4, 7, 0)
    placeable = struct.pack("<IH4hHI", 0x9AC6CDD7, 0, 0, 0, 64, 48, 96, 0)
    checksum = 0
    for word in struct.unpack("<10H", placeable):
        checksum ^= word
    (out / "vector-hand.wmf").write_bytes(placeable + struct.pack("<H", checksum) + header + body)


def orientation_fixtures(out):
    """T1-04: the same stored quadrant pixels with EXIF/TIFF orientation 1..8 (non-square, so swaps show)."""
    image = quadrants(64, 48)
    for orientation in range(1, 9):
        exif = Image.Exif()
        exif[0x0112] = orientation
        image.save(out / f"orient-{orientation}.jpg", quality=95, subsampling=0, exif=exif.tobytes())
    image.save(out / "orient-6.tif", tiffinfo={274: 6})


def main():
    out = Path(sys.argv[1])
    out.mkdir(parents=True, exist_ok=True)
    pillow_fixtures(out)
    animation_fixtures(out)
    orientation_fixtures(out)
    ani_fixtures(out)
    vector_fixtures(out)
    # Independent CFA DNG bytes; shares only the generator, never an engine round-trip.
    raw_generator = Path(__file__).resolve().parents[3] / 'devdocs/codec-audit/t1-fmt-c-probe/make_synthetic_dng.py'
    raw_spec = importlib.util.spec_from_file_location('picvium_raw_fixture', raw_generator)
    raw = importlib.util.module_from_spec(raw_spec)
    raw_spec.loader.exec_module(raw)
    raw.make(out / 'raw-cfa8-bggr.dng', 1, bits=8, cfa=(2,1,1,0))
    raw.make(out / 'raw-cfa12-preview.dng', 6, preview=True, bits=12)
    raw.make(out / 'raw-cfa16.dng', 8)
    import make_x3f
    for rotation in (0, 90, 270):
        make_x3f.make(out / f'hand-x3f-{rotation}.x3f', rotation)
    bmp_rle8(out)
    dcx(out)
    tga(out)
    wbmp(out)
    psd(out, 1)
    psd(out, 2)
    pict(out)
    icon_file(out / "hand-3size.ico", 1, [16, 48, 32])
    icon_file(out / "hand.cur", 2, [32])
    icon_file(out / "hand-3size.cur", 2, [16, 48, 32])


if __name__ == "__main__":
    main()
