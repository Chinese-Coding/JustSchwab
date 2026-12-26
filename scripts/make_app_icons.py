#!/usr/bin/env python3
"""Render the JustSchwab mark into PNG and multi-size Windows ICO files."""

import struct
import zlib
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "src" / "JustSchwab" / "Assets"


def inside_round_rect(x: float, y: float, left: float, top: float,
                      right: float, bottom: float, radius: float) -> bool:
    qx = max(left + radius - x, 0, x - (right - radius))
    qy = max(top + radius - y, 0, y - (bottom - radius))
    return qx * qx + qy * qy <= radius * radius


def pixel(x: float, y: float) -> tuple[int, int, int, int]:
    if not inside_round_rect(x, y, 10, 10, 246, 246, 56):
        return 0, 0, 0, 0
    t = (x + y) / 512
    start, end = (29, 85, 190), (52, 120, 228)
    bg = tuple(round(a + (b - a) * t) for a, b in zip(start, end))
    bars = ((64, 139, 94, 194), (107, 100, 137, 194), (150, 64, 180, 194))
    if any(inside_round_rect(x, y, *rect, 7) for rect in bars):
        return 255, 255, 255, 255
    return *bg, 255


def png(size: int) -> bytes:
    scale = 2
    raw = bytearray()
    for y in range(size):
        raw.append(0)
        for x in range(size):
            samples = [pixel((x + (sx + .5) / scale) * 256 / size,
                             (y + (sy + .5) / scale) * 256 / size)
                       for sy in range(scale) for sx in range(scale)]
            for channel in range(4):
                raw.append(sum(p[channel] for p in samples) // len(samples))
    def chunk(kind: bytes, data: bytes) -> bytes:
        body = kind + data
        return struct.pack(">I", len(data)) + body + struct.pack(">I", zlib.crc32(body) & 0xffffffff)
    return (b"\x89PNG\r\n\x1a\n" +
            chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) +
            chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b""))


def main() -> None:
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT / "justschwab-icon.png").write_bytes(png(256))
    sizes = (16, 24, 32, 48, 64, 128, 256)
    images = [png(size) for size in sizes]
    header_size = 6 + 16 * len(sizes)
    directory = bytearray(struct.pack("<HHH", 0, 1, len(sizes)))
    offset = header_size
    for size, image in zip(sizes, images):
        directory += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0,
                                 1, 32, len(image), offset)
        offset += len(image)
    (OUT / "justschwab-icon.ico").write_bytes(bytes(directory) + b"".join(images))


if __name__ == "__main__":
    main()
