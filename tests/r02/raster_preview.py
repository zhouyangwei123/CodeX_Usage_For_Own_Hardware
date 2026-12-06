"""Export 200 by 200 firmware rasters as 400 by 400 monochrome PNG previews."""

import argparse
import struct
from pathlib import Path
import zlib


def chunk(kind, data):
    return (struct.pack(">I", len(data)) + kind + data
            + struct.pack(">I", zlib.crc32(kind + data)))


def write_preview(path):
    bitmap = path.read_bytes()
    if len(bitmap) != 5000:
        raise ValueError(f"{path} must contain exactly 5000 bytes")
    doubled = [sum(3 << (2 * bit) for bit in range(8) if value & (1 << bit))
               for value in range(256)]
    rows = bytearray()
    for y in range(200):
        row = b"\0" + b"".join(
            doubled[value].to_bytes(2, "big") for value in bitmap[25*y:25*(y+1)])
        rows.extend(row * 2)
    header = struct.pack(">IIBBBBB", 400, 400, 1, 0, 0, 0, 0)
    png = (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header)
           + chunk(b"IDAT", zlib.compress(rows)) + chunk(b"IEND", b""))
    path.with_suffix(".png").write_bytes(png)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("frames", nargs="+", type=Path)
    for frame in parser.parse_args().frames:
        write_preview(frame)
