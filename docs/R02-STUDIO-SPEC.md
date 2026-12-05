# B-EPAPER-R02 上位机三阶段扩展设计与实现规范

> 本文记录 R0.2 Studio 的初版设计。当前槽位、额度卡及验证结果见 [Stage 5 验证记录](R02-STAGE5-VERIFICATION.md)。

本规范面向 `CodeX_Usage_For_Own_Hardware`（基于 `v0.6.16` / `feat/epaper-r02-pixel`），在**不修改 R0.2 固件**的前提下，通过上位机完成三阶段能力升级。

---

## 0. 硬件约束与 1-bit 清晰字体基线（全局强制）

1. **硬件规格**
   - 型号：`B-EPAPER-R02`，`200×200` 像素 1-bit 黑白墨水屏（每帧固定 `5000` 字节，`0xFF` = 白底，`0` bit = 黑墨水）。
   - **刷新耗时**：约 **2 秒全屏黑白反转闪烁刷新**。
   - **物理页槽**：
     - Page 0 / Page 1：动态统计页（`show=false` 后台静默写入）。
     - Page 2：动态页 / 便签页（**唯一支持 `show=true` 立即强制切屏刷新**）。
     - Page 3：板载 Flash 持久化启动页（掉电/关机常显，元数据上限 `120` UTF-8 字节）。
2. **禁止无效刷新（Zero-Wasted-Refresh）**
   - 页面头部/正文**严禁**出现跳动的时分秒（`HH:mm`）或实时倒计时；统一使用日期 `MM/dd` 与**固定重置时刻**（如 `14:30`、`12/09`），确保额度未变化时像素 CRC32 保持一致（0 次额外闪屏）。
3. **1-bit 字体清晰度准则（严禁模糊/断笔/缺字）**
   - **所有中文与通用 UI 字符**：必须优先使用内置 `Round16`（`16×16` 人工精调点阵字体）。**禁止**将 `< 22px` 的中文通过 GDI+ `GraphicsPath` 抗锯齿二值化。
   - **禁止向 `Round16` 传入缺失字符**（例如 `↻`、`≥` 等需提前检查或避免使用；重置图标必须用自绘 1-bit 像素图标）。建议在 `PaperRender` 暴露内部辅助 `internal static bool HasGlyph(char c)` 并在单元测试中对所有固定界面文案做全字形校验。
   - **超清晰加粗小号 ASCII/数字（`PaperPixelFont.cs`）**：
     - 在 `host/src/Paper/PaperPixelFont.cs` 手工定义高对比度 **1-bit 点阵加粗等宽/紧凑字体**：
       - `PixelBold6x9`（或 `5x9`/`6x9` 可变宽，竖笔划尽可能 `2px` 宽或清晰 `1px` 粗体字形）：覆盖 `0-9`, `A-Z`, `a-z`, `%`, `:`, `/`, `-`, `.`, `!`, `+`, `=`, `(`, `)`, `|` 及空格，保证 `CODEX`, `ANTIGRAVITY`, `5H`, `7D`, `84%`, `14:30`, `12/09`, `DATE`, `TOTAL`, `IN/OUT`, `SESSIONS`, `CODEX / AGY`, `TOKENS` 在 `200×200` 1:1 屏幕上**锐利饱满、无任何灰度毛刺与断笔**。
       - 可选支持 `scale=2`（`12×18`）用于中等强调数字。
   - **超大号数字（`>= 22px` 高度）**：继续使用 `Bahnschrift Bold` `GraphicsPath`（`Canvas.Number`），仅在高度 `>= 22px` 时使用（笔画厚 3~4px）。
   - **自定义 1-bit 像素图标（`PaperPixelIcons`）**：
     - `7×7` 或 `9×9` 环形刷新箭头图标（替代 `↻`）；
     - `20×20` 像素新月 + 3 颗十字像素星（用于日报风格启动页）；
     - 双线边框印章框（用于小票风格动态评语印章）。

---

## 第一阶段：Codex + Antigravity 联合额度仪表盘（方案 A）& 1-bit 抖动编码热力图

### 1.1 `AntigravityQuota` 扩展与共享服务 `AntigravityQuotaService`
- 修改 `host/src/Quota/AntigravityQuota.cs`：
  - 保留原有 `AntigravityQuota(decimal fiveHourFraction, decimal weeklyFraction)` 构造函数以兼容已有调用与测试。
  - 新增重载构造函数及只读属性：
    - `DateTimeOffset? FiveHourResetsAt`
    - `DateTimeOffset? WeeklyResetsAt`
    - `DateTimeOffset ObservedAt`
    - `bool IsStale`
  - 扩展 `Parse(string json)` / `ReadBucket`：解析每个 bucket 可选字段 `"reset_time"`（ISO-8601 UTC 字符串），使用 `DateTimeOffset.TryParse(..., CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out ts)`；若解析结果 `ts.Year <= 1971`（如 `1970-01-01T00:00:00Z` 哨兵值）则视为 `null`。
