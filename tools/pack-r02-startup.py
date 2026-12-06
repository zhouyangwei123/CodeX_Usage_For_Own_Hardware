"""Pack the default 200 by 200 host preview into a byte-aligned C raster."""

import argparse
from pathlib import Path

STRIDE = 25
HEIGHT = 200


def header(bitmap):
    if len(bitmap) != STRIDE * HEIGHT:
        raise ValueError("Expected a 200 by 200 monochrome bitmap")
    ink = [divmod(index, STRIDE)
           for index, value in enumerate(bitmap) if value != 0xff]
    first_y = min(y for y, _ in ink)
    end_y = max(y for y, _ in ink) + 1
    first_byte = min(x for _, x in ink)
    end_byte = max(x for _, x in ink) + 1
    pixels = b"".join(bitmap[y * STRIDE + first_byte:y * STRIDE + end_byte]
                      for y in range(first_y, end_y))
    lines = [
        "/* Default startup card from PaperRender.Startup. See tools/pack-r02-startup.py. */",
        "#define STARTUP_X_BYTE " + str(first_byte) + "u",
        "#define STARTUP_Y " + str(first_y) + "u",
        "#define STARTUP_ROW_BYTES " + str(end_byte - first_byte) + "u",
        "#define STARTUP_ROWS " + str(end_y - first_y) + "u",
        "static const uint8_t startup_raster[] = {",
    ]
    for i in range(0, len(pixels), 16):
        lines.append("    " + ", ".join(f"0x{value:02x}" for value in pixels[i:i + 16]) + ",")
    return "\n".join(lines + ["};", ""])


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("bitmap", type=Path)
    parser.add_argument("destination", type=Path)
    args = parser.parse_args()
    args.destination.write_bytes(header(args.bitmap.read_bytes()).encode("ascii"))
