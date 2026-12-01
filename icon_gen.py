"""Generate a crisp 32x32 .ico file without external dependencies."""
import struct
import zlib
from pathlib import Path


def create_zapret_ico(out_path: Path) -> Path:
    w, h = 32, 32
    pixels = bytearray(w * h * 4)

    def set_px(x: int, y: int, r: int, g: int, b: int, a: int = 255):
        if 0 <= x < w and 0 <= y < h:
            idx = (y * w + x) * 4
            pixels[idx : idx + 4] = bytes((r, g, b, a))

    # Draw rounded dark-indigo circle/shield background + bright cyan/emerald bolt
    cx, cy = 15.5, 15.5
    for y in range(h):
        for x in range(w):
            dx = x - cx
            dy = y - cy
            dist2 = dx * dx + dy * dy
            if dist2 <= 14.5 * 14.5:
                # Smooth gradient from #1e293b to #0f172a with #38bdf8 border
                if dist2 >= 12.6 * 12.6:
                    set_px(x, y, 56, 189, 248, 255)
                else:
                    set_px(x, y, 22, 30, 46, 255)

    # Lightning / Z-bolt in bright emerald-cyan (#34d399)
    bolt = [
        (17, 6), (18, 6), (19, 6),
        (15, 7), (16, 7), (17, 7), (18, 7),
        (14, 8), (15, 8), (16, 8), (17, 8),
        (13, 9), (14, 9), (15, 9), (16, 9),
        (12, 10), (13, 10), (14, 10), (15, 10),
        (11, 11), (12, 11), (13, 11), (14, 11),
        (10, 12), (11, 12), (12, 12), (13, 12),
        (10, 13), (11, 13), (12, 13), (13, 13), (14, 13), (15, 13), (16, 13), (17, 13), (18, 13), (19, 13), (20, 13), (21, 13),
        (10, 14), (11, 14), (12, 14), (13, 14), (14, 14), (15, 14), (16, 14), (17, 14), (18, 14), (19, 14), (20, 14), (21, 14),
        (15, 15), (16, 15), (17, 15), (18, 15), (19, 15), (20, 15),
        (15, 16), (16, 16), (17, 16), (18, 16), (19, 16),
        (14, 17), (15, 17), (16, 17), (17, 17), (18, 17),
        (14, 18), (15, 18), (16, 18), (17, 18),
        (13, 19), (14, 19), (15, 19), (16, 19),
        (13, 20), (14, 20), (15, 20),
        (12, 21), (13, 21), (14, 21),
        (12, 22), (13, 22), (14, 22),
        (11, 23), (12, 23), (13, 23),
        (11, 24), (12, 24),
        (11, 25),
    ]
    for x, y in bolt:
        set_px(x, y, 52, 211, 153, 255)

    # Encode as PNG inside ICO (supported since Windows Vista)
    def png_chunk(chunk_type: bytes, data: bytes) -> bytes:
        chunk = chunk_type + data
        return struct.pack(">I", len(data)) + chunk + struct.pack(">I", zlib.crc32(chunk) & 0xFFFFFFFF)

    raw_rows = bytearray()
    for y in range(h):
        raw_rows.append(0)
        start = y * w * 4
        raw_rows.extend(pixels[start : start + w * 4])

    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    idat = zlib.compress(bytes(raw_rows), 9)
    png_bytes = (
        b"\x89PNG\r\n\x1a\n"
        + png_chunk(b"IHDR", ihdr)
        + png_chunk(b"IDAT", idat)
        + png_chunk(b"IEND", b"")
    )

    ico_header = struct.pack("<HHH", 0, 1, 1)
    ico_entry = struct.pack("<BBBBHHII", w, h, 0, 0, 1, 32, len(png_bytes), 6 + 16)
    out_path.write_bytes(ico_header + ico_entry + png_bytes)
    return out_path
