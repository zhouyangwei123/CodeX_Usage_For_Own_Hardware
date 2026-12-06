"""First SWD install on a blank R0.2. Subsequent updates use USB."""

import argparse
import importlib.util
from pathlib import Path
import re
import subprocess

BOOT = 0x08000000
APP = 0x08002000
BANK2 = 0x08040000
BANK_SIZE = 128 * 1024


def install(args):
    spec = importlib.util.spec_from_file_location(
        "sealer", Path(__file__).with_name("package-usb-firmware.py"))
    sealer = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(sealer)
    images = []
    for name, base, length, magic in (
        ("Bootloader-R02.bin", BOOT, APP - BOOT, 0x42544D4E),
        ("Application-R02.bin", APP, sealer.LIMIT - APP, 0x41544D4E),
    ):
        source = (args.package / name).resolve(strict=True)
        data = source.read_bytes()
        if sealer.seal(data, base, length, magic, 0x04690100) != data:
            raise ValueError(f"Invalid sealed R0.2 image: {source}")
        images.append((source, base, data))
    args.evidence.mkdir(parents=True)
    connection = ["-c", "port=SWD", "sn=" + args.probe, "mode=HOTPLUG", "freq=950"]
    uid = " ".join(args.uid).upper()

    def command(name, *operations):
        result = subprocess.run([str(args.programmer), *connection, *map(str, operations)],
                                capture_output=True, timeout=90)
        output = (result.stdout + result.stderr).decode("utf-8", errors="replace")
        (args.evidence / (name + ".txt")).write_text(output, encoding="utf-8")
        if result.returncode or re.search(r"^\s*Error\b", output, re.M | re.I):
            raise OSError(f"{name} failed, see {args.evidence}")
        return output

    def read(name, address, length):
        destination = (args.evidence / (name + ".bin")).resolve()
        command(name, "-u", hex(address), length, destination)
        data = destination.read_bytes()
        if len(data) != length:
            raise OSError(f"Incomplete readback at {address:#010x}")
        return data

    def check_identity(name):
        output = command(name, "-r32", "0x1FFF7590", 12)
        if (not re.search(r"Device ID\s*:\s*0x469\b", output)
                or not re.search(r"NVM size\s*:\s*256 KBytes\b", output)
                or not re.search(r"0x1FFF7590\s*:\s*" + re.escape(uid) + r"\b", output, re.I)):
            raise OSError("Unexpected MCU, capacity or UID")

    def options(name):
        output = command(name, "-ob", "displ")
        return {key: int(value, 16) for key, value in
                re.findall(r"^\s*(\w+)\s*:\s*0x([0-9A-Fa-f]+)\b", output, re.M)}

    check_identity("identity-before")
    before = options("options-before")
    for field, expected in (("RDP", 0xAA), ("DBANK", 1), ("BFB2", 0), ("BOOT_LOCK", 0),
                            ("IWDG_SW", 1), ("WWDG_SW", 1), ("SEC_SIZE1", 0), ("SEC_SIZE2", 0)):
        if before.get(field) != expected:
            raise OSError(f"Unexpected option {field}")
    for area in ("WRP1A", "WRP1B", "WRP2A", "WRP2B", "PCROP1", "PCROP2"):
        if before[area + "_STRT"] <= before[area + "_END"]:
            raise OSError(f"Active protection in {area}")
    blank = b"\xff" * BANK_SIZE
    bank1 = read("before-bank1", BOOT, BANK_SIZE)
    bank2 = read("before-bank2", BANK2, BANK_SIZE)
    if bank1 != blank or bank2 != blank:
        raise OSError("First install requires both banks blank, full backup was saved")

    check_identity("identity-at-write")
    expected = bytearray(bank1)
    for source, base, data in images:
        command("write-" + source.stem, "-w", source, hex(base), "-v")
        offset = base - BOOT
        expected[offset:offset + len(data)] = data
    if read("after-bank1", BOOT, BANK_SIZE) != expected or read("after-bank2", BANK2, BANK_SIZE) != bank2:
        raise OSError("Full-bank readback differs from the installation plan")

    check_identity("identity-at-protection")
    command("protect-boot", "-ob", "WRP1A_STRT=0", "WRP1A_END=3")
    before.update(WRP1A_STRT=0, WRP1A_END=3)
    if options("options-after") != before:
        raise OSError("Option readback differs from the planned WRP1A change")
    command("reset", "-rst")
    print(f"Verified initial installation and boot write protection. Evidence: {args.evidence}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--programmer", type=Path, required=True)
    parser.add_argument("--package", type=Path, required=True)
    parser.add_argument("--evidence", type=Path, required=True)
    parser.add_argument("--probe", required=True)
    parser.add_argument("--uid", nargs=3, required=True)
    install(parser.parse_args())
