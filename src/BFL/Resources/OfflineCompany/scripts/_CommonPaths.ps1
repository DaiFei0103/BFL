# BFL 自有离线连队提取脚本公共路径解析（零硬编码用户路径、零外部工作台依赖）。
# 优先级：显式参数 -> 环境变量 -> Frosty 配置 / Steam VDF / 注册表 -> 常见默认目录。

function Get-BfvGameDirFromSteam {
    $steamPaths = New-Object System.Collections.Generic.List[string]
    foreach ($regPath in @(
        'HKCU:\Software\Valve\Steam',
        'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam',
        'HKLM:\SOFTWARE\Valve\Steam'
    )) {
        try {
            $item = Get-ItemProperty -Path $regPath -ErrorAction SilentlyContinue
            foreach ($prop in @('SteamPath', 'InstallPath')) {
                $val = $item.$prop
                if ($val -and (Test-Path -LiteralPath $val)) { $steamPaths.Add($val) }
            }
        } catch {}
    }

    $libRoots = New-Object System.Collections.Generic.List[string]
    foreach ($sp in ($steamPaths | Select-Object -Unique)) {
        $libRoots.Add($sp)
        $vdf = Join-Path $sp 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            try {
                $raw = [System.IO.File]::ReadAllText($vdf, [System.Text.Encoding]::UTF8)
                foreach ($m in [regex]::Matches($raw, '"path"\s*"([^"]+)"')) {
                    $lp = $m.Groups[1].Value -replace '\\\\', '\'
                    if ($lp -and (Test-Path -LiteralPath $lp)) { $libRoots.Add($lp) }
                }
            } catch {}
        }
    }

    foreach ($lr in ($libRoots | Select-Object -Unique)) {
        $cand = Join-Path $lr 'steamapps\common\Battlefield V'
        if (Test-Path -LiteralPath (Join-Path $cand 'bfv.exe')) { return $cand }
    }
    return $null
}

function Get-BfvOfflineCompanyPaths {
    param(
        [string]$RepoRoot = '',
        [string]$GameDir = '',
        [string]$FrostyDir = ''
    )

    # 脚本位于 BFL/OfflineCompany/scripts，上一级即 BFL 自有离线连队根目录
    if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }
    if ($env:BFL_OFFLINE_COMPANY_DIR -and (Test-Path -LiteralPath $env:BFL_OFFLINE_COMPANY_DIR)) {
        $RepoRoot = $env:BFL_OFFLINE_COMPANY_DIR
    }

    $resolvedFrostyCfg = $env:BFV_FROSTY_CFG
    if (-not $resolvedFrostyCfg) {
        $candCfg = Join-Path $env:LOCALAPPDATA 'Frosty\manager_config.json'
        if (Test-Path -LiteralPath $candCfg) { $resolvedFrostyCfg = $candCfg }
    }

    $resolvedGame = $GameDir
    if (-not $resolvedGame -and $env:BFV_GAME_DIR) { $resolvedGame = $env:BFV_GAME_DIR }
    if (-not $resolvedGame -and $resolvedFrostyCfg -and (Test-Path -LiteralPath $resolvedFrostyCfg)) {
        try {
            $fc = Get-Content -LiteralPath $resolvedFrostyCfg -Raw -Encoding UTF8 | ConvertFrom-Json
            $gp = $fc.Games.bfv.GamePath
            if ($gp -and (Test-Path -LiteralPath (Join-Path $gp 'bfv.exe'))) { $resolvedGame = [string]$gp }
        } catch {}
    }
    if (-not $resolvedGame) { $resolvedGame = Get-BfvGameDirFromSteam }
    if (-not $resolvedGame) {
        foreach ($reg in @('HKLM:\SOFTWARE\WOW6432Node\EA Games\Battlefield V', 'HKLM:\SOFTWARE\EA Games\Battlefield V')) {
            try {
                $val = (Get-ItemProperty -Path $reg -ErrorAction SilentlyContinue).'Install Dir'
                if ($val -and (Test-Path -LiteralPath (Join-Path $val 'bfv.exe'))) { $resolvedGame = $val; break }
            } catch {}
        }
    }
    if (-not $resolvedGame) {
        foreach ($cand in @('C:\Program Files (x86)\Steam\steamapps\common\Battlefield V', 'C:\Program Files\EA Games\Battlefield V')) {
            if (Test-Path -LiteralPath (Join-Path $cand 'bfv.exe')) { $resolvedGame = $cand; break }
        }
    }

    $resolvedFrosty = $FrostyDir
    if (-not $resolvedFrosty -and $env:BFV_FROSTY_DIR) { $resolvedFrosty = $env:BFV_FROSTY_DIR }
    if (-not $resolvedFrosty) {
        $fmmCands = @(
            (Join-Path $RepoRoot 'frosty'),
            (Join-Path $env:LOCALAPPDATA 'BFV-Mod-Kit-V2\FrostyModManager'),
            (Join-Path $env:LOCALAPPDATA 'FrostyModManager'),
            'C:\FrostyModManager'
        )
        foreach ($c in $fmmCands) {
            if ($c -and (Test-Path -LiteralPath (Join-Path $c 'FrostySdk.dll'))) { $resolvedFrosty = $c; break }
        }
    }
    if (-not $resolvedFrostyCfg -and $resolvedFrosty) {
        $fallbackCfg = Join-Path $resolvedFrosty 'manager_config.json'
        if (Test-Path -LiteralPath $fallbackCfg) { $resolvedFrostyCfg = $fallbackCfg }
        else { $resolvedFrostyCfg = Join-Path $env:LOCALAPPDATA 'Frosty\manager_config.json' }
    }

    return [ordered]@{
        RepoRoot      = $RepoRoot
        AppDir        = $RepoRoot
        ScriptsDir    = (Join-Path $RepoRoot 'scripts')
        AssetsDir     = (Join-Path $RepoRoot 'assets')
        GameDir       = $resolvedGame
        FrostyDir     = $resolvedFrosty
        FrostyConfig  = $resolvedFrostyCfg
        FrostyModsDir = $(if ($resolvedFrosty) { Join-Path $resolvedFrosty 'Mods\bfv' } else { '' })
    }
}
