# R0.2 固件 App 0.8 / Boot 1.0

适用于 STM32G474CCT6 的 R0.2 墨水屏样板。应用源码在 `firmware/R02/`。启动程序在 `firmware/bootloader/`，由 `NMT_R02` 选择 PA0 恢复键及 256 KiB Flash 目标。现有 Host 0.6.16 可通过 USB 同步页面、驱动黄灯及更新应用固件。

在 Windows 上用原版 GNU Tools for STM32 14.3.rel1（GCC 14.3.1）和 Python 构建。运行离线测试另外需要 PATH 上的原生 GCC。

```powershell
python tools/build-r02.py --arm-bin '<ARM GCC 的 bin 目录>' --version-minor 8
./tests/r02/run.ps1 -FirmwareOnly
```

构建输出位于 `artifacts/r02-firmware/0.8/`。在已安装 R0.2 启动程序的板上，用上位机的 USB 固件升级入口选取 `Application-R02.bin`。空白板首装可使用 `tools/install-r02.py` 验证目标身份、两个 Flash Bank 与启动区写保护。

| 构建文件 | 字节数 | SHA-256 |
| --- | ---: | --- |
| `Application-R02.bin` | 25152 | `411ec87535cda3a00c4d7aec380357eeea308bb51b8e2a79f93c6410c97e1918` |
| `Bootloader-R02.bin` | 1928 | `8518cebd4485102efadb6b2dc1c43d3cd0bcf9cb5d2c9ab682f6b1a030158d39` |
| `FirstInstall-R02.hex` | 74504 | `b3c59676fdc1f3482033124b7b6d39883822bc2964b321f0ac757a494b989854` |

三个构建文件均与 2026-11-29 留存的 0.8 构建逐字节一致。应用镜像也与同日 USB 更新后的实板回读一致。
