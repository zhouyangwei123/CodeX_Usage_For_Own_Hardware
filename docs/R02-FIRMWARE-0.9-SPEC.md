# R0.2 嵌入式固件 App 0.9 设计规范（内置离线静态页 + SPI1 DMA TF 卡读卡器模式）

适用主控：`STM32G474CCT6`（LQFP-48，256 KiB 双 Bank Flash，128 KiB SRAM），应用分区 `0x08002000..0x0800FFFF`（上限 `57,344` 字节）。

---

## 1. 硬件工程包核定引脚（不可更改）

| 功能域 | MCU 引脚 | 网络名 | 配置与说明 |
| --- | --- | --- | --- |
| 侧键（恢复/交互） | `PA0` | `KEY1_N` | 低电平有效，内部 + 外部 10k 上拉；Bootloader DFU 恢复键 |
| 状态黄灯 | `PA1` | `WAIT_LED` | `TIM2_CH2` (AF1) PWM，500 Hz |
| USB FS | `PA11` / `PA12` | `USB_DM` / `USB_DP` | USB 2.0 FS（48 MHz 来自 HSI48 + CRS） |
| 墨水屏 SPI2 | `PB0,PB1,PB2,PB10,PB11,PB13,PB15` | `EPD_*` | 与 TF 卡完全独立，互不争用总线 |
| **TF 卡片选** | `PA4` | `SD_CS_M` | 软件控制 GPIO 输出 → U6 → `SD_CS` |
| **TF 卡时钟** | `PA5` | `SD_CLK_M` | `SPI1_SCK` (AF5) → U6 → R21 22Ω → `SD_CLK` |
| **TF 卡 MISO** | `PA6` | `SD_MISO_M` | `SPI1_MISO` (AF5) ← U6 ← `SD_DO` |
| **TF 卡 MOSI** | `PA7` | `SD_MOSI_M` | `SPI1_MOSI` (AF5) → U6 → `SD_DI` |
| **TF 电源使能** | `PB6` | `SD_EN` | 高电平使能 U5 `TLV75533PDRVR`（500 mA 独立 LDO → `VSD3V3`） |
| **TF 卡插卡检测** | `PB7` | `SD_CD_N` | 输入浮空（外部 47k R13 上拉至 `3V3`），**低电平表示卡已插入** |
| **TF 隔离缓冲使能** | `PB9` | `SD_OE_N` | 低电平使能 U6 `74LVC125APW`（外部 47k R14 上拉至 `VSD3V3`） |

**DMAMUX1 请求号**（来自 `stm32g4xx_hal_dma.h`）：
- `DMA_REQUEST_SPI1_RX = 10U`
- `DMA_REQUEST_SPI1_TX = 11U`

---

## 2. 功能一：内置离线静态页（Page 4）与离线单击切换

1. **资源打包（`tools/pack-r02-static.py`）**
   - 读取 `host/assets/wechat-qr.bin`（`5,000` 字节 1-bit 位图），生成 `firmware/R02/static_qr_raster.h`（使用简洁紧凑的 PackBits/RLE 压缩编码，大幅节约 Flash；解码函数放在 `pages.c` 中，解码输出严格逐字节等于原 `5,000` 字节）。
2. **页槽管理与离线单击切换（`firmware/R02/paper.h`、`firmware/R02/pages.c`）**
   - 定义 `R02_STATIC_PAGE = 4`，`R02_TOTAL_PAGES = 5`；保留 `R02_NOTE_PAGE = 2`、`R02_STARTUP_PAGE = 3`。
   - 初始化 `r02_pages_init()` 时，将 `present |= (1u << R02_STATIC_PAGE)` 并计算 `page_crc[R02_STATIC_PAGE]`（从静态 RLE 解码计算，避免额外常驻 5 KB RAM）；`Page 0/1` 在未收到上位机推送前 `present` 位为 `0`。
   - **单击切换逻辑**：
     - 保持联机时「双击跳 Page 3、单击返回 `return_page`」的既有行为；
     - 其余情况下，单击按顺序寻找下一个 `present` 标志为 `1` 的页面（`0 → 1 → 2 → 4 → 3 → 0` 跳过空页）。
     - **典型离线体验（未连电脑）**：上电自动展示 Page 3（统计/启动页，3 秒后因为 Page 0 未就绪而停留在 Page 3）；此后每次单击 `PA0` 在 **Page 3（统计启动页）→ Page 4（内置微信二维码）→ Page 2（若 Flash 中存有离线便签）→ Page 3** 之间顺畅切换，彻底告别空白页！
     - **典型联机体验**：Page 0/1 就绪时，单击依次经过 `Page 0 → Page 1 → Page 2 (若有) → Page 4 (内置二维码) → Page 0`，双击直达 Page 3。
   - **2 秒长按手势（`KEY_LONG_MS = 2000`）**：
     - 在 `r02_pages_key()` 中新增 `KEY_LONG_HELD` 状态：持续按下 `PA0` 达到 `2000 ms` 触发一次长按事件（可通过 `r02_pages_take_long_press()` 查询消费），松手时不再触发单击或双击。原有的 `25 ms` 去抖与 `400 ms` 双击窗口保持严格兼容。

---

