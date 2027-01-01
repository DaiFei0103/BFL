#!/usr/bin/env bash
# BFL.ModBuilder Git Bash 编译脚本：用法 ./tools/BFL.ModBuilder/build.sh /path/to/FrostyModManager.zip
set -euo pipefail
HERE_DIR="$(cd "$(dirname "$0")" && pwd)"
ARCHIVE="${1:?Usage: build.sh <FrostyModManager.zip>}"
python - "$HERE_DIR" "$ARCHIVE" <<'PY'
import zipfile, hashlib, os, subprocess, sys, tempfile, shutil, glob

here = sys.argv[1]
zip_path = os.path.abspath(sys.argv[2])
with open(zip_path, 'rb') as f:
    sha = hashlib.sha256(f.read()).hexdigest().upper()
assert sha == "C7CF94239BCFEB9203330DEBE7C68C8A02C07BB24DF44DDE8D69ACE934C69B19", "官方 Frosty 1.0.6.3 zip SHA-256 不符: " + sha

out_dir = os.path.abspath(os.path.join(here, "..", "..", "src", "BFL", "Resources", "Bf1ModBuilder"))
os.makedirs(out_dir, exist_ok=True)
out_exe = os.path.join(out_dir, "BFL.ModBuilder.exe")

sdks = [d for d in glob.glob(r"C:\Program Files\dotnet\sdk\*") if os.path.exists(os.path.join(d, "Roslyn", "bincore", "csc.dll"))]
csc = os.path.join(sorted(sdks, key=lambda p: [int(x) if x.isdigit() else 0 for x in os.path.basename(p).split('.')])[-1], "Roslyn", "bincore", "csc.dll")

tmp = tempfile.mkdtemp(prefix="bfl-ref-")
try:
    with zipfile.ZipFile(zip_path) as z:
        for name in ['FrostyCore', 'FrostyHash', 'FrostySdk', 'FrostyControls', 'ThirdParty/Newtonsoft.Json']:
            src = f"FrostyModManager/{name}.dll"
            dst = os.path.join(tmp, os.path.basename(src))
            with z.open(src) as fi, open(dst, 'wb') as fo:
                shutil.copyfileobj(fi, fo)
    runtime = r"C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
    refs = ['mscorlib', 'System', 'System.Core', 'System.Xml', 'System.Net.Http', 'System.Security', 'System.IO.Compression']
    args = ["dotnet", csc, "/noconfig", "/nostdlib+", "/target:exe", "/nologo", "/langversion:latest", "/platform:x64",
            "/optimize+", "/codepage:65001", "/out:" + out_exe]
    args += ["/r:" + os.path.join(runtime, n + ".dll") for n in refs]
    args += ["/r:" + os.path.join(tmp, n + ".dll") for n in ['FrostyControls', 'FrostyCore', 'FrostyHash', 'FrostySdk', 'Newtonsoft.Json']]
    args += sorted(glob.glob(os.path.join(here, "*.cs")))
    r = subprocess.run(args, capture_output=True, encoding='gbk', errors='replace')
    print(r.stdout)
    print(r.stderr)
    if r.returncode != 0:
        sys.exit(r.returncode)
    print("已生成 " + out_exe)
finally:
    shutil.rmtree(tmp, ignore_errors=True)
PY
