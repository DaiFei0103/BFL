# Read-only EBX asset name index from Battlefield V cache (Frosty SDK).
param(
    [string]$GameDir = '',
    [string]$FrostyDir = '',
    [string]$OutDir = ''
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '_CommonPaths.ps1')
$p = Get-BfvOfflineCompanyPaths -GameDir $GameDir -FrostyDir $FrostyDir
$fmmDir = $p.FrostyDir
$gameDir = $p.GameDir
$outDir = if ($OutDir) { $OutDir } else { $p.RepoRoot }
if (-not $fmmDir -or -not (Test-Path -LiteralPath (Join-Path $fmmDir 'FrostySdk.dll'))) { throw "FrostyModManager not found: $fmmDir" }
if (-not $gameDir -or -not (Test-Path -LiteralPath (Join-Path $gameDir 'bfv.exe'))) { throw "Battlefield V not found: $gameDir" }

[System.Environment]::CurrentDirectory = $fmmDir
$env:PATH = "$fmmDir;$fmmDir\ThirdParty;$env:PATH"

Add-Type -Path "$fmmDir\FrostyHash.dll"
Add-Type -Path "$fmmDir\FrostySdk.dll"
$sdkAsm = [System.Reflection.Assembly]::LoadFrom("$fmmDir\Profiles\BFVSDK.dll")
$resolveHandler = [System.ResolveEventHandler]{
    param($s, $e)
    if ($e.Name -like 'EbxClasses*') { return $sdkAsm }
    return $null
}
[System.AppDomain]::CurrentDomain.add_AssemblyResolve($resolveHandler)

$cs = @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FrostySdk;
using FrostySdk.Managers;

public static class BfvEbxNameIndexer
{
    public static void Run(string gameDir, string outDir)
    {
        ProfilesLibrary.Initialize(new List<Profile>());
        ProfilesLibrary.Initialize("bfv");
        TypeLibrary.Initialize();
        var fs = new FileSystem(gameDir);
        foreach (var src in ProfilesLibrary.Sources) fs.AddSource(src.Path, src.SubDirs);
        fs.Initialize();
        var rm = new ResourceManager(fs);
        rm.Initialize();
        var am = new AssetManager(fs, rm);
        am.Initialize(false);
        var names = am.EnumerateEbx().Select(e => e.Name ?? "").Where(n => n.Length > 0).Distinct().OrderBy(n => n).ToList();
        string outPath = Path.Combine(outDir, "ebx_names.txt");
        File.WriteAllLines(outPath, names, new System.Text.UTF8Encoding(false));
        Console.WriteLine("[DONE] Indexed " + names.Count + " EBX names -> " + outPath);
    }
}
'@
Add-Type -TypeDefinition $cs -ReferencedAssemblies @("$fmmDir\FrostyHash.dll", "$fmmDir\FrostySdk.dll")
[BfvEbxNameIndexer]::Run($gameDir, $outDir)