- 新增 `host/src/Quota/AntigravityQuotaService.cs`（线程安全、非阻塞后台轮询器）：
  - 由 `TrayApp` 统一持有与释放生命周期（避免 `QuotaHudForm` 与 `PaperSync` 各自重复拉起 `agy.exe`）。
  - 支持注入自定义读取委托 `Func<AntigravityQuota>`（便于测试），默认使用 `AntigravityQuota.ReadCurrent`。
  - 默认轮询周期 180 秒；暴露 `Current`、`RefreshNowAsync()`、`event Action Changed`。
  - 瞬时失败时保留上一次已知额度并标记 `IsStale = true`（不把有效额度清空为 null）。
  - 更新 `QuotaHudForm` 与 `PaperSync` 接入该共享服务。

### 1.2 联合额度仪表盘 — 方案 A（`PaperRender.QuotaDual`）
- 保留原 `PaperRender.Quota(QuotaSnapshot, DateTimeOffset)` 方法（保证历史测试不破坏）。
- 新增 `public static byte[] QuotaDual(QuotaSnapshot codex, AntigravityQuota antigravity, DateTimeOffset now, bool showReset = true)`：
- **精确 `200×200` 像素坐标布局**：
  - **顶部栏 (`y=2..22`)**：
    - `Round16` `"AI 额度"` 绘制于 `(8, 2)`；
    - `PixelBold` 日期 `"MM/dd"`（本地时间）右对齐于 `x=192, y=6`；
    - `2px` 实线横线：`y=21..22, x=8..191`。
  - **CODEX 卡片 (`y=26..106`)**：
    - 顶部行 (`y=27..45`)：黑底圆角胶囊 `(8, 27, 56, 17)` 内居中绘制白色加粗像素字 `"CODEX"`。
    - 右侧：若 `5H < 20` 或 `7D < 20`，绘制黑底反白警示徽标 `"LOW"` + 右对齐加粗 `"7D XX%"`；正常情况使用粗体大字或 `PixelBold` `scale=2` 绘制 `"68%"`（或 `"7D 68%"`）确保与胶囊高度协调、绝不重叠。
    - `5H` 进度行 (`y=52..71`)：
      - 左侧 `PixelBold` `"5H"` at `(8, 55)`；
      - 进度条框 `(30, 54, barW, 13)`，`barW = showReset ? 74 : 114`（1px 边框 + 内边距 1px + 内部使用 **75% 致密斜点阵填充**以区分短周期）；
      - 百分比（如 `"84%"`）右对齐于 `showReset ? 139 : 192`；
      - 若 `showReset == true`：绘制 `7×7` 像素环形重置图标 + `PixelBold` 本地时间 `"HH:mm"`（未知则 `"--"`）右对齐于 `x=192`。
    - `7D` 进度行 (`y=79..98`)：
      - 左侧 `PixelBold` `"7D"` at `(8, 82)`；
      - 进度条框 `(30, 81, barW, 13)`，内部使用 **纯黑实心填充**；
      - 百分比右对齐于 `showReset ? 139 : 192`；
      - 若 `showReset == true`：绘制 `7×7` 像素环形重置图标 + `PixelBold` 本地日期 `"MM/dd"`（未知则 `"--"`）右对齐于 `x=192`。
  - **中线分割 (`y=109`)**：虚线 `x=8..191`（3px 黑 / 3px 白）。
  - **ANTIGRAVITY 卡片 (`y=114..195`)**：
    - 顶部行 (`y=115..133`)：黑底圆角胶囊 `(8, 115, 92, 17)` 内绘制白色加粗像素字 `"ANTIGRAVITY"`。右侧对称展示警示/余量。
    - `5H` 进度行 (`y=140..159`) 与 `7D` 进度行 (`y=167..186`) 与 CODEX 完全对称；当 `antigravity == null` 时展示 `"--"` 与空进度条。

