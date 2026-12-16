param([switch]$DevelopmentChecks)
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
$IconPath = Join-Path $Root 'assets\CodexToolsHost.ico'
if (-not (Test-Path -LiteralPath $IconPath -PathType Leaf)) {
    throw "应用图标资源不存在: $IconPath"
}
$WeChatQrPath = Join-Path $Root 'assets\wechat-qr.bin'
if (-not (Test-Path -LiteralPath $WeChatQrPath -PathType Leaf) -or
    (Get-Item -LiteralPath $WeChatQrPath).Length -ne 5000) {
    throw "微信二维码资源必须存在且恰好为 5000 字节: $WeChatQrPath"
}
$Csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if (-not (Test-Path -LiteralPath $Csc)) {
    $Csc = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe"
}
if (-not (Test-Path -LiteralPath $Csc)) {
    throw 'Microsoft .NET Framework 4.8 编译器未找到。'
}

$BuildDirectory = Join-Path $Root 'build'
$ReleaseDirectory = Join-Path $Root 'release'
if ($DevelopmentChecks) {
    $BuildDirectory = Join-Path $BuildDirectory 'development'
}
New-Item -ItemType Directory -Force -Path $BuildDirectory | Out-Null
$SourceDirectory = Join-Path $Root 'src'
$TestDirectory = (Join-Path $SourceDirectory 'Tests') + '\'
$Sources = @(Get-ChildItem -LiteralPath $SourceDirectory -Recurse -Filter *.cs -File |
    Where-Object {
        $DevelopmentChecks -or -not $_.FullName.StartsWith($TestDirectory, [StringComparison]::OrdinalIgnoreCase)
    } | ForEach-Object FullName)
$BuildOptions = @()
if ($DevelopmentChecks) {
    $BuildOptions += '/define:HOST_DEVELOPMENT_CHECKS'
}
$References = @(
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    '/r:System.Management.dll',
    '/r:System.Web.Extensions.dll'
)

$UiaClient = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\UIAutomationClient" -Filter UIAutomationClient.dll -Recurse | Select-Object -First 1).FullName
$UiaTypes = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\UIAutomationTypes" -Filter UIAutomationTypes.dll -Recurse | Select-Object -First 1).FullName
$WindowsBase = (Get-ChildItem "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL\WindowsBase" -Filter WindowsBase.dll -Recurse | Select-Object -First 1).FullName
if (-not $UiaClient -or -not $UiaTypes -or -not $WindowsBase) {
    throw 'UI Automation / WindowsBase 程序集未找到。'
}
$References += "/r:$UiaClient", "/r:$UiaTypes", "/r:$WindowsBase"

$LhmDirectory = Join-Path $Root 'lib\LibreHardwareMonitor-0.9.6'
if (-not (Test-Path -LiteralPath $LhmDirectory -PathType Container)) {
    throw "LibreHardwareMonitor 依赖目录不存在: $LhmDirectory"
}
$LhmDlls = @(Get-ChildItem -LiteralPath $LhmDirectory -Filter *.dll -File | Sort-Object Name)
if ($LhmDlls.Count -ne 27) {
    throw "LibreHardwareMonitor 依赖应为 27 个 DLL，实际为 $($LhmDlls.Count)"
}
$Resources = @($LhmDlls | ForEach-Object {
    "/resource:$($_.FullName),CodexToolsHost.Dependencies.$($_.Name)"
})
$Resources += "/resource:$(Join-Path $Root 'assets\round16.bin.gz'),CodexToolsHost.Paper.Round16"
$Resources += "/resource:$(Join-Path $Root 'assets\round16-OFL.txt'),CodexToolsHost.Notices.Round16.txt"
$Zstd = Join-Path $Root 'lib\ZstdSharp-0.8.6\ZstdSharp.dll'
if ((Get-FileHash -LiteralPath $Zstd -Algorithm SHA256).Hash -ne '654AA27C8F70C821D2D8402DB95C313A8451B2A2264BF51D7FFC9E195BEFE22A') {
    throw 'ZstdSharp.Port 0.8.6 校验失败。'
}
$Resources += "/resource:$Zstd,CodexToolsHost.Usage.ZstdSharp.dll"
$Resources += "/resource:$(Join-Path $Root 'lib\ZstdSharp-0.8.6\LICENSE'),CodexToolsHost.Notices.ZstdSharp.txt"
$InkRuntime = Join-Path $Root 'lib\Ink-1.2.1\ink-engine-runtime.dll'
if ((Get-FileHash -LiteralPath $InkRuntime).Hash -ne '8AB9E923E6563AC94E5A2A9289FD8FE4F97ACCCF1C20CD9AA05C4E20E250D51A') { throw 'Ink runtime 校验失败' }
$Resources += "/resource:$InkRuntime,CodexToolsHost.Ink.Runtime"
$Resources += "/resource:$(Join-Path $Root 'lib\Ink-1.2.1\license.txt'),CodexToolsHost.Notices.Ink.txt"
$Resources += "/resource:$(Join-Path $Root 'stories\末班电台.ink.json'),CodexToolsHost.Ink.Radio"
$Resources += "/resource:$WeChatQrPath,CodexToolsHost.Paper.WeChatQr"
$NoticePath = Join-Path $Root 'THIRD-PARTY-NOTICES.md'
if (Test-Path -LiteralPath $NoticePath -PathType Leaf) {
    $Resources += "/resource:$NoticePath,CodexToolsHost.Notices.ThirdParty.md"
}

