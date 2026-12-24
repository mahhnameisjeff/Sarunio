"""Rebuild sarunio.ico from the SVG sources next to this file.

Needs Inkscape (1.x, on PATH or in its default folder) and Python with Pillow. Run: python make-icon.py
16, 20 and 24 px come from their hand-tuned SVGs, the rest from sarunio.svg. Frames below 256 px are stored
as 32-bit bitmaps (with an AND mask) for the widest compatibility, the 256 px frame as PNG.
"""
import io, os, shutil, struct, subprocess, tempfile
from PIL import Image

HERE = os.path.dirname(os.path.abspath(__file__))
INKSCAPE = shutil.which("inkscape") or r"C:\Program Files\Inkscape\bin\inkscape.com"
SIZES = [16, 20, 24, 32, 40, 48, 64, 256]
SOURCE = {16: "sarunio-16.svg", 20: "sarunio-20.svg", 24: "sarunio-24.svg"}


def render(svg, size, png):
    subprocess.run([INKSCAPE, svg, "--export-type=png", f"--export-filename={png}", "-w", str(size), "-h", str(size)],
                   check=True, capture_output=True)
    im = Image.open(png).convert("RGBA")
    assert im.size == (size, size), (svg, size, im.size)
    return im


def dib(im):
    w, h = im.size
    header = struct.pack("<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    rows = [im.crop((0, y, w, y + 1)).tobytes() for y in range(h - 1, -1, -1)]
    pixels = b"".join(bytes(b for i in range(0, len(r), 4) for b in (r[i + 2], r[i + 1], r[i], r[i + 3])) for r in rows)
    stride = ((w + 31) // 32) * 4
    mask = bytearray()
    for y in range(h - 1, -1, -1):
        bits = bytearray(stride)
        for x in range(w):
            if im.getpixel((x, y))[3] == 0:
                bits[x // 8] |= 0x80 >> (x % 8)
        mask += bits
    return header + pixels + bytes(mask)


def main():
    frames = []
    with tempfile.TemporaryDirectory() as tmp:
        for size in SIZES:
            im = render(os.path.join(HERE, SOURCE.get(size, "sarunio.svg")), size, os.path.join(tmp, f"{size}.png"))
            if size >= 256:
                buf = io.BytesIO()
                im.save(buf, "PNG", optimize=True)
                frames.append((size, buf.getvalue()))
            else:
                frames.append((size, dib(im)))
    ico = bytearray(struct.pack("<HHH", 0, 1, len(frames)))
    offset = 6 + 16 * len(frames)
    for size, data in frames:
        ico += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    for _, data in frames:
        ico += data
    with open(os.path.join(HERE, "sarunio.ico"), "wb") as f:
        f.write(ico)
    print("wrote sarunio.ico:", ", ".join(f"{s}px" for s in SIZES))


if __name__ == "__main__":
    main()
