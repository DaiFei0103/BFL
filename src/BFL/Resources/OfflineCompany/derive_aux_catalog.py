# -*- coding: utf-8 -*-
"""BFL 自有离线连队辅助目录推导器。

输入（全部位于 BFL 自己的 OfflineCompany 目录，由 BFL 内置提取脚本生成）：
  official_db.json        —— 游戏本地化元数据、武器属性、皮肤、兵种与角色
  vehicle_structure.json  —— 载具槽位与外观结构
  ebx_names.txt           —— Frosty 只读索引的游戏 EBX 资源名
输出：
  data/weapon_parts.json       —— 主武器瞄具 / 涂装 / 部位混搭
  data/outfit_exact_map.json   —— 服装条目显示名与元数据
  data/vehicles_catalog.json   —— 载具武器 / 装备 / 专长 / 涂装目录
"""
from __future__ import annotations

import json
import re
import sys
from collections import defaultdict
from pathlib import Path

app = Path(sys.argv[1]).resolve()
data_dir = app / "data"
data_dir.mkdir(parents=True, exist_ok=True)


def load_json(path: Path, default):
    try:
        return json.loads(path.read_text(encoding="utf-8-sig", errors="replace"))
    except Exception:
        return default


db = load_json(app / "official_db.json", {})
veh_struct = load_json(app / "vehicle_structure.json", [])
ebx_names = []
if (app / "ebx_names.txt").exists():
    ebx_names = [x.strip().lower() for x in (app / "ebx_names.txt").read_text(encoding="utf-8", errors="replace").splitlines() if x.strip()]

# ---------------------------------------------------------------- 1. weapon_parts.json
PART_PATTERNS = [
    ("frontsight", "frontsight_01_"),
    ("foregrip", "grip_"),
    ("handguard", "handguard_"),
    ("magazine", "magazine"),
    ("muzzle", "muzzle_"),
    ("receiver", "reciever_"),
    ("receiver", "receiver_"),
    ("stock", "stock_"),
    ("barrel", "barrel_"),
    ("bipod", "bipod_"),
    ("pumphandle", "pumphandle_"),
    ("handle", "handle_"),
]
weapon_parts: dict[str, dict] = {}
weapon_re = re.compile(r"^gameplay/weapons/([^/]+)/([^/]+)/([^/]+)/([^/]+)$")
for name in ebx_names:
    m = weapon_re.match(name)
    if not m:
        continue
    cat, weapon, skin, fn = m.groups()
    if not fn.endswith("_unlock"):
        continue
    wkey = f"{cat}/{weapon}"
    entry = weapon_parts.setdefault(wkey, {"defaultFolder": "default", "sights": [], "skins": [], "partSlots": {}})
    rel = f"{skin}/{fn}"
    if skin == "default" and ("sight" in fn or "scope" in fn) and "_1p_" not in fn and "_3p_" not in fn and "frontsight_01_" not in fn:
        if rel not in entry["sights"]:
            entry["sights"].append(rel)
    if skin != "default" and skin not in entry["skins"]:
        entry["skins"].append(skin)
    for slot, needle in PART_PATTERNS:
        if needle in fn:
            slot_map = entry["partSlots"].setdefault(slot, {})
            if slot == "muzzle" and "_empty_" in fn and "default" not in slot_map:
                slot_map["default"] = rel
            elif skin not in slot_map:
                slot_map[skin] = rel
            break

for entry in weapon_parts.values():
    entry["sights"].sort()
    entry["skins"].sort()

