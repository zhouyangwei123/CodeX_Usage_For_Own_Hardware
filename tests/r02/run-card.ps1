$ErrorActionPreference='Stop'
$repo=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$out=Join-Path $repo 'artifacts\r02-card'
New-Item -ItemType Directory -Path $out -Force | Out-Null
$paper=Join-Path $repo 'firmware\R02'
& gcc -Wall -Wextra -Werror -O2 -std=c11 -shared -static-libgcc "-I$paper" "-I$repo\firmware\STM32G474\Core\Inc" "$paper\pages.c" "$paper\refresh.c" "$paper\ink.c" "$paper\led.c" "$paper\shelf.c" "$paper\fs_port.c" "$paper\fatfs\ff.c" "$PSScriptRoot\mock_sd.c" "$PSScriptRoot\shelf_link.c" -o "$out\ShelfLink.dll"
if($LASTEXITCODE){throw 'mock board compilation'}
Copy-Item "$repo\host\release\CodexToolsHost.exe" $out -Force
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /warnaserror+ "/r:$out\CodexToolsHost.exe" "/out:$out\CardTests.exe" "$PSScriptRoot\CardTests.cs"
if($LASTEXITCODE){throw 'test compilation'}
$sample=Get-ChildItem -LiteralPath "$repo\examples\books" -Filter '*.txt' -ErrorAction SilentlyContinue |
    Select-Object -First 1 -ExpandProperty FullName
if(-not $sample){
    $sample=Join-Path $out 'sample.txt'
    $chapters=1..5|ForEach-Object { "第$($_)章 旅途"+[Environment]::NewLine+("路旁的山林逐渐远去，车站上的时钟指向正午。"*30) }
    [IO.File]::WriteAllText($sample,($chapters -join [Environment]::NewLine),[Text.UTF8Encoding]::new($false))
}
& python "$PSScriptRoot\book_fixtures.py" $out $sample
if($LASTEXITCODE){throw 'ebook fixtures'}
& "$out\CardTests.exe" $out $sample "$out\fixture.epub" "$out\fixture.mobi"
if($LASTEXITCODE){throw 'card integration'}
