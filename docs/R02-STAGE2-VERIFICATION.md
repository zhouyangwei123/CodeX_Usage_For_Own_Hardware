# R0.2 Stage 2 verification

For the current slot options and release checks, see the [Stage 5 verification](R02-STAGE5-VERIFICATION.md).

Run from the repository root in PowerShell.

```powershell
.\host\build.ps1
.\tests\r02\run-host.ps1
```

The build publishes one .NET Framework 4.8 executable at `host/release/CodexToolsHost.exe`. The tests use simulated USB transfers, a private WinForms desktop, and synthetic quota and token data. Actual e-paper refresh and Windows lock, logoff, and shutdown timing on attached hardware require separate verification.

The v14 profile preserves v13 preferences. Slots 0–2 default to dual quotas, the 70-day heatmap, and a note. Set each slot's component in the ink display settings. Live pages refresh every three minutes. Changed assignments and quota reset settings sync when the board is connected. Notes reuse the existing local cache, and a manual note can force the board to Page 2 when that slot is assigned to notes. Webhook slots display `暂无推送`.

Automatic settlement uses local Codex token logs and the current Codex and Antigravity weekly quotas. It checks the configured local time every 15 seconds, and Windows session events can also trigger it. The session-ending handler gives an eligible write up to four seconds to finish. The host saves the settlement date after the board acknowledges the startup write. If the commit acknowledgement is lost, a persisted pending date prevents another automatic write that day, and a matching board CRC confirms the earlier write. The manual action can replace today's startup page after a confirmed settlement. Identical startup pixels and metadata can be reused without a new write.

The tests export `eod-receipt-1x.png`, `eod-receipt-2x.png`, `eod-daily-1x.png`, and `eod-daily-2x.png` under `artifacts/r02-previews/`. The 400×400 previews use nearest-neighbor scaling from the 200×200 frames.
