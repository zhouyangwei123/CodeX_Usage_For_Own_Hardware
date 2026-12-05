# R0.2 Stage 1 verification

Run from the repository root in PowerShell.

```powershell
.\host\build.ps1
.\tests\r02\run-host.ps1
.\tests\usage\run.ps1
```

The build publishes one .NET Framework 4.8 executable at `host/release/CodexToolsHost.exe`. The R0.2 checks use simulated USB transfers, a private WinForms desktop, and synthetic quota and token data. The verification covers host rendering, configuration, and protocol integration. Physical e-paper refresh behavior and live quota retrieval require separate device and account verification.

Page 0 displays Codex and Antigravity quotas. The `paperShowQuotaReset` setting defaults to enabled for existing R0.2 profiles. The tray owns one Antigravity poller for the device and desktop HUD. After a failed read it keeps the last quota, reset times and observation timestamp and marks the snapshot stale.

Page 1 uses ten Monday-first calendar columns, including the current week. The summary shows the trailing seven calendar days, today's tokens, and the consecutive active days ending today. The `24h` renderer uses today's local hourly totals and the last 14 days. Both heatmaps use the local Codex token logs. The board receives only changed statistics frames unless the display reports a fault.

The R0.2 test script exports each sample in native 200×200 and nearest-neighbor 400×400 form under `artifacts/r02-previews/`. The sample names are `quota-dual-healthy`, `quota-dual-low`, `heatmap-70d`, and `heatmap-24h`.
