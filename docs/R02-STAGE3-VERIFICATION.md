# R0.2 Stage 3 local push and Stage 4 fixed images

Run from the repository root in PowerShell.

```powershell
.\host\build.ps1
.\host\build.ps1 -DevelopmentChecks
.\tests\r02\run-host.ps1
```

The release build publishes `host/release/CodexToolsHost.exe` as a single .NET Framework 4.8 executable. The tests use a simulated R0.2 device, real loopback HTTP requests, and a private WinForms desktop. Physical refresh timing and QR scan performance on the e-paper panel require a connected board.

## Local API

Open **墨水屏 → 本机推送接口 (HTTP)** to enable the service, apply a port, check listener status, or copy the token and curl example. The R0.2 profile enables the service by default on `127.0.0.1:18432`. It generates and saves a 32-character hexadecimal token in the local R0.2 profile. Every API call takes an `Authorization: Bearer <token>` header.

| Method and path | Input and behavior |
| --- | --- |
| `GET /api/v1/status` | Device readiness, startup capability, slot assignments, selection, rendered CRC and display fault. |
| `POST /api/v1/slots/{0,1,2}/render` | JSON template. Defaults to a background write. Optional `show: true` is supported on Page 2. |
| `POST /api/v1/slots/{0,1,2}/image` | Raw PNG, BMP or JPEG bytes. `mode=photo` is the default and accepts `fit=contain\|cover` and `dither=floyd\|none` (defaults `contain` and `floyd`). `mode=qr` auto-crops and thresholds strong color against white. Page 2 accepts optional `show=true` in either mode. |
| `POST /api/v1/notify` | JSON template with optional `show` (default `true`) and `ttlSeconds` (default `0`). Writes Page 2. A positive TTL requires `show: true`. |
| `POST /api/v1/startup` | `{"text":"继续向前"}` for a text startup page, or a JSON template with optional `text` metadata. Page 3 requires startup-capable firmware and supports up to 120 UTF-8 metadata bytes. |

Use one of the following template objects.

```json
{"template":"card","style":"alert","title":"BUILD ALERT","body":"构建失败","footer":"CI / RUN 42"}
{"template":"kv","title":"设备状态","items":[{"k":"串口","v":"COM7"},{"k":"状态","v":"已连接"}]}
{"template":"progress","title":"BUILD","percent":72,"subtitle":"处理中","footer":"STEP 3 / 4"}
```

The card style defaults to `info`. Card bodies wrap to six lines, key-value templates accept up to six items, and progress accepts an integer from 0 to 100. Unsupported templates, including the removed `template: "qr"`, return HTTP `400` with a JSON error listing the supported templates. To push an existing QR screenshot, upload it to `/image?mode=qr`.

```powershell
$paperToken = Read-Host 'Paper HTTP Token'
$paperApi = 'http://127.0.0.1:18432/api/v1'
$headers = @{ Authorization = "Bearer $paperToken" }
Invoke-RestMethod "$paperApi/status" -Headers $headers
$body = @{ template = 'card'; style = 'alert'; title = 'BUILD ALERT'; body = 'Check the build'; ttlSeconds = 15 }
Invoke-RestMethod "$paperApi/notify" -Method Post -Headers $headers -ContentType 'application/json' -Body ($body | ConvertTo-Json)
```

The body limit is 64 KiB for JSON and 2 MiB for images. Source images can contain up to 16 million pixels. Writes return the target page and pixel CRC after acknowledgement or deduplication. Responses include `401` for an invalid token, `413` for an oversized body, `503` if the device cannot sync, and `409` if a newer frame superseded the request or the host cannot snapshot an existing board-only note. To enable temporary notifications in the latter case, sync a Page 2 frame first.

Slots assigned to Webhook show the latest acknowledged push in the current host session. An empty slot shows the configured loopback endpoint. A push to a slot assigned to another component can be replaced by that component's next update. A temporary notification uses the pre-notification frame as its restoration target. Its TTL starts at acknowledgement, and restoring a still-selected Page 2 waits for the foreground cooldown. A later Page 2 push or manual Page 2 sync supersedes the notification. Pending restores are scoped to the current device connection.

## Fixed image slot

The slot menu offers 双平台额度, 70 天热力图, 24 小时热力图, 固定图片 / 二维码, 手动便签 and Webhook. Pages 0, 1 and 2 default to dual quota, the 70-day heatmap and the note. Existing `quota_codex` and `token_curve` assignments load as `quota_dual` and `heatmap_70d`.

In **墨水屏 → 页面槽编排**, assign **固定图片 / 二维码** and choose **二维码自动裁剪（推荐）** or **普通图片抖动**, then select **选择图片并同步…**. An empty slot shows a placeholder. The 200×200 preview works offline. The host keeps the 5,000-byte monochrome frame and its import mode in local `paper-image.bin` alongside `paper-note.bin`. On connection, the cache restores to every assigned image slot. A manual import also selects Page 2 when it is an image slot.

QR mode composites transparency over white, thresholds color at a distance of 95 from white, and crops to the largest separated ink band. A square crop fills 176×176 pixels with a 12-pixel white margin on each side. Nearest-neighbor sampling keeps the thresholded pixels black or white.

`PaperGraphics.Qr.cs` was removed. The tests verify that the release executable omits the encoder, check HTTP and slot compatibility, and use a synthetic 655×1024 orange screenshot to check every output pixel, including crop bounds and the white margin. They also verify cache reload and corruption handling, simulated multi-slot sync, and offline WinForms preview switching. The tests export `webhook-notify-alert-{1x,2x}.png` and `fixed-image-qr-{1x,2x}.png` to `artifacts/r02-previews/`. The 400×400 previews are nearest-neighbor enlargements of the 200×200 frames.
