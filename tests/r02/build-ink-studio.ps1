$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$out=Join-Path $repo 'artifacts\ink-studio'
New-Item -ItemType Directory -Force -Path $out | Out-Null
$paper=Join-Path $repo 'firmware\R02'
& gcc -std=c11 -O2 -Wall -Wextra -Werror -shared -static-libgcc "-I$paper" "-I$repo\firmware\STM32G474\Core\Inc" "$paper\ink.c" "$paper\led.c" "$paper\pages.c" "$paper\refresh.c" "$paper\shelf.c" "$paper\fs_port.c" "$paper\fatfs\ff.c" "$PSScriptRoot\mock_sd.c" "$PSScriptRoot\ink_board.c" -o "$out\InkBoard.dll"
if($LASTEXITCODE){throw 'InkBoard build failed'}
Copy-Item -LiteralPath "$repo\host\release\CodexToolsHost.exe" -Destination $out -Force
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /optimize+ /platform:x64 /target:winexe /r:System.Drawing.dll /r:System.Windows.Forms.dll "/r:$out\CodexToolsHost.exe" "/out:$out\InkStudio.exe" "$repo\host\src\UI\InkVortex.cs" "$PSScriptRoot\InkStudio.cs"
if($LASTEXITCODE){throw 'InkStudio build failed'}
Push-Location $out
try {
    $check=Start-Process -FilePath "$out\InkStudio.exe" -ArgumentList '--check' -WorkingDirectory $out -WindowStyle Hidden -PassThru -Wait
    if($check.ExitCode){throw "Simulator check failed $($check.ExitCode)"}
    Write-Host 'PASS InkBoard C renderer and InkStudio simulation'
} finally {Pop-Location}