### 1.3 编码热力图（`PaperRender.Heatmap`）
- 新增 `public static byte[] Heatmap(UsageReport report, DateTimeOffset now, string mode = "70d")`：
- 实现 5 级 1-bit 有序抖动填充（`0`=白底细框，`1`=25% 疏点阵，`2`=50% 棋盘格，`3`=75% 密点阵，`4`=100% 纯黑实心）。
- **默认模式 `"70d"`（近 10 周日热力图）**：
  - 顶部栏：`Round16` `"编码热力"` at `(8, 2)`，右对齐 `Round16` `"近10周"` at `x=192, y=2`；`2px` 实线 `y=21..22`。
  - 左侧星期标签：`Round16` `"一"`, `"三"`, `"五"`, `"日"` 分别置于行 0/2/4/6（`x=8`，行距 `32px`，绝不粘连）。
  - 热力矩阵：起点 `(28, 28)`，10 列 × 7 行，格子 `14×14 px`，步距 `16px`（共 `158×110 px`）。**今日所在格**外加 `1px` 双层高亮外框（或反白角标）。
  - 图例条 (`y=144..159`)：`Round16` `"少"` + 5 个 `9×9 px` 抖动样本块 + `"多"`。
  - 底栏 (`y=164` 实线分隔，`y=170..192`)：左侧 `Round16` `"连签"` + `PixelBold` `"{streak}天"`（注意确认 `"天"` 字在 `Round16` 中存在）；右侧右对齐 `PixelBold` `"7D:{week} TODAY:{today}"` 或 `Round16`+`PixelBold` 组合 `"周4.8M 今620K"`，严格控制总宽度避免重叠。
- **可选模式 `"24h"`（今日 24h 时段热力 + 近 14 天趋势）**：
  - 顶部栏：`Round16` `"今日活跃"` + 右对齐 `PixelBold` `"MM/dd"`，`2px` 实线 `y=21..22`。
  - 上半区 (`y=28..84`)：2 行 × 12 列（`00-11` 与 `12-23`），左侧 `PixelBold` 标签 `"00-11"` / `"12-23"`，右侧 12 个 `9×15 px` 抖动块 + 刻度 `0`, `6`, `11`。
  - 下半区 (`y=92..158`)：虚线分隔后绘制近 14 天垂直柱状图（今日实黑，往日抖动），底栏显示 `Round16` `"峰值"` + `PixelBold` `"{peakHour}时"` 与今日总 Token。
- **强度分级算法**：根据非零日（或非零小时）消耗量的相对分位数（P25/P50/P75/P90）动态划分 1~4 级，并设定合理下限阈值，避免全空或少量调试请求全部涂黑。

### 1.4 第一阶段配置与预览导出
- 在 `AppConfig` 中新增 `PaperShowQuotaReset`（默认 `true`），接入 `PaperSync`（Page 0 使用 `QuotaDual`，Page 1 默认使用 `Heatmap` 或保持兼容可选）与 `PaperSettingsPanel` 实时预览。
- 在 `tests/r02/PaperHostTests.cs` 补充完整单测，并将真实 `PaperRender` 渲染结果保存为 1:1（200×200）及 2×（400×400 `InterpolationMode.NearestNeighbor`）PNG 到 `artifacts/r02-previews/`：
  - `quota-dual-healthy-2x.png`
  - `quota-dual-low-2x.png`
  - `heatmap-70d-2x.png`
  - `heatmap-24h-2x.png`

---

## 第二阶段：下班自动结算启动页（改进小票/日报）& 页面槽自由编排

### 2.1 下班自动结算启动页（`PaperRender.EndOfDayStartup`）
- 新增模型 `EndOfDaySummary`（位于 `host/src/Paper/`）：
  - `DateTimeOffset Date`
  - `long TodayInputTokens`, `long TodayOutputTokens`
  - `int SessionCount`, `int PeakHour`（-1 表示无活动）
  - `long[] HourlyTokens24`（长度 24）
  - `int? Codex7dPercent`, `int? Antigravity7dPercent`
  - `string SignoffText`（默认 `"今日收工 · 明日继续"`，严格限制 `<= 120` UTF-8 字节）
