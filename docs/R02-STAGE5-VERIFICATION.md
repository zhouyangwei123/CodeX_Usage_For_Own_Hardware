# R0.2 Stage 5 验证记录

在仓库根目录使用 PowerShell 运行。

```powershell
.\host\build.ps1
.\host\build.ps1 -DevelopmentChecks
.\tests\r02\run-host.ps1
```

三条命令均成功退出，编译输出为 0 警告、0 错误。正式发布目录只包含 `host/release/CodexToolsHost.exe`，目标为 .NET Framework 4.8。

- 发布程序集检查确认移除本机 HTTP 推送、Webhook 渲染、运行时图片导入及调度器。配置加载时忽略旧版 JSON 中的 HTTP 字段，下次保存时清除这些字段。旧槽位 `quota_codex`、`token_curve`、`image`、`webhook` 分别解析为双平台额度、70 天热力图、微信二维码和手动便签。
- 构建校验微信二维码为 5000 字节。文件缺失或长度为 4999、5001 字节时均拒绝构建。测试从正式 EXE 读取嵌入资源并逐字节比对渲染结果，也验证调用方修改返回值不会影响后续渲染。
- Codex 卡片的像素断言覆盖 `7D`、固定重置日期、本地当日累计用量和最近一小时已闭合区间的平均分钟速率。测试同时覆盖短周期低额度不影响 Codex 卡片、Antigravity 双周期保留、缺失值、观测为零及宽字符间距。
- 模拟 R0.2 验证二维码、小票和含用量的额度卡下发。小票作为普通槽位随本机用量更新，相同 CRC 跳过传输。显示故障时，选中的槽位可以重试。
- 独立 WinForms 桌面验证浮窗主体双击打开「墨水屏」的「启动页 · 下班结算」预览与控件，覆盖固定便签和离线跟随设备两种显示模式。

预览位于 `artifacts/r02-previews/`。文件名前缀为 `quota-dual-healthy`、`quota-dual-low` 和 `wechat-qr-embedded`，每组包含 200×200 的 `-1x.png` 与 400×400 的 `-2x.png`。测试逐像素核对 2× 预览的最近邻放大结果。

USB 下发、侧键选页状态及刷新故障均由模拟设备验证。本轮实机刷新与侧键验收待测。