$BuildExe = Join-Path $BuildDirectory 'CodexToolsHost.exe'
& $Csc /nologo /target:winexe /platform:anycpu /optimize+ /out:$BuildExe `
    "/win32icon:$IconPath" `
    $BuildOptions $References $Resources $Sources
if ($LASTEXITCODE -ne 0) {
    throw '上位机编译失败。'
}

if ($DevelopmentChecks) {
    Write-Host "开发自检版本: $BuildExe"
    return
}

New-Item -ItemType Directory -Force -Path $ReleaseDirectory | Out-Null
$ResolvedRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\')
$ResolvedRelease = [IO.Path]::GetFullPath($ReleaseDirectory).TrimEnd('\')
if (-not $ResolvedRelease.StartsWith($ResolvedRoot + '\',
        [StringComparison]::OrdinalIgnoreCase) -or
    [IO.Path]::GetFileName($ResolvedRelease) -ne 'release') {
    throw "拒绝清理非预期发布目录: $ResolvedRelease"
}
$ReleaseItem = Get-Item -LiteralPath $ResolvedRelease -Force
if (($ReleaseItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
    throw "拒绝清理重解析点发布目录: $ResolvedRelease"
}
$ReleaseEntries = @(Get-ChildItem -LiteralPath $ResolvedRelease -Force)
$UnexpectedEntries = @($ReleaseEntries | Where-Object {
    $_.PSIsContainer -or ($_.Name -ne 'CodexToolsHost.exe' -and
        $_.Name -ne 'CodexToolsHost.exe.new')
})
if ($UnexpectedEntries.Count -gt 0) {
    throw "release 含非发布内容，已停止且未删除: $($UnexpectedEntries.Name -join ', ')"
}

$ReleaseExe = Join-Path $ResolvedRelease 'CodexToolsHost.exe'
$ReleaseTemp = Join-Path $ResolvedRelease 'CodexToolsHost.exe.new'
$ReleaseBackup = Join-Path $BuildDirectory (
    'CodexToolsHost.release-backup-' + [Guid]::NewGuid().ToString('N') + '.exe')
try {
    Copy-Item -LiteralPath $BuildExe -Destination $ReleaseTemp -Force
    $BuildHash = (Get-FileHash -LiteralPath $BuildExe -Algorithm SHA256).Hash
    $TempHash = (Get-FileHash -LiteralPath $ReleaseTemp -Algorithm SHA256).Hash
    if ($BuildHash -ne $TempHash) {
        throw '发布暂存文件 SHA-256 校验失败。'
    }

    if (Test-Path -LiteralPath $ReleaseExe -PathType Leaf) {
        [IO.File]::Replace($ReleaseTemp, $ReleaseExe, $ReleaseBackup)
    }
    else {
        [IO.File]::Move($ReleaseTemp, $ReleaseExe)
    }
}
finally {
    if (Test-Path -LiteralPath $ReleaseTemp -PathType Leaf) {
        Remove-Item -LiteralPath $ReleaseTemp -Force
    }
    if (Test-Path -LiteralPath $ReleaseBackup -PathType Leaf) {
        Remove-Item -LiteralPath $ReleaseBackup -Force -ErrorAction SilentlyContinue
    }
}

$PublishedFiles = @(Get-ChildItem -LiteralPath $ResolvedRelease -File -Force)
if ($PublishedFiles.Count -ne 1 -or $PublishedFiles[0].Name -ne 'CodexToolsHost.exe') {
    throw '发布目录校验失败：应只包含 CodexToolsHost.exe。'
}

Write-Host "构建暂存: $BuildExe"
Write-Host "单文件发布: $ReleaseExe"