- 新增 `PaperRender.EndOfDayStartup(EndOfDaySummary summary, string style = "receipt")`：
  - **风格 B `"receipt"`（工位小票风 — 去掉条形码，全面加粗提清晰度）**：
    - 锯齿小票上下边（`y=4` 与 `y=195`）+ `2px` 粗左右边线（`x=8..9` 与 `x=190..191`）。
    - 顶部加粗居中 `PixelBold` `"CODING RECEIPT"`（`y=10..20`），虚线 `y=25`。
    - 清单明细区 (`y=30..112`)：全部采用高清晰加粗像素字体 `PixelBold`，行距 `16px`，左键右值绝不粘连：
      - `DATE` / `2026-12-05`
      - `TOTAL` / `1.84M TOK`
      - `IN/OUT` / `1.42M / 420K`
      - `SESSIONS` / `9 (PEAK 15H)`
      - `CDX / AGY` / `68% / 92%`
    - 虚线 `y=115`。
    - **替代条形码的「既有用又有趣」模块 (`y=120..164`)**：
      - 左侧 (`x=14..120`)：**今日 09h–20h 节律迷你柱状图**（12 根 `7px` 宽柱子，基准线 + 底部加粗小字刻度 `09` `15` `20`）。
      - 右侧 (`x=126..184, y=121..161`)：**今日像素评语印章**（外 `2px` + 内 `1px` 双线方章框，内置 `Round16` 加粗感评语词：若峰值在 `22:00–04:59` 显示 `"夜猫"`，否则按今日总量分档 `"爆肝"` `>=3M` / `"高产"` `>=1M` / `"专注"` `>=300K` / `"稳健"` `>=50K` / `"轻码"` `<50K`，下方附小号 `PixelBold` `"STAMP"`）。
    - 底部收工签名 (`y=169..188`)：居中 `Round16` `SignoffText`（严格校验每字存在且宽度不超 `172px`）。
  - **风格 A `"daily"`（极简日报风）**：
    - 左上 `Round16` `"今日收工"` + `PixelBold` `"12/05"`，右上 `20×20` 像素新月与 3 颗十字星，`2px` 横线 `y=36..37`。
    - 主指标 `Bahnschrift Bold` (`28px` 高) `"1.84M"` + `PixelBold` `"TOKENS"`，副行 `Round16` `"入1.42M 出420K"`。
    - 中部 `y=98..130` 12 小时迷你柱状图 + `Round16` 统计行 `"会话9次 峰值15时"` + `PixelBold` `"CDX 68% AGY 92%"`。
    - 底部黑底圆角横幅 (`y=172..193`) 内反白 `Round16` 签名文字。
- **自动触发与 Flash 寿命保护**：
  - 在 `AppConfig` 新增字段（`PaperConfigVersion = 14`，兼容加载 v13）：
    - `PaperEodEnabled`（默认 `true`）
    - `PaperEodStyle`（`"receipt"` / `"daily"`，默认 `"receipt"`）
    - `PaperEodTriggerTime`（默认 `"18:30"`）
    - `PaperEodOnLockOrShutdown`（默认 `true`）
    - `PaperEodSignoff`（默认 `"今日收工 · 明日继续"`）
    - `PaperLastEodDate`（格式 `"yyyy-MM-dd"`，默认 `""`）
  - 触发逻辑：当 R0.2 支持启动页（`IsStartupReady`）、`PaperEodEnabled == true`、今日尚未结算（`PaperLastEodDate != today`）且今日有实际 Token 消耗（`TodayTotalTokens > 0`）时，在到达 `PaperEodTriggerTime` 后或收到 `SystemEvents.SessionSwitch`（锁屏）/ `SystemEvents.SessionEnding`（关机/注销）时自动渲染并写入 Page 3，同时立即持久化 `PaperLastEodDate = today`。**每日至多自动擦写 1 次 Flash**。

### 2.2 页面槽自由编排（Slot 0/1/2）
- 在 `AppConfig` 中新增 `PaperSlot0`, `PaperSlot1`, `PaperSlot2`（默认 `"quota_dual"`, `"heatmap_70d"`, `"note"`），支持的可选组件 ID：
  - `"quota_dual"`（双平台额度，方案 A）
  - `"quota_codex"`（经典单 Codex 大数字额度页）
  - `"heatmap_70d"`（70 天热力图）
  - `"heatmap_24h"`（今日 24h + 14 天热力图）
  - `"token_curve"`（近 1 小时每 3 分钟曲线）
  - `"note"`（手动便签）
  - `"webhook"`（HTTP/Webhook 接收缓存槽）
- 重构 `PaperSync.cs`：按 `Slot0`/`Slot1`/`Slot2` 动态解析对应渲染器与刷新间隔，同时保留 `SyncNoteAsync` 对便签及缓存文件的兼容。
- 升级 `PaperSettingsPanel.cs`：提供三个槽位下拉选择、重置时刻开关、以及「下班结算启动页」配置区（风格、时间、锁屏触发、签名、**“立即结算并写入启动页”**按钮）与实时 200×200 预览。
- 导出 `eod-receipt-2x.png` 与 `eod-daily-2x.png` 到 `artifacts/r02-previews/` 并做单测验证。

---

## 第三阶段：2s 刷新感知调度器 & 本机 `127.0.0.1` HTTP/Webhook 推送接口

