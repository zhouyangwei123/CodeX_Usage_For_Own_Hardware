# R0.2 上位机 0.6.16

Antigravity 桌面任务与 Codex 共用黄灯。两者有任务运行时为 0.5 秒快呼吸，空闲为 2 秒慢呼吸，Codex 等待确认时优先常亮。灯效沿用固件 0.8 的 STATUS 帧。

上位机在 R0.2 已连接时读取 Antigravity 本机任务状态及时间，使用 Windows 自带的 SQLite，不启动命令行程序。测试参数、自检代码和模拟设备仅编入开发构建。

| 用途 | 构建命令 | 输出 |
| --- | --- | --- |
| 正式构建 | `./host/build.ps1` | `host/release/CodexToolsHost.exe` |
| 开发自检 | `./host/build.ps1 -DevelopmentChecks` | `host/build/development/CodexToolsHost.exe` |

正式 EXE 核验排除了 13 个开发参数和 15 个开发类型。`tests/r02/PaperHostTests.cs` 针对正式 EXE 验证了并行任务、过期状态、等待确认优先级和模拟串口的工作态、空闲态。

2026-11-29 在现有 0.8 固件实板启动 0.6.16。用户实测 Gemini 与 Codex 黄灯正常，观察期间未见异常弹窗。

测试 EXE 的 SHA-256 为 `145A80D24BAE168E1AE853DD64BC6AF5E072BADC0E3E7F28556CE7BD46D7E63E`。
