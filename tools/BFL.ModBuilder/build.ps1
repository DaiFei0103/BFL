# BFL.ModBuilder 编译脚本：从官方 Frosty 1.0.6.3 zip 提取编译期引用 DLL 到临时目录，编译后清理。
# 不在仓库留下任何第三方 DLL；产物 BFL.ModBuilder.exe 由 BFL 主程序内嵌并在运行时释放到私有工具目录。
param([Parameter(Mandatory)][string]$Archive)
$ErrorActionPreference = 'Stop'
$Archive = (Resolve-Path -LiteralPath $Archive).Path
$expected = 'C7CF94239BCFEB9203330DEBE7C68C8A02C07BB24DF44DDE8D69ACE934C69B19'
$hash = (Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash
if ($hash -ne $expected) { throw "Frosty 1.0.6.3 压缩包 SHA-256 校验失败：$hash" }

$temp = Join-Path ([IO.Path]::GetTempPath()) ('BFL-build-ref-' + [guid]::NewGuid().ToString('N'))
$here = $PSScriptRoot
$outDir = Join-Path $here '..\..\src\BFL\Resources\Bf1ModBuilder'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
New-Item -ItemType Directory -Force -Path $temp | Out-Null

$stream = [IO.File]::OpenRead($Archive)
$zip = $null
try {
    Add-Type -AssemblyName System.IO.Compression
    $zip = [IO.Compression.ZipArchive]::new($stream, [IO.Compression.ZipArchiveMode]::Read)
    foreach ($name in 'FrostyCore', 'FrostyHash', 'FrostySdk', 'FrostyControls', 'ThirdParty/Newtonsoft.Json') {
        $key = "FrostyModManager/$name.dll"
        $entry = $zip.Entries | Where-Object { $_.FullName.Replace('\', '/') -eq $key } | Select-Object -First 1
        if ($null -eq $entry) { throw "压缩包缺少 $key" }
        $target = Join-Path $temp $entry.Name
        $inputFile = $entry.Open()
        $output = [IO.File]::Open($target, [IO.FileMode]::CreateNew)
        try { $inputFile.CopyTo($output) } finally { $output.Dispose(); $inputFile.Dispose() }
    }
} finally {
    if ($zip) { $zip.Dispose() }
    $stream.Dispose()
}

$runtime = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$sdkRoot = Join-Path $env:ProgramFiles 'dotnet\sdk'
$sdk = Get-ChildItem -LiteralPath $sdkRoot -Directory |
    Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'Roslyn\bincore\csc.dll') } |
    Sort-Object { [version]($_.Name -replace '[^\d\.].*$', '') } -Descending |
    Select-Object -First 1
$csc = Join-Path $sdk.FullName 'Roslyn\bincore\csc.dll'
if (!(Test-Path -LiteralPath $csc)) { throw "未找到 Roslyn csc.dll" }

$refs = @('mscorlib', 'System', 'System.Core', 'System.Xml', 'System.Net.Http', 'System.Security', 'System.IO.Compression')
$outExe = Join-Path $outDir 'BFL.ModBuilder.exe'
$options = @('/noconfig', '/nostdlib+', '/target:exe', '/nologo', '/langversion:latest', '/platform:x64',
    '/optimize+', '/codepage:65001', "/out:$outExe")
foreach ($name in $refs) { $options += '/r:' + (Join-Path $runtime ($name + '.dll')) }
foreach ($name in 'FrostyControls', 'FrostyCore', 'FrostyHash', 'FrostySdk', 'Newtonsoft.Json') {
    $options += '/r:' + (Join-Path $temp ($name + '.dll'))
}

try {
    $sources = Get-ChildItem -LiteralPath $here -Filter '*.cs' | Select-Object -ExpandProperty FullName
    & dotnet $csc @options @sources
    if ($LASTEXITCODE -ne 0) { throw "编译器退出码 $LASTEXITCODE" }
    Write-Host "已生成 $outExe"
} finally {
    if ([IO.Directory]::Exists($temp)) { [IO.Directory]::Delete($temp, $true) }
}