### 3.1 `PaperScheduler`（2 秒全刷感知调度内核，`host/src/Paper/PaperScheduler.cs`）
- 单设备串行调度队列，统一代理外部/定时向 Page 0/1/2 的写入请求：
  1. **CRC32 像素去重**：计算 5000 字节 CRC32，若与设备当前槽位已确认的 CRC 相同且 `!DisplayFault`，直接跳过（0 次闪烁）。
  2. **前后台感知与防抖合并**：
     - 查询 `PaperClient.Status?.Selected`。若目标页不在当前屏幕上且 `!show`（后台页），直接进入发送队列静默刷新，不干扰用户视线。
     - 若目标页正在屏幕上显示（`Selected == page`）或请求强制切屏（`show == true`），启用**合并防抖窗口**（默认 `3000ms`）与**最小前台刷新冷却**（默认 `10000ms`，显式用户手动点击可设为 `bypassCooldown: true`）。防抖窗口内只保留最新一帧。
  3. **Page 2 强弹通知与 TTL 自动恢复**：
     - 当 `/api/v1/notify` 强弹 Page 2（`show=true`）且 `ttlSeconds > 0` 时，先保存覆盖前的 Page 2 像素快照；到期后自动静默写回（`show=false` 或按配置恢复），若期间被新通知或用户手动保存便签覆盖则取消旧定时器。

### 3.2 纯 C# 1-bit 二维码编码器与图片抖动导入（`host/src/Paper/PaperGraphics.cs`）
- **自研轻量 QR 编码器（零第三方 DLL）**：支持 UTF-8 Byte 模式（Versions 1–6，EC Level L/M，覆盖常见 URL / Wi-Fi / 文本 <= 106 字节），整数倍放大居中绘制于 `200×200` 画布（保留至少 `4px` 白边 quiet zone），上方可选 `Round16` 标题、下方可选说明文字。
- **任意图片 Floyd-Steinberg 抖动二值化**：接收 PNG/BMP/JPEG 字节（上限 `2 MB`），支持 `fit=cover|contain` 裁剪缩放至 `200×200`，支持 `dither=floyd|none` 转为标准 `5000` 字节 1-bit 帧。
- **Webhook 模板渲染（`PaperRender` 扩展）**：
  - `"card"`（`title`, `body`, `footer`, `style`: `info` | `alert` 黑底反白顶部栏）
  - `"kv"`（`title`, `items`: `[{"k":"...","v":"..."}]`）
  - `"progress"`（`title`, `percent`, `subtitle`, `footer`）
  - `"qr"`（`title`, `data`, `footer`）

### 3.3 本机 HTTP / Webhook 服务（`host/src/Paper/PaperHttpServer.cs`）
- 基于 .NET Framework 内置 `System.Net.HttpListener`，零额外依赖。
- **安全边界**：
  - 仅绑定 `http://127.0.0.1:<port>/`（默认 `18432`），校验 `Host` 为 loopback。
  - `AppConfig` 新增 `PaperHttpEnabled`（R0.2 模式默认 `true`）、`PaperHttpPort`（默认 `18432`）、`PaperHttpToken`（首次为空时使用 `RNGCryptoServiceProvider` 生成 32 位十六进制随机 Token 并持久化）。
  - 所有 `/api/v1/*` 接口强制校验 `Authorization: Bearer <token>`（常数时间比较，失败返回 `401` JSON）。
  - 限制请求体上限（JSON 路由 `64 KB`，`/image` 路由 `2 MB`），端口被占用时优雅记录状态错误而不崩溃宿主进程。
- **REST 端点**：
  - `GET /api/v1/status`
  - `POST /api/v1/slots/{0|1|2}/render`
  - `POST /api/v1/slots/{0|1|2}/image`
  - `POST /api/v1/notify`
  - `POST /api/v1/startup`
- **集成与 UI**：
  - 由 `TrayApp` 统一托管启停与释放（仅当 `_bridge.UsesPaper && _config.PaperHttpEnabled` 时启动）。
  - 在 `PaperSettingsPanel` 增加紧凑的「本机推送接口」区域：显示运行状态与地址端口、开关复选框、**“复制 Token”** 与 **“复制 curl 示例”** 按钮。
  - 在 `tests/r02/PaperHostTests.cs` 补充全套 HTTP 鉴权/路由/模板/图片抖动/QR/防抖合并/TTL 恢复单测，并导出 `webhook-notify-alert-2x.png` 与 `webhook-qr-2x.png` 到 `artifacts/r02-previews/`。
