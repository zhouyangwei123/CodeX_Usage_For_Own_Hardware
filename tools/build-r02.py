"""Build and seal the B-epaper R0.2 images with the repository's STM32 USB stack."""

import argparse
import hashlib
import importlib.util
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[1]
FW = Path("firmware/STM32G474")
HAL = FW / "Drivers/STM32G4xx_HAL_Driver"
USB = FW / "Middlewares/ST/STM32_USB_Device_Library"
TARGET = 0x04690100


def run(tool, *args):
    """Run a local tool and stop on a failed compilation or conversion."""
    subprocess.run([str(tool), *map(str, args)], cwd=ROOT, check=True)


def build(arm, minor, out):
    """Compile the protected boot and application partitions, then validate their images."""
    spec = importlib.util.spec_from_file_location("sealer", ROOT / "tools/package-usb-firmware.py")
    sealer = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(sealer)
    gcc = arm / "arm-none-eabi-gcc.exe"
    objcopy = arm / "arm-none-eabi-objcopy.exe"
    size = arm / "arm-none-eabi-size.exe"
    core = FW / "Core/Src"
    common = [
        "-mcpu=cortex-m4", "-mthumb", "-mfpu=fpv4-sp-d16", "-mfloat-abi=hard",
        "-Os", "-std=c11", "-Wall", "-Werror", "-ffunction-sections", "-fdata-sections",
        "-DSTM32G474xx", "-DNMT_R02",
        "-Wl,--gc-sections,--fatal-warnings", "-I" + str(FW / "Core/Inc"),
        "-I" + str(FW / "Drivers/CMSIS/Device/ST/STM32G4xx/Include"),
        "-I" + str(FW / "Drivers/CMSIS/Include"),
    ]
    startup = FW / "Core/Startup/startup_stm32g474rbtx.s"
    boot = out / "boot.elf"
    app = out / "app.elf"
    run(gcc, *common, "-DVECT_TAB_OFFSET=0", "-Wa,--defsym,NMT_BOOT_STAGE=1",
        "firmware/bootloader/boot.c", core / "firmware_image.c",
        core / "system_stm32g4xx.c", startup, "-Tfirmware/bootloader/boot.ld",
        "-nostdlib", "-nostartfiles", "-lgcc", "-Wl,-Map=" + str(out / "boot.map"), "-o", boot)

    platform = [
        "stm32g4xx_hal", "stm32g4xx_hal_cortex", "stm32g4xx_hal_gpio",
        "stm32g4xx_hal_rcc", "stm32g4xx_hal_rcc_ex", "stm32g4xx_hal_pwr",
        "stm32g4xx_hal_pwr_ex", "stm32g4xx_hal_pcd", "stm32g4xx_hal_pcd_ex",
        "stm32g4xx_ll_usb", "stm32g4xx_hal_flash", "stm32g4xx_hal_flash_ex",
    ]
    run(gcc, *common, "-flto", "-DUSE_HAL_DRIVER", "-DR02_VERSION_MINOR=" + str(minor),
        *("-I" + str(folder) for folder in (
            HAL / "Inc", HAL / "Inc/Legacy", USB / "Core/Inc", USB / "Class/CDC/Inc",
            FW / "USB_Device/App", FW / "USB_Device/Target")),
        *sorted(path.relative_to(ROOT) for path in (ROOT / "firmware/R02").glob("*.c")),
        "firmware/R02/fatfs/ff.c",
        *(core / name for name in ("system_stm32g4xx.c", "protocol.c", "firmware_update.c", "syscalls.c")),
        *(FW / "USB_Device/App" / name for name in ("usb_device.c", "usbd_cdc_if.c", "usbd_desc.c")),
        FW / "USB_Device/Target/usbd_conf.c",
        *(USB / "Core/Src" / name for name in ("usbd_core.c", "usbd_ctlreq.c", "usbd_ioreq.c")),
        USB / "Class/CDC/Src/usbd_cdc.c",
        *(HAL / "Src" / (name + ".c") for name in platform),
        startup, "-T" + str(FW / "STM32G474RBTX_FLASH.ld"),
        "--specs=nano.specs", "--specs=nosys.specs", "-Wl,-Map=" + str(out / "app.map"), "-o", app)
    run(size, boot, app)
    run(objcopy, "-O", "binary", boot, out / "boot.raw.bin")
    run(objcopy, "-O", "binary", app, out / "app.raw.bin")
    boot_data = sealer.seal((out / "boot.raw.bin").read_bytes(),
                            sealer.BOOT, sealer.APP - sealer.BOOT, 0x42544D4E, TARGET)
    app_data = sealer.seal((out / "app.raw.bin").read_bytes(),
                           sealer.APP, sealer.LIMIT - sealer.APP, 0x41544D4E, TARGET)
    if len(app_data) >= sealer.LIMIT - sealer.APP:
        raise ValueError("Application-R02.bin must fit strictly within the application partition")
    images = {
        "Bootloader-R02.bin": boot_data,
        "Application-R02.bin": app_data,
        "FirstInstall-R02.hex": sealer.hex_image([
            (sealer.BOOT, boot_data), (sealer.APP, app_data)
        ]).encode("ascii"),
    }
    for name, content in images.items():
        (out / name).write_bytes(content)
    facts = {"board": "B-EPAPER-R02", "target": hex(TARGET), "version": "0." + str(minor),
             "application_end": hex(sealer.LIMIT), "files": {
                 name: {"bytes": len(data), "sha256": hashlib.sha256(data).hexdigest()}
                 for name, data in images.items()
             }}
    serialized = json.dumps(facts, indent=2) + "\n"
    (out / "firmware-manifest.json").write_text(serialized, encoding="utf-8")
    print(serialized, end="")


def main():
    """Parse an explicit compiler path and write the versioned package under artifacts."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--arm-bin", required=True, type=Path)
    parser.add_argument("--version-minor", type=int, default=18, choices=range(1, 256), metavar="1..255")
    args = parser.parse_args()
    out = ROOT / "artifacts/r02-firmware" / ("0." + str(args.version_minor))
    out.mkdir(parents=True, exist_ok=True)
    build(args.arm_bin.resolve(strict=True), args.version_minor, out)


if __name__ == "__main__":
    main()
