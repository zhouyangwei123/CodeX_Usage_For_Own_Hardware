# R0.2 固件 App 0.9

目标板为 B-EPAPER-R02，主控为 STM32G474CCT6（LQFP-48）。App 分区为 `0x08002000–0x0800FFFF`，容量 57,344 字节。App 0.9 封装镜像为 **38,800 字节**，剩余 **18,544 字节**。启动程序仍使用 Boot 1.0 的 R0.2 镜像布局。发布目录为 `artifacts/r02-firmware/0.9/`。

## 接线和时序

| 功能 | MCU 引脚 | 信号及配置 |
| --- | --- | --- |
| 侧键 | PA0 | KEY1_N，低有效，内部上拉和外部 10 kΩ 上拉 |
| 黄灯 | PA1 | WAIT_LED，TIM2_CH2 AF1，500 Hz PWM |
| USB FS | PA11 / PA12 | USB_DM / USB_DP，HSI48 + CRS |
| 墨水屏 | PB0、PB1、PB2、PB10、PB11、PB13、PB15 | EPD_CS、DC、RESET、BUSY、ENABLE、SCK、MOSI，SPI2 4 MHz |
| TF 片选 | PA4 | SD_CS_M，GPIO，低有效 |
| TF 总线 | PA5 / PA6 / PA7 | SD_CLK_M / SD_MISO_M / SD_MOSI_M，SPI1 AF5 |
| TF 电源 | PB6 | SD_EN，高有效，连接 U5 TLV75533 |
| TF 卡检测 | PB7 | SD_CD_N，浮空输入，外部 47 kΩ 上拉至 3V3，低有效，去抖 50 ms |
| TF 隔离缓冲 | PB9 | SD_OE_N，外部 47 kΩ 上拉至 VSD3V3，拉低使能 U6 74LVC125 |

系统及外设总线由 HSI16 经 PLL 运行于 64 MHz。TF 上电前释放 PB9，置高片选并配置 SPI1，再使能 PB6。延时 20 ms 后拉低 PB9，再等 2 ms 后开始初始化。断电前置高片选，关闭 SPI1 和 DMA，再将 PB9、PA4–PA7 配置成无上下拉的模拟输入，最后拉低 PB6。SPI1 以 250 kHz 初始化，以 16 MHz 传输，使用 DMA1 Ch1/Ch2 和 DMAMUX1 请求 10/11。卡协议支持 CSD v1/v2、SDSC 字节寻址和 SDHC/SDXC 块寻址。[SD Association Physical Layer Simplified Specification](https://www.sdcard.org/downloads/pls/)

## 操作

- 离线启动显示 Page 3。单击按照 Page 3 → Page 4 → 已保存的 Page 2 → Page 3 切换，自动跳过缺失的便签。Page 4 解码后与 `host/assets/wechat-qr.bin` 的 5,000 字节逐字节一致。
- CDC 联机且收到动态页后，单击经过可用的 Page 0 → Page 1 → Page 2 → Page 4 → Page 0。双击在第二次短按释放后直达 Page 3，单击回到此前的页面。第二次按住达到 2 秒时触发长按，释放时不再切页。
- 长按 2 秒切换 CDC `0483:5740` 与 MSC `0483:5720`，USB 断开至少 120 ms。进入 MSC 时，先检测并初始化 TF 卡，再绘制状态页并开始 USB 枚举。退出 MSC 时，停止接收新的 CBW，等待已接收命令收尾。若主机停止推进数据或状态阶段达 2 秒，结束 USB 会话。随后安全关闭 TF 电源并恢复 CDC 和原页面。
- MSC 为单 LUN、SCSI Transparent、Bulk-Only Transport。读写使用 4 KiB 数据缓冲，每批最多 8 个扇区。卡操作在主循环完成。状态屏只在没有在途命令、距上次读写至少 2 秒、距上次刷屏至少 5 秒且图像变化时刷新。刷新期间仍处理按键和 USB 控制事件，新收到的 CBW 等待该次刷新完成后再进入数据阶段。[USB-IF Mass Storage Bulk-Only Transport 1.0](https://usb.org/document-library/mass-storage-bulk-only-10)

## 构建和离线验证

~~~powershell
$arm = 'D:\Software\Code\ST\STM32CubeIDE_1.15.1\STM32CubeIDE\plugins\com.st.stm32cube.ide.mcu.externaltools.gnu-tools-for-stm32.12.3.rel1.win32_1.0.200.202406191623\tools\bin'
python tools/pack-r02-static.py
python tools/build-r02.py --arm-bin $arm --version-minor 9
.\host\build.ps1
.\tests\r02\run.ps1 -FirmwareDirectory artifacts\r02-firmware\0.9
~~~

| 文件 | 字节数 | SHA-256 |
| --- | ---: | --- |
| `Application-R02.bin` | 38,800 | `7e7f8b0356c88902ac77a9983e9942dc144e070d984ecb5fc6036bd21b7e6bf0` |
| `Bootloader-R02.bin` | 1,928 | `910301d3dec3b80458f4856678efa5a7dd42dc9848ffd993d049779bfb9859da` |
| `FirstInstall-R02.hex` | 112,036 | `68c6131d7af58b9ff72ca43d8ff6b615cdef568a6a4c6cb78cb5089abd40c408` |

ARM GCC 12.3.1、上位机构建和完整离线测试均以零警告、零错误完成。离线测试覆盖页面及按键、Flash 日志、灯效、模拟 MSC/SCSI 读写与复位、热插拔、弹出、闲时刷新规则，以及上位机与模拟设备的升级和界面回归。预览位于 `artifacts/r02-tests/firmware-static-qr.png` 和 `artifacts/r02-tests/firmware-reader-screen.png`，均为 2 倍像素预览，旁有对应 5,000 字节原始帧。

验证范围为编译、镜像检查和离线模拟。实板 USB 枚举、SPI/DMA 波形、TF 兼容性及墨水屏时序待硬件验收。
