# -*- coding: utf-8 -*-
"""BFL 离线连队只读状态引擎入口：由 BFL 以子进程调用，不走 HTTP 服务。

用法：python state_engine.py <输出JSON路径>
环境变量：BFL_OFFLINE_COMPANY_DIR / BFV_GAME_DIR / BFV_FROSTY_DIR / BFV_FROSTY_CFG
"""
from __future__ import annotations

import json
import os
import sys
import traceback
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.stdout.reconfigure(encoding="utf-8", errors="replace")

out_path = Path(sys.argv[1]) if len(sys.argv) > 1 else None
try:
    import catalog_state

    payload = catalog_state.build_state_payload()
    if out_path is not None:
        tmp = out_path.with_suffix(out_path.suffix + ".tmp")
        tmp.write_text(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
        os.replace(tmp, out_path)
    print("[BFL-engine] OK kits=%d weapons=%d chars=%d vehicles=%d" % (
        len(payload.get("kits", [])), len(payload.get("weaponsCatalog", {})),
        len(payload.get("characters", {})), len(payload.get("vehicles", []))), flush=True)
except Exception:
    traceback.print_exc()
    raise SystemExit(1)
