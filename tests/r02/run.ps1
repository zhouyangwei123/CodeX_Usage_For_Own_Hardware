param([string]$FirmwareDirectory, [switch]$FirmwareOnly)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
if (-not $FirmwareOnly) {
    if (-not $FirmwareDirectory) { $FirmwareDirectory = Join-Path $repo 'artifacts\r02-firmware\0.14' }
    $FirmwareDirectory = (Resolve-Path -LiteralPath $FirmwareDirectory).Path
}
$out = Join-Path $repo 'artifacts\r02-tests'
New-Item -ItemType Directory -Path $out -Force | Out-Null

$inc = Join-Path $repo 'firmware\STM32G474\Core\Inc'
$paper = Join-Path $repo 'firmware\R02'
& gcc -std=c11 -Wextra -Wall -Werror -DNMT_R02 "-I$inc" "$PSScriptRoot\image_profile.c" -o "$out\image-profile.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 image profile compilation failed' }
& "$out\image-profile.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 image profile failed' }
& gcc -std=c11 -Wextra -Wall -Werror "-I$inc" "-I$paper" "$PSScriptRoot\pages_test.c" "$paper\pages.c" "$paper\shelf.c" "$PSScriptRoot\mock_sd.c" "$paper\ink.c" "$paper\led.c" -o "$out\firmware-pages.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 firmware page tests compilation failed' }
$bootBitmap = Join-Path $out 'firmware-startup-default.bin'
$qrBitmap = Join-Path $out 'firmware-static-qr.bin'
& "$out\firmware-pages.exe" $bootBitmap "$repo\host\assets\wechat-qr.bin" $qrBitmap
if ($LASTEXITCODE -ne 0) { throw 'R0.2 firmware page tests failed' }

& gcc -std=c11 -Wall -Wextra -Werror -O2 "-I$paper" "$PSScriptRoot\ink_frames.c" "$paper\ink.c" -o "$out\ink-frames.exe"
if ($LASTEXITCODE -ne 0) { throw 'Ink Post renderer compilation failed' }
Push-Location $out
try {
    & "$out\ink-frames.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Ink Post renderer checks failed' }
} finally { Pop-Location }

$readerSources = @("$PSScriptRoot\reader_test.c", "$paper\reader.c", "$paper\reader_ui.c", "$paper\usb_msc.c")
& gcc -std=c11 -Wextra -Wall -Werror "-I$paper" $readerSources -o "$out\firmware-reader.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 firmware reader tests compilation failed' }
$readerBitmap = Join-Path $out 'firmware-reader-screen.bin'
& "$out\firmware-reader.exe" $readerBitmap
if ($LASTEXITCODE -ne 0) { throw 'R0.2 firmware reader tests failed' }
& python "$PSScriptRoot\raster_preview.py" $qrBitmap $readerBitmap
if ($LASTEXITCODE -ne 0) { throw 'R0.2 firmware preview export failed' }

$journalSources = @("$PSScriptRoot\flash_journal_test.c", "$paper\memo.c", "$paper\pages.c", "$paper\shelf.c", "$PSScriptRoot\mock_sd.c", "$paper\ink.c", "$paper\led.c")
& gcc -std=c11 -Wextra -Wall -Werror "-I$PSScriptRoot\native_flash" "-I$inc" "-I$paper" $journalSources -o "$out\firmware-journal.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 flash journal tests compilation failed' }
& "$out\firmware-journal.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 flash journal tests failed' }

& gcc -std=c11 -Wextra -Wall -Werror "-I$paper" "$PSScriptRoot\led_test.c" "$paper\led.c" -o "$out\led-test.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 LED test compilation failed' }
& "$out\led-test.exe"
if ($LASTEXITCODE -ne 0) { throw 'R0.2 LED tests failed' }
if ($FirmwareOnly) { return }
& "$PSScriptRoot\run-card.ps1"

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Copy-Item -LiteralPath "$repo\host\release\CodexToolsHost.exe" -Destination "$out\CodexToolsHost.exe" -Force
foreach ($case in @('UsbRecoveryTests', 'PaperHostTests', 'PaperUiTest', 'StoryTests')) {
    $fixtures = @()
    if ($case -eq 'PaperHostTests') { $fixtures += Join-Path $repo 'host\src\Tests\FakeSources.cs' }
    & $csc /nologo /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll `
        "/r:$out\CodexToolsHost.exe" "/out:$out\$case.exe" "$PSScriptRoot\$case.cs" $fixtures
    if ($LASTEXITCODE -ne 0) { throw "$case compilation failed" }
    if ($case -eq 'UsbRecoveryTests') { & "$out\$case.exe" $FirmwareDirectory "$out\backups" }
    elseif ($case -eq 'PaperHostTests') { & "$out\$case.exe" "$out\previews" $bootBitmap }
    elseif ($case -eq 'StoryTests') {
        $compiled = @(Get-ChildItem -LiteralPath "$repo\host\stories" -Filter '*.ink.json')
        if ($compiled.Count -ne 1) { throw 'Expected one bundled story' }
        & "$out\$case.exe" "$out\previews" $compiled[0].FullName
    }
    else { & "$out\$case.exe" "$out\previews" }
    if ($LASTEXITCODE -ne 0) { throw "$case failed" }
}
