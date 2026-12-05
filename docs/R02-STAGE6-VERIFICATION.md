# R0.2 Stage 6 验证记录

在仓库根目录依次运行以下命令。

```powershell
.\host\build.ps1
.\host\build.ps1 -DevelopmentChecks
.\tests\r02\run-host.ps1
```

三条命令均成功退出，编译输出为 0 警告、0 错误。正式发布目录仅包含 `host/release/CodexToolsHost.exe`，目标为 .NET Framework 4.8。

- **额度页**验证 13 px 手绘字体及原有字体接口。像素断言覆盖日期、行标签、重置图标、`100%` 与 `19:35` 的白色间隔，以及 `今12.8M` 与 `速99.9K/M` 的排版。用量测试覆盖无数据、零速率和 `850/M`。
- **统计版式**验证小票边框、四行统计、无印章的 12 小时柱图以及日报的黑底反白页脚。柱图的 `09`、`15`、`20` 保留 9 px 粗体，适配指定的刻度区域。v14 配置将空页脚及旧默认文字迁移为 `Let us go then U n I`，并保留有效的自定义文字。
- **每小时更新**以本地小时检查统计启动页及动态小票。动态槽位也随原有页面刷新流程更新。模拟测试验证 18:30 之前可更新、同小时并发写入一次、跨整点像素相同则零次 Page 3 传输、锁屏或关机触发检查，以及跨日后的有效零用量。Page 3 刷写依据设备回报的像素 CRC32。查询超时跳过写入，传输失败可重试，丢失 END 确认后可在重启时读回 CRC 并复用已写入的 bitmap。
- **微信二维码**逐字节验证页脚上方保持嵌入资源的原有像素及静默区。20 位号码与 `MM/dd` 之间保留至少 8 px 白色间距，无号码时显示居中的 `yyyy/MM/dd`。WinForms 测试验证输入只在二维码槽出现、实时刷新 200×200 预览并保存。模拟设备验证号码变更同步及相同 CRC 跳过重复传输。

预览导出至 `artifacts/r02-previews/`。每组有 200×200 的 `-1x.png` 和 400×400 的 `-2x.png`，测试逐像素验证最近邻放大。

| 预览 | 1× | 2× |
| --- | --- | --- |
| 双平台额度 | `quota-dual-healthy-1x.png` | `quota-dual-healthy-2x.png` |
| 低额度 | `quota-dual-low-1x.png` | `quota-dual-low-2x.png` |
| 统计小票 | `eod-receipt-1x.png` | `eod-receipt-2x.png` |
| 统计日报 | `eod-daily-1x.png` | `eod-daily-2x.png` |
| 微信二维码，示例 `138-0000-0000` 与 `12/05` | `wechat-qr-embedded-1x.png` | `wechat-qr-embedded-2x.png` |

USB 下发、CRC 确认、显示故障与传输重试均使用模拟设备验证。物理屏幕刷新和实机扫码待验收。
