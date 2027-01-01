# 一键构建 BFL 安装包（BFL-Setup-x.y.z.exe）
# 用法：在仓库根目录执行  powershell -ExecutionPolicy Bypass -File installer\build.ps1
param(
    [string]$Configuration = "Release",
    [string]$IsccPath = ""
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

# 1. 发布框架依赖单文件 BFL.exe 到仓库根目录
dotnet publish src/BFL/BFL.csproj -c $Configuration -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true --nologo -v minimal
if ($LASTEXITCODE -ne 0) { throw "dotnet publish 失败，退出码 $LASTEXITCODE" }

$publishExe = Join-Path $root "src\BFL\bin\$Configuration\net9.0-windows\win-x64\publish\BFL.exe"
if (-not (Test-Path -LiteralPath $publishExe)) { throw "未找到发布产物 $publishExe" }
Copy-Item -LiteralPath $publishExe -Destination (Join-Path $root "BFL.exe") -Force

# 2. 定位 ISCC.exe
if (-not $IsccPath) {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 6\ISCC.exe'),
        "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
        "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
    )
    $IsccPath = $candidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $IsccPath -or -not (Test-Path -LiteralPath $IsccPath)) {
    throw "未找到 ISCC.exe，请先安装 Inno Setup 6（winget install JRSoftware.InnoSetup）"
}

# 3. 编译安装包
& $IsccPath (Join-Path $PSScriptRoot "BFL.iss")
if ($LASTEXITCODE -ne 0) { throw "ISCC 编译失败，退出码 $LASTEXITCODE" }

$out = Join-Path $PSScriptRoot "Output\BFL-Setup-0.4.0.exe"
Write-Host "安装包已生成：$out"
