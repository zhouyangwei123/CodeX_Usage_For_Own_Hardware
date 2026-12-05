# R0.2 Stage 3 local push and verification

Run from the repository root in PowerShell.

```powershell
.\host\build.ps1
.\host\build.ps1 -DevelopmentChecks
.\tests\r02\run-host.ps1
```

The release build publishes `host/release/CodexToolsHost.exe` as a single .NET Framework 4.8 executable. The Stage 3 tests use a simulated R0.2 device, real loopback HTTP requests, and a private WinForms desktop. Physical refresh timing and scan performance on the e-paper panel require a connected board.

## Local API

Open **墨水屏 → 本机推送接口 (HTTP)** to enable the service, apply a port, check listener status, or copy the token and curl example. The R0.2 profile enables the service by default on `127.0.0.1:18432`. It generates and saves a 32-character hexadecimal token in the local R0.2 profile. Every API call takes an `Authorization: Bearer <token>` header.

| Method and path | Input and behavior |
| --- | --- |
| `GET /api/v1/status` | Device readiness, startup capability, slot assignments, selection, rendered CRC and display fault. |
| `POST /api/v1/slots/{0,1,2}/render` | JSON template. Defaults to a background write. Optional `show: true` is supported on Page 2. |
| `POST /api/v1/slots/{0,1,2}/image` | Raw PNG, BMP or JPEG bytes. Query options are `fit=contain\|cover`, `dither=floyd\|none` and optional `show=true` on Page 2. Defaults are `contain`, `floyd` and `show=false`. |
| `POST /api/v1/notify` | JSON template with optional `show` (default `true`) and `ttlSeconds` (default `0`). Writes Page 2. A positive TTL requires `show: true`. |
| `POST /api/v1/startup` | `{"text":"继续向前"}` for a text startup page, or a JSON template with optional `text` metadata. Page 3 requires startup-capable firmware and supports up to 120 UTF-8 metadata bytes. |

Use one of the following template objects.

```json
{"template":"card","style":"alert","title":"BUILD ALERT","body":"构建失败","footer":"CI / RUN 42"}
{"template":"kv","title":"设备状态","items":[{"k":"串口","v":"COM7"},{"k":"状态","v":"已连接"}]}
{"template":"progress","title":"BUILD","percent":72,"subtitle":"处理中","footer":"STEP 3 / 4"}
{"template":"qr","title":"打开文档","data":"https://example.org/r02","footer":"SCAN TO OPEN","ec":"L"}
```

The card style defaults to `info`. Card bodies wrap to six lines, key-value templates accept up to six items, and progress accepts an integer from 0 to 100. QR version selection is automatic within versions 1–6. Level L is the default and supports up to 134 ASCII bytes or 133 UTF-8 bytes with an ECI indicator. Level M supports up to 106 ASCII bytes or 105 UTF-8 bytes with ECI. Symbols have a four-module quiet zone. [DENSO WAVE QR version and capacity table](https://www.qrcode.com/en/about/version.html), [quiet-zone specification](https://www.qrcode.com/en/howto/code.html/index.html)

```powershell
$paperToken = Read-Host 'Paper HTTP Token'
$paperApi = 'http://127.0.0.1:18432/api/v1'
$headers = @{ Authorization = "Bearer $paperToken" }
Invoke-RestMethod "$paperApi/status" -Headers $headers
$body = @{ template = 'card'; style = 'alert'; title = 'BUILD ALERT'; body = 'Check the build'; ttlSeconds = 15 }
Invoke-RestMethod "$paperApi/notify" -Method Post -Headers $headers -ContentType 'application/json' -Body ($body | ConvertTo-Json)
```

The body limit is 64 KiB for JSON and 2 MiB for images. Source images can contain up to 16 million pixels. Writes return the target page and pixel CRC after acknowledgement or deduplication. Responses include `401` for an invalid token, `413` for an oversized body, `503` if the device cannot sync, and `409` if a newer frame superseded the request or the host cannot snapshot an existing board-only note. To enable temporary notifications in the latter case, sync a Page 2 frame first.

Slots assigned to Webhook show the latest acknowledged push in the current host session. An empty slot shows the configured loopback endpoint. A push to a slot assigned to another component can be replaced by that component's next update. A temporary notification uses the pre-notification frame as its restoration target. Its TTL starts at acknowledgement, and restoring a still-selected Page 2 waits for the foreground cooldown. A later Page 2 push or saved Page 2 note supersedes the notification. Pending restores are scoped to the current device connection.

The automated tests export `webhook-notify-alert-1x.png`, `webhook-notify-alert-2x.png`, `webhook-qr-1x.png` and `webhook-qr-2x.png` into `artifacts/r02-previews/`. The 400×400 previews are pixel-for-pixel nearest-neighbor enlargements of the 200×200 frames.