## 3. 功能二：TF 卡读卡器模式（USB MSC + 硬件 SPI1 DMA + 闲时低优刷屏）

1. **系统时钟与外设对齐（64 MHz PLL）**
   - `SystemClock_Config()` 配置 PLL：`HSI 16 MHz` → `PLLM=1, PLLN=8, PLLR=2` → `SYSCLK = HCLK = PCLK1 = PCLK2 = 64 MHz`（`FLASH_LATENCY_2`）；`HSI48` + USB CRS 保持独立供给 USB 48 MHz。
   - `start_led_pwm()` 使用 `HAL_RCC_GetPCLK1Freq()` 动态计算 `TIM2->PSC`，确保仍为精准 500 Hz。
   - `panel.c` 中 `SPI2->CR1` 波特率分频设配 64 MHz（`BR = 3` 即 `/16` = 4 MHz），确保 SSD1681 驱动时序稳健。
2. **安全供电与 SPI1 DMA 驱动（`firmware/R02/sdcard.c` / `.h`）**
   - **上电时序**：保持 `PB9 (SD_OE_N)` 高阻/上拉高 → 配置 `PA4=HIGH`、`PA5/6/7` AF5 → 拉高 `PB6 (SD_EN=1)` → 延时 `20 ms` 等 `VSD3V3` 稳压 → 拉低 `PB9 (SD_OE_N=0)` 使能缓冲器 → 延时 `2 ms`。
   - **断电时序（防倒灌）**：拉高 `PA4`，关闭 `SPI1`/`DMA1` → 将 `PB9 (SD_OE_N)` 与 `PA4/5/6/7` 全部设为 Analog 无上下拉（高阻态）→ 最后拉低 `PB6 (SD_EN=0)` 断电。
   - **卡检测**：`PB7 (SD_CD_N)` 50 ms 去抖，低电平有卡。
   - **SD SPI 协议**：`<= 400 kHz` 初始化（`/256` = 250 kHz）发送 80+ 时钟 → `CMD0` → `CMD8` → `CMD55+ACMD41` → `CMD58`（识别 SDHC/SDXC 块寻址）→ `CMD16`（SDSC 设 512 B）→ `CMD9`（解析 CSD v1/v2 容量扇区数）→ 切至 `16 MHz`（`/4`）配合 `DMA1 Ch1/Ch2` 执行 `CMD18`/`CMD25` 多块读写与超时恢复。
3. **CDC ↔ MSC 纯模式切换与标准 USB MSC BOT（`firmware/R02/usb_msc.c` / `reader.c`）**
   - 长按 `PA0` 2 秒在 **普通模式（CDC `PID 0x5740`）** 与 **读卡器模式（MSC `PID 0x5720`）** 之间切换：
     - 切换流程：`USBD_Stop` → `120 ms` 断开脉冲 → 切换 USB 类回调/描述符 → `USBD_Start`。
     - 退出读卡器模式时：等待当前传输收尾 → 停止 USB → 安全关闭 TF 卡供电 → 切回 CDC → 立即恢复刷新当前正常页面。
   - **USB IRQ 零阻塞原则**：USB 中断仅接收 CBW 并把读写请求标记给主循环；所有 `SPI1 DMA` 读写卡均在主循环 `r02_reader_poll()` 完成，随后回发数据或 CSW，绝不阻塞 USB 中断！
   - 使用 `4 KiB`（8 扇区）静态传输缓冲实现多块流水线读写；完整支持 Windows 10/11 所需的 `INQUIRY / TEST_UNIT_READY / REQUEST_SENSE / READ_CAPACITY_10 / READ_FORMAT_CAPACITIES / MODE_SENSE_6 / MODE_SENSE_10 / READ_10 / WRITE_10 / VERIFY_10 / SYNCHRONIZE_CACHE_10 / START_STOP_UNIT / PREVENT_ALLOW_MEDIUM_REMOVAL` 及 `BOT_RESET / GET_MAX_LUN`，正确处理无卡、热插拔 `UNIT_ATTENTION` 与系统安全弹出（`EJECTED`）。
4. **静态状态屏幕 + 严格闲时低优先级刷新（`firmware/R02/reader_ui.c` / `.h`）**
   - 200×200 1-bit 状态页面：顶部黑底反白 **`TF CARD READER`**；大号加粗状态 **`READY` / `NO CARD` / `EJECTED` / `CARD ERR`**；容量与卡型（如 `SIZE  31.9 GB` / `SDHC`）；累计 **`READ`** 与 **`WRITE`** 数据量；底部 **`HOLD KEY 2S EXIT`**。
   - **刷新策略**：
     - 进入读卡器模式时先初始化卡并在 USB 枚举前刷新一次初始状态屏；
     - **传输进行中绝对不刷墨水屏**（黄灯 `500 ms` 快呼吸指示活动；空闲 `2000 ms` 慢呼吸；无卡/错误 `50%` 常亮）；
     - 仅当 **当前无在途命令 && 距离上次读写 `>= 2000 ms` && 距离上次刷屏 `>= 5000 ms` && 新位图 CRC32 与已显 CRC32 不同** 时，才执行低优先级刷屏，且刷屏等待 `idle()` 期间持续喂给按键与 USB 轮询。
