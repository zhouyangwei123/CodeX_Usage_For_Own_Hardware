$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$out = Join-Path $repo 'artifacts\r02-host-tests'
New-Item -ItemType Directory -Path $out -Force | Out-Null

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
Copy-Item -LiteralPath "$repo\host\release\CodexToolsHost.exe" -Destination "$out\CodexToolsHost.exe" -Force
foreach ($case in @('PaperHostTests', 'PaperUiTest')) {
    $fixtures = @()
    if ($case -eq 'PaperHostTests') {
        $fixtures += Join-Path $repo 'host\src\Tests\FakeSources.cs'
        $fixtures += Join-Path $PSScriptRoot 'PaperHostTests.Stage3.cs'
    }
    & $csc /nologo /warnaserror+ /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll `
        "/r:$out\CodexToolsHost.exe" "/out:$out\$case.exe" "$PSScriptRoot\$case.cs" $fixtures
    if ($LASTEXITCODE -ne 0) { throw "$case compilation failed" }
    & "$out\$case.exe" $out
    if ($LASTEXITCODE -ne 0) { throw "$case failed" }
}