(data_dir / "weapon_parts.json").write_text(json.dumps(weapon_parts, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print(f"[DONE] weapon_parts: {len(weapon_parts)} weapons")

# ---------------------------------------------------------------- 2. outfit_exact_map.json
meta_by_id = {}
for bucket in (db.get("metaBuckets") or {}).values():
    if not isinstance(bucket, list):
        continue
    for rec in bucket:
        if not isinstance(rec, dict):
            continue
        tid = (rec.get("telemetryId") or "").strip().lower()
        if tid:
            meta_by_id[tid] = rec

outfit_map: dict[str, dict] = {}
for cdata in (db.get("allChars") or {}).values():
    for sl in (cdata.get("slots") or []):
        for it in (sl.get("items") or []):
            path = it.get("name", "")
            if not path:
                continue
            stem = path.rsplit("/", 1)[-1]
            bare = re.sub(r"^PF_", "", stem, flags=re.I).lower()
            meta = meta_by_id.get(bare) or meta_by_id.get(f"{bare}_metadata") or {}
            outfit_map[path.lower()] = {
                "catalogName": re.sub(r"^PF_", "", stem, flags=re.I),
                "rarity": "",
                "name": meta.get("name", ""),
                "imagePath": meta.get("imagePath", ""),
                "telemetryId": meta.get("telemetryId", ""),
            }

(data_dir / "outfit_exact_map.json").write_text(json.dumps(outfit_map, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print(f"[DONE] outfit_exact_map: {len(outfit_map)} items")

# ---------------------------------------------------------------- 3. vehicles_catalog.json
veh_group: dict[tuple[str, str, str], dict] = {}
unlock_re = re.compile(r"_(wp|eq|pa|tu)_(.+)$")
for rec in veh_struct:
    asset = (rec.get("asset") or "").lower()
    segs = asset.split("/")
    try:
        i = segs.index("unlocks")
        faction, category, raw_id = segs[i + 1], segs[i + 2], segs[i + 3]
    except (ValueError, IndexError):
        continue
    if raw_id.startswith("veh_"):
        vid = re.sub(r"^veh_", "", raw_id)
        vid = re.sub(r"_customization_asset$", "", vid)
        vid = {
            "zero_a6m2": "zero", "zero_a6m5": "zero",
            "corsair_f4u1a": "corsair", "corsair_f4u1c": "corsair",
            "mustang_p51d": "mustang", "mustang_p51k": "mustang",
        }.get(vid, vid)
    else:
        vid = raw_id
    key = f"{faction}/{category}/{vid}"
    grp = veh_group.setdefault(key, {
        "key": key, "faction": faction.upper(), "category": category, "id": vid,
        "weapons": {}, "equipment": {}, "passives": {}, "turrets": {}, "skins": {},
    })
    for ws in rec.get("weaponSlots") or []:
        slot = (ws.get("slot") or "").lower()
        for it in ws.get("items") or []:
            unlock = (it.get("unlock") or "").lower()
            m = unlock_re.search(unlock)
            token = m.group(2) if m else unlock.rsplit("_", 1)[-1]
            if not token:
                continue
            kind = m.group(1) if m else ""
            dest = {"wp": "weapons", "eq": "equipment", "pa": "passives", "tu": "turrets"}.get(kind)
            if dest is None:
                if "passive" in slot:
                    dest = "passives"
                elif "gadget" in slot:
                    dest = "equipment"
                else:
                    dest = "weapons"
            grp[dest].setdefault(token, {"token": token, "unlock": unlock})
    for vs in rec.get("visualSlots") or []:
        if "body" not in (vs.get("slot") or "").lower():
            continue
        for item in vs.get("items") or []:
            s = str(item).lower()
            token = s.split("_ov_")[-1] if "_ov_" in s else s.rsplit("_", 1)[-1]
            if token:
                grp["skins"].setdefault(token, {"token": token})

vehicles = []
for key in sorted(veh_group):
    v = veh_group[key]
    vehicles.append({k: (list(v[k].values()) if isinstance(v[k], dict) else v[k]) for k in
                     ("key", "faction", "category", "id", "weapons", "equipment", "passives", "turrets", "skins")})
(data_dir / "vehicles_catalog.json").write_text(
    json.dumps({"version": 1.0, "vehicles": vehicles}, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
print(f"[DONE] vehicles_catalog: {len(vehicles)} vehicles")
