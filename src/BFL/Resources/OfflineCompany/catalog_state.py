# -*- coding: utf-8 -*-
"""BFL 自有离线连队只读目录状态组装引擎（无 HTTP 服务、无外部目录依赖）。"""

from __future__ import annotations

import ctypes
import datetime
import json
import os
import re
import sys
import threading
from pathlib import Path

try:
    import winreg
except ImportError:
    winreg = None

import names_zh as nz
from official_resolver import OfficialResolver

APP_DIR = Path(os.environ.get("BFL_OFFLINE_COMPANY_DIR") or Path(__file__).resolve().parent)
ASSETS_DIR = (APP_DIR / "assets").resolve()
DATA_STATIC_DIR = APP_DIR / "data"


def _detect_steam_bfv_dir() -> Path | None:
    steam_dirs: list[Path] = []
    if winreg is not None:
        for hive, sub, key in (
            (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath"),
        ):
            try:
                with winreg.OpenKey(hive, sub) as k:
                    val, _ = winreg.QueryValueEx(k, key)
                    if val and Path(val).exists():
                        steam_dirs.append(Path(val))
            except OSError:
                pass
    lib_roots: list[Path] = []
    for sd in steam_dirs:
        lib_roots.append(sd)
        vdf = sd / "steamapps" / "libraryfolders.vdf"
        if vdf.exists():
            try:
                raw = vdf.read_text(encoding="utf-8", errors="ignore")
                for m in re.finditer(r'"path"\s*"([^"]+)"', raw):
                    lp = Path(m.group(1).replace("\\\\", "\\"))
                    if lp.exists():
                        lib_roots.append(lp)
            except OSError:
                pass
    for lr in lib_roots:
        cand = lr / "steamapps" / "common" / "Battlefield V"
        if (cand / "bfv.exe").exists():
            return cand
    return None


def _load_runtime_paths() -> dict:
    """BFL-owned runtime paths: env vars first, then Steam/EA registry auto-detection."""
    app_dir = Path(__file__).resolve().parent
    game_str = str(os.environ.get("BFV_GAME_DIR") or "").strip()
    game_dir = Path(game_str) if game_str else None
    if (not game_dir or not (game_dir / "bfv.exe").exists()) and winreg is not None:
        for hive, sub, key in (
            (winreg.HKEY_CURRENT_USER, r"Software\Valve\Steam", "SteamPath"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            (winreg.HKEY_LOCAL_MACHINE, r"SOFTWARE\Valve\Steam", "InstallPath"),
        ):
            try:
                with winreg.OpenKey(hive, sub) as k:
                    val, _ = winreg.QueryValueEx(k, key)
                    if val and Path(val).exists():
                        vdf = Path(val) / "steamapps" / "libraryfolders.vdf"
                        roots = [Path(val)]
                        if vdf.exists():
                            for m in re.finditer(r'"path"\s*"([^"]+)"', vdf.read_text(encoding="utf-8", errors="ignore")):
                                lp = Path(m.group(1).replace("\\\\", "\\"))
                                if lp.exists(): roots.append(lp)
                        for lr in roots:
                            cand = lr / "steamapps" / "common" / "Battlefield V"
                            if (cand / "bfv.exe").exists():
                                game_dir = cand
                                break
            except OSError:
                pass
            if game_dir: break
    if (not game_dir or not (game_dir / "bfv.exe").exists()) and winreg is not None:
        for sub in (r"SOFTWARE\WOW6432Node\EA Games\Battlefield V", r"SOFTWARE\EA Games\Battlefield V"):
            try:
                with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, sub) as k:
                    val, _ = winreg.QueryValueEx(k, "Install Dir")
                    if val and (Path(val) / "bfv.exe").exists():
                        game_dir = Path(val)
                        break
            except OSError:
                pass
    if not game_dir or not (game_dir / "bfv.exe").exists():
        game_dir = Path(r"C://Program Files (x86)//Steam//steamapps//common//Battlefield V")

    frosty_str = (os.environ.get("BFV_FROSTY_DIR") or "").strip()
    frosty_dir = Path(frosty_str) if frosty_str else None
    if not frosty_dir or not (frosty_dir / "FrostySdk.dll").exists():
        local_app = Path(os.environ.get("LOCALAPPDATA") or (Path.home() / "AppData" / "Local"))
        for cand in (local_app / "BFV-Mod-Kit-V2" / "FrostyModManager", local_app / "FrostyModManager", Path(r"C://FrostyModManager")):
            if (cand / "FrostySdk.dll").exists():
                frosty_dir = cand
                break
    if not frosty_dir:
        frosty_dir = Path(os.environ.get("LOCALAPPDATA") or "") / "BFV-Mod-Kit-V2" / "FrostyModManager"
    frosty_cfg_str = (os.environ.get("BFV_FROSTY_CFG") or "").strip()
    frosty_cfg = Path(frosty_cfg_str) if frosty_cfg_str else (Path(os.environ.get("LOCALAPPDATA") or "") / "Frosty" / "manager_config.json")
    return {
        "game_dir": game_dir,
        "data_dir": game_dir / "plugins" / "Tonga-Loadout" / "data",
        "frosty_dir": frosty_dir,
        "frosty_cfg": frosty_cfg,
        "frosty_mods_dir": frosty_dir / "Mods" / "bfv",
        "port": 0,
        "default_player": "Player",
    }


_PATHS = _load_runtime_paths()
GAME_DIR = _PATHS["game_dir"]
DATA_DIR = _PATHS["data_dir"]
FROSTY_DIR = _PATHS["frosty_dir"]
FROSTY_CFG_PATH = _PATHS["frosty_cfg"]
FROSTY_MODS_DIR = _PATHS["frosty_mods_dir"]
VEHICLE_STRUCT_PATH = APP_DIR / "vehicle_structure.json"
MERGED_CATALOG_PATH = APP_DIR / "catalog_merged.json"
VEHICLES_CATALOG_PATH = (DATA_STATIC_DIR / "vehicles_catalog.json") if (DATA_STATIC_DIR / "vehicles_catalog.json").exists() else (APP_DIR / "vehicles_catalog.json")
INDEX_HTML_PATH = APP_DIR / "index.html"
BACKUPS_DIR = APP_DIR / "backups"
DEFAULT_PLAYER = _PATHS["default_player"]



_state_lock = threading.Lock()
_topmost_enabled = False
_server_ref = None

RESOLVER = OfficialResolver(APP_DIR)

# Caches keyed by live catalog mtime so repeated calls are <5ms
_merged_cache: dict | None = None
_merged_cache_sig: tuple[float, float] = (-1.0, -1.0)
_decorated_static_cache: dict | None = None
_decorated_static_sig: tuple[float, float] = (-1.0, -1.0)
_vehicles_static_cache: list[dict] | None = None


def read_text_safe(path: Path) -> str:
    try:
        if path.exists():
            return path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        pass
    return ""


def write_text_atomic(path: Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp = path.with_suffix(path.suffix + ".tmp")
    tmp.write_text(content, encoding="utf-8", newline="\n")
    os.replace(tmp, path)


def _file_mtime(path: Path) -> float:
    try:
        return path.stat().st_mtime if path.exists() else 0.0
    except OSError:
        return 0.0


def _parse_frosty_pack_entries(pack_val) -> list[tuple[str, bool]]:
    entries: list[tuple[str, bool]] = []
    if isinstance(pack_val, str):
        raw_items = [x.strip() for x in pack_val.split("|") if x.strip()]
    elif isinstance(pack_val, list):
        raw_items = [str(x).strip() for x in pack_val if str(x).strip()]
    else:
        raw_items = []
    for item in raw_items:
        if ":" in item:
            fn, flag = item.rsplit(":", 1)
            entries.append((fn.strip(), flag.strip().lower() == "true"))
        else:
            entries.append((item, True))
    return entries


def normalize_catalog_payload(raw: dict) -> tuple[dict, dict, dict]:
    """Normalize both v0.3.0 and v0.3.1+/v0.4.0 company_catalog.json schemas."""
    chars_map: dict[str, dict] = {}
    if isinstance(raw.get("characters"), dict):
        for cname, cdata in raw["characters"].items():
            if cname and isinstance(cdata, dict) and isinstance(cdata.get("slots"), list):
                chars_map[cname] = cdata

    kits_map: dict[str, dict] = {}
    for k in raw.get("kits", []):
        kkey = k.get("key")
        if not kkey:
            continue
        char_refs = []
        for ch in k.get("characters", []):
            cname = ch.get("name", "")
            cid = ch.get("id")
            if cname and isinstance(ch.get("slots"), list) and cname not in chars_map:
                chars_map[cname] = {"slots": ch["slots"]}
            if cname and cid is not None:
                char_refs.append({"id": cid, "name": cname})
        kits_map[kkey] = {
            "key": kkey,
            "fullName": k.get("fullName", ""),
            "weapons": k.get("weapons", {}),
            "characters": char_refs,
        }

    vehicles_live = raw.get("vehicles", {}) if isinstance(raw.get("vehicles"), dict) else {}
    return kits_map, chars_map, vehicles_live


def _char_richness(cdata: dict | None) -> tuple[int, int]:
    if not isinstance(cdata, dict):
        return (0, 0)
    slots = cdata.get("slots") or []
    return (len(slots), sum(len(s.get("items") or []) for s in slots))


def _merge_kit_entries(base_kit: dict | None, live_kit: dict) -> dict:
    if not base_kit:
        return json.loads(json.dumps(live_kit))
    out = json.loads(json.dumps(base_kit))
    live_weps = live_kit.get("weapons") or {}
    out_weps = out.setdefault("weapons", {})
    for sl, lwlist in live_weps.items():
        sls = str(sl)
        if sls not in out_weps or not out_weps[sls]:
            out_weps[sls] = json.loads(json.dumps(lwlist))
        elif sls == "0":
            live_by_name = {w.get("name", "").lower(): w for w in lwlist if w.get("name")}
            for bw in out_weps[sls]:
                lw = live_by_name.get(bw.get("name", "").lower())
                if lw:
                    if "sightsLoaded" in lw:
                        bw["sightsLoaded"] = lw["sightsLoaded"]
                    if lw.get("sights"):
                        bw["sights"] = lw["sights"]
                    if lw.get("skins"):
                        bw["skins"] = lw["skins"]
    if live_kit.get("characters") and not out.get("characters"):
        out["characters"] = live_kit["characters"]
    return out


def load_and_merge_catalog() -> tuple[dict, tuple[float, float]]:
    global _merged_cache, _merged_cache_sig
    live_path = DATA_DIR / "company_catalog.json"
    sig = (_file_mtime(live_path), _file_mtime(MERGED_CATALOG_PATH))
    if _merged_cache is not None and sig == _merged_cache_sig:
        return _merged_cache, sig

    merged = {
        "kits": json.loads(json.dumps(RESOLVER.all_kits)) if RESOLVER.all_kits else {},
        "characters": json.loads(json.dumps(RESOLVER.all_chars)) if RESOLVER.all_chars else {},
        "mapsSeen": [],
        "lastMap": "",
        "liveVehicles": {},
    }

    saved_merged: dict = {}
    if MERGED_CATALOG_PATH.exists():
        try:
            old = json.loads(read_text_safe(MERGED_CATALOG_PATH))
            if isinstance(old, dict):
                saved_merged = old
                for kk, kv in (old.get("kits") or {}).items():
                    merged["kits"][kk] = _merge_kit_entries(merged["kits"].get(kk), kv)
                for ck, cv in (old.get("characters") or {}).items():
                    if _char_richness(cv) >= _char_richness(merged["characters"].get(ck)):
                        merged["characters"][ck] = cv
                merged["mapsSeen"] = list(old.get("mapsSeen") or [])
                merged["lastMap"] = old.get("lastMap", "")
                merged["liveVehicles"] = old.get("liveVehicles") or {}
        except Exception:
            pass

    if live_path.exists():
        try:
            if sig[0] > sig[1] or not saved_merged.get("kits"):
                raw = json.loads(read_text_safe(live_path))
                kits_map, chars_map, live_vehs = normalize_catalog_payload(raw)
                persisted = {
                    "kits": dict(saved_merged.get("kits") or {}),
                    "characters": dict(saved_merged.get("characters") or {}),
                    "mapsSeen": list(merged["mapsSeen"]),
                    "lastMap": merged["lastMap"],
                    "liveVehicles": merged["liveVehicles"],
                }
                for kk, kv in kits_map.items():
                    persisted["kits"][kk] = kv
                    merged["kits"][kk] = _merge_kit_entries(merged["kits"].get(kk), kv)
                for ck, cv in chars_map.items():
                    if _char_richness(cv) >= _char_richness(persisted["characters"].get(ck)):
                        persisted["characters"][ck] = cv
                    if _char_richness(cv) >= _char_richness(merged["characters"].get(ck)):
                        merged["characters"][ck] = cv
                map_name = raw.get("map", "")
                if map_name:
                    persisted["lastMap"] = map_name
                    merged["lastMap"] = map_name
                    if map_name not in persisted["mapsSeen"]:
                        persisted["mapsSeen"].append(map_name)
                        merged["mapsSeen"].append(map_name)
                if live_vehs:
                    persisted["liveVehicles"] = live_vehs
                    merged["liveVehicles"] = live_vehs
                write_text_atomic(MERGED_CATALOG_PATH, json.dumps(persisted, ensure_ascii=False))
                sig = (_file_mtime(live_path), _file_mtime(MERGED_CATALOG_PATH))
        except Exception:
            pass

    _merged_cache = merged
    _merged_cache_sig = sig
    return merged, sig


def load_vehicles_resolved() -> list[dict]:
    global _vehicles_static_cache
    if _vehicles_static_cache is not None:
        return _vehicles_static_cache
    if not VEHICLES_CATALOG_PATH.exists():
        return []
    try:
        raw_list = json.loads(read_text_safe(VEHICLES_CATALOG_PATH)).get("vehicles", [])
    except Exception:
        return []
    out = []
    for v in raw_list:
        res = RESOLVER.resolve_vehicle(v)
        out.append(
            {
                "key": v["key"],
                "id": v["id"],
                "faction": v["faction"].upper(),
                "factionZh": nz.FACTION_ZH.get(v["faction"].upper(), v["faction"].upper()),
                "category": v["category"],
                "categoryZh": "飞机" if v["category"] == "aircraft" else "坦克/装甲",
                "label": res["label"],
                "desc": res["desc"],
                "imageUrl": res["imageUrl"],
                "stats": res["stats"],
                "variants": res.get("variants") or [],
                "chassisDressings": res.get("chassisDressings") or [],
                "turretDressings": res.get("turretDressings") or [],
                "weapons": res["weapons"],
                "equipment": res["equipment"],
                "passives": res["passives"],
                "turrets": res["turrets"],
                "skins": res["skins"],
            }
        )
    _vehicles_static_cache = out
    return out


def build_decorated_static() -> dict:
    """Build and cache deduplicated kits, weaponsCatalog, characters, vehicles."""
    global _decorated_static_cache, _decorated_static_sig
    merged, sig = load_and_merge_catalog()
    if _decorated_static_cache is not None and sig == _decorated_static_sig:
        return _decorated_static_cache

    weapons_catalog: dict[str, dict] = {}
    char_ref_cache: dict[str, dict] = {}
    outfit_cache: dict[str, dict] = {}

    # Pre-aggregate live sight status & skins across ALL kits per primary weapon
    # so a partial/stale live dump on one faction never masks loaded optics seen on another faction.
    live_primary_agg: dict[str, dict] = {}
    for k in merged["kits"].values():
        for w in (k.get("weapons") or {}).get("0", []):
            wname = w.get("name", "")
            if not wname:
                continue
            agg = live_primary_agg.setdefault(wname, {"sights_map": {}, "sights_order": [], "skins": set()})
            for s in w.get("sights") or []:
                srel = s.get("rel", "")
                if not srel:
                    continue
                sl = srel.lower()
                if sl not in agg["sights_map"]:
                    agg["sights_order"].append(srel)
                    agg["sights_map"][sl] = bool(s.get("loaded", True))
                elif s.get("loaded"):
                    agg["sights_map"][sl] = True
            for sk in w.get("skins") or []:
                if sk:
                    agg["skins"].add(sk)

    kits_out = []
    for kkey in sorted(merged["kits"].keys()):
        k = merged["kits"][kkey]
        meta = nz.parse_kit_meta(kkey)
        weapons_dec = {}
        for slot, wlist in (k.get("weapons") or {}).items():
            slot_s = str(slot)
            refs = []
            for w in wlist:
                wname = w.get("name", "")
                if not wname:
                    continue
                if wname not in weapons_catalog:
                    live_info = None
                    if slot_s == "0" and wname in live_primary_agg:
                        agg = live_primary_agg[wname]
                        sights_merged = [{"rel": r, "loaded": agg["sights_map"][r.lower()]} for r in agg["sights_order"]]
                        live_info = {
                            "sights": sights_merged,
                            "sightsLoaded": sum(1 for x in sights_merged if x["loaded"]),
                            "skins": sorted(agg["skins"]),
                        }
                    weapons_catalog[wname] = RESOLVER.resolve_weapon_full(wname, slot_s, live_info)
                wc = weapons_catalog[wname]
                refs.append(
                    {
                        "id": w.get("id"),
                        "name": wname,
                        "short": wc["short"],
                        "label": wc["label"],
                        "imageUrl": wc["imageUrl"],
                    }
                )
            weapons_dec[slot_s] = refs

        chars_dec = []
        for c in k.get("characters") or []:
            cname = c.get("name", "")
            if cname not in char_ref_cache:
                char_ref_cache[cname] = RESOLVER.resolve_character(cname)
            cd = dict(char_ref_cache[cname])
            cd["id"] = c.get("id")
            chars_dec.append(cd)

        kits_out.append(
            {
                "key": kkey,
                "meta": meta,
                "weapons": weapons_dec,
                "characters": chars_dec,
            }
        )

    # Strip internal marker key from weaponsCatalog
    for wc in weapons_catalog.values():
        wc.pop("_hasLiveSights", None)

    chars_dict_out = {}
    for cname, cdata in (merged.get("characters") or {}).items():
        slots_out = []
        for sl in cdata.get("slots", []):
            raw_label = sl.get("label", f"Slot {sl.get('slot')}")
            items_out = []
            for it in sl.get("items", []):
                oname = it.get("name", "")
                if oname not in outfit_cache:
                    outfit_cache[oname] = RESOLVER.resolve_outfit_item(oname)
                od = dict(outfit_cache[oname])
                od["id"] = it.get("id")
                items_out.append(od)
            slots_out.append(
                {
                    "slot": sl.get("slot"),
                    "label": raw_label,
                    "labelZh": nz.OUTFIT_SLOT_ZH.get(raw_label, raw_label),
                    "items": items_out,
                }
            )
        chars_dict_out[cname] = {"slots": slots_out}

    vehicles_resolved = load_vehicles_resolved()
    live_bundles_flat = []
    for _, blist in (merged.get("liveVehicles") or {}).items():
        if isinstance(blist, list):
            live_bundles_flat.extend(blist)
    live_norm = " ".join(b.lower().replace("-", "").replace("_", "") for b in live_bundles_flat)

    vehicles_out = []
    for v in vehicles_resolved:
        vnorm = v["id"].lower().replace("-", "").replace("_", "")
        vc = dict(v)
        vc["onCurrentMap"] = bool(live_norm and vnorm in live_norm)
        vehicles_out.append(vc)

    _decorated_static_cache = {
        "mapsSeen": [{"raw": m, "zh": nz.translate_map(m)} for m in merged.get("mapsSeen", [])],
        "lastMapZh": nz.translate_map(merged.get("lastMap", "")),
        "kits": kits_out,
        "weaponsCatalog": weapons_catalog,
        "characters": chars_dict_out,
        "vehicles": vehicles_out,
        "allKitKeys": list(merged["kits"].keys()),
    }
    _decorated_static_sig = sig
    return _decorated_static_cache


def parse_presets() -> tuple[dict, dict]:
    kit_presets: dict[str, dict[str, dict]] = {}
    veh_presets: dict[str, dict[str, list[str]]] = {}

    def get_k(pname: str, kkey: str) -> dict:
        return kit_presets.setdefault(pname, {}).setdefault(
            kkey,
            {
                "weapons": {},
                "sight": None,
                "skin": None,
                "partSkins": {},
                "specs": [],
                "char": None,
                "outfits": {},
            },
        )

    text = read_text_safe(DATA_DIR / "preset.txt")
    for line in text.splitlines():
        parts = line.split("\t")
        if len(parts) < 3:
            continue
        kind = parts[0]
        if kind == "WK" and len(parts) >= 5:
            get_k(parts[1], parts[2])["weapons"][parts[3]] = parts[4]
        elif kind == "SK" and len(parts) >= 4:
            get_k(parts[1], parts[2])["sight"] = parts[3]
        elif kind == "KK" and len(parts) >= 4:
            get_k(parts[1], parts[2])["skin"] = parts[3]
        elif kind == "PK" and len(parts) >= 5:
            get_k(parts[1], parts[2])["partSkins"][parts[3]] = parts[4]
        elif kind == "SPK" and len(parts) >= 4:
            toks = [t.strip() for t in parts[3].split(",") if t.strip()]
            get_k(parts[1], parts[2])["specs"] = toks
        elif kind == "CK" and len(parts) >= 4 and parts[3].isdigit():
            get_k(parts[1], parts[2])["char"] = int(parts[3])
        elif kind == "OK" and len(parts) >= 5 and parts[3].isdigit() and parts[4].isdigit():
            get_k(parts[1], parts[2])["outfits"][parts[3]] = int(parts[4])
        elif kind == "VP" and len(parts) >= 4:
            toks = [t.strip() for t in parts[3].split(",") if t.strip()]
            if toks:
                veh_presets.setdefault(parts[1], {})[parts[2]] = toks
        elif kind == "W" and len(parts) >= 4:
            get_k(parts[1], "*")["weapons"][parts[2]] = parts[3]
        elif kind == "S" and len(parts) >= 3:
            get_k(parts[1], "*")["sight"] = parts[2]
        elif kind == "K" and len(parts) >= 3:
            get_k(parts[1], "*")["skin"] = parts[2]
        elif kind == "C" and len(parts) >= 3 and parts[2].isdigit():
            get_k(parts[1], "*")["char"] = int(parts[2])
    return kit_presets, veh_presets


def save_presets(kit_presets: dict, veh_presets: dict) -> None:
    lines: list[str] = []
    for pname in sorted(kit_presets.keys()):
        for kkey in sorted(kit_presets[pname].keys()):
            p = kit_presets[pname][kkey]
            weapons = p.get("weapons") or {}
            for slot in sorted(weapons.keys(), key=lambda x: int(x) if str(x).isdigit() else 99):
                val = weapons[slot]
                if val:
                    lines.append(f"WK\t{pname}\t{kkey}\t{slot}\t{val}")
            if p.get("sight"):
                lines.append(f"SK\t{pname}\t{kkey}\t{p['sight']}")
            if p.get("skin"):
                lines.append(f"KK\t{pname}\t{kkey}\t{p['skin']}")
            part_skins = p.get("partSkins") or {}
            for pslot in sorted(part_skins.keys()):
                rel = part_skins[pslot]
                if rel:
                    lines.append(f"PK\t{pname}\t{kkey}\t{pslot}\t{rel}")
            specs = [str(s).strip() for s in (p.get("specs") or []) if str(s).strip()]
            if specs:
                lines.append(f"SPK\t{pname}\t{kkey}\t{','.join(specs)}")
            if p.get("char"):
                lines.append(f"CK\t{pname}\t{kkey}\t{int(p['char'])}")
            outfits = p.get("outfits") or {}
            for sidx in sorted(outfits.keys(), key=lambda x: int(x) if str(x).isdigit() else 99):
                val = outfits[sidx]
                if val:
                    lines.append(f"OK\t{pname}\t{kkey}\t{sidx}\t{int(val)}")
    for pname in sorted(veh_presets.keys()):
        for vid in sorted(veh_presets[pname].keys()):
            toks = [t.strip() for t in (veh_presets[pname][vid] or []) if t.strip()]
            if toks:
                lines.append(f"VP\t{pname}\t{vid}\t{','.join(toks)}")
    content = ("\n".join(lines) + "\n") if lines else ""
    write_text_atomic(DATA_DIR / "preset.txt", content)


def _compute_mastery_progress(kills: int, thresholds: list[int], is_dogtag: bool, max_rank: int) -> dict:
    lv = 0
    for i, th in enumerate(thresholds, 1):
        if kills >= th:
            lv = i
        else:
            break
    is_max = lv >= max_rank
    prev_th = thresholds[lv - 1] if lv > 0 else 0
    next_th = thresholds[lv] if lv < len(thresholds) else thresholds[-1]
    span = max(1, next_th - prev_th)
    pct = 100 if is_max else min(99, max(0, int(round(((kills - prev_th) / span) * 100))))
    remain = 0 if is_max else max(0, next_th - kills)

    if is_dogtag:
        stage_names = ["未授勋", "铜牌狗牌", "银牌狗牌", "金牌狗牌"]
        stage_label = stage_names[min(lv, len(stage_names) - 1)]
        next_stage = stage_names[min(lv + 1, len(stage_names) - 1)] if not is_max else "已达金牌"
        badge_text = stage_label if lv > 0 else "战绩统计"
    else:
        if is_max:
            stage_label = "黄金精通 MAX" if max_rank == 10 else "载具满级精通"
            next_stage = "已满级"
            badge_text = f"MAX Lv.{max_rank}"
        elif max_rank == 10:
            if lv == 0:
                stage_label = "新兵阶段"
            elif lv <= 4:
                stage_label = f"专长成长 ({lv}/4)"
            else:
                stage_label = f"熟练度 Proficiency"
            next_stage = f"Rank {lv + 1}"
            badge_text = f"Rank {lv}/10"
        else:
            stage_label = "新兵车组" if lv == 0 else f"载具专长 ({lv}/{max_rank})"
            next_stage = f"Rank {lv + 1}"
            badge_text = f"Rank {lv}/{max_rank}"

    return {
        "level": lv,
        "maxLevel": max_rank,
        "isMax": is_max,
        "isDogtag": is_dogtag,
        "progressPct": pct,
        "nextKills": next_th,
        "remainKills": remain,
        "stageLabel": stage_label,
        "nextStageLabel": next_stage,
        "badgeText": badge_text,
    }


def parse_mastery() -> dict[str, list[dict]]:
    raw_by_player: dict[str, dict[str, dict]] = {}
    text = read_text_safe(DATA_DIR / "mastery.txt")
    for line in text.splitlines():
        parts = line.split("\t")
        if len(parts) >= 5 and parts[0] == "M":
            pname, wname = parts[1], parts[2]
            kills = int(parts[3]) if parts[3].isdigit() else 0
            hs = int(parts[4]) if parts[4].isdigit() else 0
            info = RESOLVER.resolve_mastery_item_rich(wname)
            mkey = info["mergeKey"]
            bucket = raw_by_player.setdefault(pname, {})
            if mkey not in bucket:
                bucket[mkey] = {
                    "id": mkey,
                    "rawIds": [wname],
                    "label": info["label"],
                    "subType": info["subType"],
                    "imageUrl": info["imageUrl"],
                    "category": info["group"],  # 'primary' | 'vehicle' | 'combat'
                    "maxRank": info["maxRank"],
                    "rankThresholds": info["rankThresholds"],
                    "isDogtag": info["isDogtag"],
                    "kills": 0,
                    "headshots": 0,
                }
            else:
                if wname not in bucket[mkey]["rawIds"]:
                    bucket[mkey]["rawIds"].append(wname)
            bucket[mkey]["kills"] += kills
            bucket[mkey]["headshots"] += hs

    by_player: dict[str, list[dict]] = {}
    for pname, mdict in raw_by_player.items():
        rows = []
        for rec in mdict.values():
            kills = rec["kills"]
            hs = rec["headshots"]
            prog = _compute_mastery_progress(kills, rec["rankThresholds"], rec["isDogtag"], rec["maxRank"])
            rows.append(
                {
                    "id": rec["id"],
                    "rawIds": rec["rawIds"],
                    "label": rec["label"],
                    "subType": rec["subType"],
                    "imageUrl": rec["imageUrl"],
                    "category": rec["category"],
                    "kills": kills,
                    "headshots": hs,
                    "hsRate": round((hs / kills) * 100, 1) if kills > 0 else 0.0,
                    **prog,
                }
            )
        rows.sort(key=lambda r: (-r["kills"], r["label"]))
        by_player[pname] = rows
    return by_player


NON_DAMAGE_GADGET_KEYS = (
    "supply_", "spawnbeacon", "sniperdecoy", "intel_scope", "radiospoofer",
    "fieldradio", "smokegrenade", "medical", "ammo", "bandage", "fortification",
    "toolbox", "binoculars", "spottingscope",
)


def build_damage_weapons_list(weapons_catalog: dict, for_lua_map: bool = False) -> list[dict]:
    """Build clean deduplicated list of weapons for the Real-Time Damage Tuner UI (or full map for Lua)."""
    seen: set[str] = set()
    raw_items: list[dict] = []
    for full_name, wc in weapons_catalog.items():
        short = str(wc.get("short") or nz.short_name(full_name))
        low = short.lower()
        if not low or low in seen:
            continue
        seen.add(low)
        parts = full_name.split("/")
        folder = parts[2].lower() if len(parts) > 2 else ""
        cat_id = DAMAGE_FOLDER_TO_CAT.get(folder, "gadget")
        stats = wc.get("stats") or {}
        lbl = wc.get("label") or short
        if lbl.upper() == "PPKS":
            lbl = "PPK 手枪（消音）"
        raw_items.append(
            {
                "id": low,
                "allIds": [low],
                "short": short,
                "fullName": full_name,
                "label": lbl,
                "cat": cat_id,
                "imageUrl": wc.get("imageUrl"),
                "baseDamage": stats.get("damage"),
                "rpm": stats.get("rpm"),
            }
        )

    if for_lua_map:
        return raw_items

    # Group multi-kit duplicate gadgets (e.g. U_ImpactGrenade_UK_Assault / _GER_Recon -> single UI entry with allIds)
    out: list[dict] = []
    gadget_by_label: dict[str, dict] = {}
    for item in raw_items:
        if item["cat"] == "gadget":
            if any(nk in item["id"] for nk in NON_DAMAGE_GADGET_KEYS):
                continue
            rich = RESOLVER.resolve_mastery_item_rich(item["short"])
            g_lbl = rich["label"] or item["label"]
            g_ico = item["imageUrl"] or rich["imageUrl"]
            if g_lbl in gadget_by_label:
                gadget_by_label[g_lbl]["allIds"].append(item["id"])
                if not gadget_by_label[g_lbl]["imageUrl"] and g_ico:
                    gadget_by_label[g_lbl]["imageUrl"] = g_ico
                continue
            merged_item = dict(item)
            merged_item["label"] = g_lbl
            merged_item["imageUrl"] = g_ico
            gadget_by_label[g_lbl] = merged_item
            out.append(merged_item)
        else:
            out.append(item)

    cat_order = {c["id"]: i for i, c in enumerate(DAMAGE_CATEGORIES)}
    out.sort(key=lambda x: (cat_order.get(x["cat"], 99), x["label"]))
    return out


def parse_damage_rules() -> dict:
    rules = {
        "enabled": False,
        "scope": "human",
        "globalMult": 1.0,
        "incomingMult": 1.0,
        "cats": {},
        "weps": {},
    }
    text = read_text_safe(DATA_DIR / "damage_rules.txt")
    for line in text.splitlines():
        parts = line.split("\t")
        if len(parts) < 2:
            continue
        tag = parts[0].strip()
        if tag == "ENABLED":
            rules["enabled"] = parts[1].strip() in ("1", "true", "True")
        elif tag == "SCOPE":
            sc = parts[1].strip().lower()
            if sc in ("human", "allies", "all"):
                rules["scope"] = sc
        elif tag == "GLOBAL_MULT":
            try:
                rules["globalMult"] = round(max(0.05, min(50.0, float(parts[1]))), 3)
            except ValueError:
                pass
        elif tag == "INCOMING_MULT":
            try:
                rules["incomingMult"] = round(max(0.0, min(20.0, float(parts[1]))), 3)
            except ValueError:
                pass
        elif tag in ("CAT", "WEP") and len(parts) >= 4:
            key = parts[1].strip().lower()
            md = parts[2].strip().lower()
            if key and md in ("mult", "min", "fixed", "sweet"):
                try:
                    entry = {"mode": md, "value": round(float(parts[3]), 3)}
                    if md == "sweet":
                        lo = round(max(0.0, min(1000.0, float(parts[4]) if len(parts) >= 5 else 0.0)), 1)
                        hi = round(max(lo, min(1000.0, float(parts[5]) if len(parts) >= 6 else 80.0)), 1)
                        entry["minDist"] = lo
                        entry["maxDist"] = hi
                    if tag == "CAT":
                        rules["cats"][key] = entry
                    else:
                        rules["weps"][key] = entry
                except ValueError:
                    pass
    return rules


def parse_damage_log() -> list[dict]:
    out: list[dict] = []
    text = read_text_safe(DATA_DIR / "damage_log.txt")
    for line in text.splitlines():
        parts = line.split("\t")
        if len(parts) < 7:
            continue
        wep_raw = parts[2].strip()
        info = RESOLVER.resolve_mastery_item_rich(wep_raw)
        try:
            orig_d = float(parts[3])
            new_d = float(parts[4])
            dist = float(parts[6])
        except ValueError:
            continue
        out.append(
            {
                "t": parts[0].strip(),
                "dir": parts[1].strip(),
                "weaponId": wep_raw.lower(),
                "weaponRaw": wep_raw,
                "label": info["label"],
                "orig": round(orig_d, 1),
                "final": round(new_d, 1),
                "rule": parts[5].strip(),
                "dist": int(round(dist)) if dist >= 0 else -1,
                "flag": parts[7].strip() if len(parts) > 7 else "",
            }
        )
    out.reverse()
    return out[:25]


def _is_process_running(exe_name: str) -> bool:
    """Fast (<3ms) in-process Win32 check via CreateToolhelp32Snapshot (no tasklist subprocess)."""
    try:
        kernel32 = ctypes.windll.kernel32
        TH32CS_SNAPPROCESS = 0x00000002

        class PROCESSENTRY32W(ctypes.Structure):
            _fields_ = [
                ("dwSize", ctypes.c_uint32),
                ("cntUsage", ctypes.c_uint32),
                ("th32ProcessID", ctypes.c_uint32),
                ("th32DefaultHeapID", ctypes.c_size_t),
                ("th32ModuleID", ctypes.c_uint32),
                ("cntThreads", ctypes.c_uint32),
                ("th32ParentProcessID", ctypes.c_uint32),
                ("pcPriClassBase", ctypes.c_long),
                ("dwFlags", ctypes.c_uint32),
                ("szExeFile", ctypes.c_wchar * 260),
            ]

        snap = kernel32.CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0)
        if snap in (-1, 0, ctypes.c_void_p(-1).value):
            return False
        try:
            pe = PROCESSENTRY32W()
            pe.dwSize = ctypes.sizeof(PROCESSENTRY32W)
            target = exe_name.lower()
            ok = kernel32.Process32FirstW(snap, ctypes.byref(pe))
            while ok:
                if (pe.szExeFile or "").lower() == target:
                    return True
                ok = kernel32.Process32NextW(snap, ctypes.byref(pe))
        finally:
            kernel32.CloseHandle(snap)
    except Exception:
        pass
    return False


def read_live_status() -> dict:
    status = {
        "running": _is_process_running("bfv.exe"),
        "version": "",
        "player": "",
        "team": 0,
        "map": "",
        "mapZh": "未进图",
        "kit": "",
        "alive": False,
        "syncCount": 0,
        "updatedAt": 0,
    }

    spath = DATA_DIR / "status.txt"
    if spath.exists():
        try:
            raw = json.loads(read_text_safe(spath))
            status.update(
                {
                    "version": raw.get("version", ""),
                    "player": raw.get("player", ""),
                    "team": raw.get("team", 0),
                    "map": raw.get("map", ""),
                    "mapZh": nz.translate_map(raw.get("map", "")),
                    "kit": raw.get("kit", ""),
                    "alive": bool(raw.get("alive", False)),
                    "syncCount": int(raw.get("syncCount", 0)),
                    "updatedAt": int(spath.stat().st_mtime),
                }
            )
        except Exception:
            pass
    return status


def detect_player_name(status: dict, kit_presets: dict, mastery_map: dict) -> str:
    if status.get("player"):
        return status["player"]
    for src in (kit_presets, mastery_map):
        if src:
            return sorted(src.keys())[0]
    dtxt = read_text_safe(DATA_DIR / "dump.txt")
    for line in dtxt.splitlines()[:5]:
        if line.startswith("player="):
            return line.split("=", 1)[1].split(" ", 1)[0].strip()
    return DEFAULT_PLAYER


def find_dual_role_partner(kit_key: str, all_kit_keys: list[str]) -> str | None:
    if "_CombatRole2" in kit_key:
        partner = kit_key.replace("_CombatRole2", "")
    else:
        partner = kit_key.replace("_Base", "_Base_CombatRole2", 1)
    if partner != kit_key and partner in all_kit_keys:
        return partner
    return None


def _build_dynamic_fields() -> dict:
    kit_presets, veh_presets = parse_presets()
    mastery_map = parse_mastery()
    status = read_live_status()
    player_name = detect_player_name(status, kit_presets, mastery_map)
    player_mastery = mastery_map.get(player_name, [])
    total_kills = sum(r["kills"] for r in player_mastery)
    total_hs = sum(r["headshots"] for r in player_mastery)
    primary_kills = sum(r["kills"] for r in player_mastery if r["category"] == "primary")
    primary_maxed = sum(1 for r in player_mastery if r["category"] == "primary" and r.get("isMax"))
    veh_kills = sum(r["kills"] for r in player_mastery if r["category"] == "vehicle")
    combat_kills = sum(r["kills"] for r in player_mastery if r["category"] == "combat")
    return {
        "player": player_name,
        "status": status,
        "presets": kit_presets.get(player_name, {}),
        "vehiclePresets": veh_presets.get(player_name, {}),
                                        "mastery": {
            "totalKills": total_kills,
            "totalHeadshots": total_hs,
            "hsRate": round((total_hs / total_kills) * 100, 1) if total_kills > 0 else 0.0,
            "infantryKills": primary_kills,
            "primaryMaxed": primary_maxed,
            "vehicleKills": veh_kills,
            "combatKills": combat_kills,
            "items": player_mastery,
        },
            }


def build_status_payload() -> dict:
    """Fast lightweight payload for 5s heartbeat polling (<15ms)."""
    with _state_lock:
        dyn = _build_dynamic_fields()
        live_mtime = _file_mtime(DATA_DIR / "company_catalog.json")
        dyn["catalogChanged"] = live_mtime > _decorated_static_sig[0] and _decorated_static_sig[0] >= 0
        return dyn


def build_state_payload() -> dict:
    with _state_lock:
        static = build_decorated_static()
        dyn = _build_dynamic_fields()
        return {
            "version": "2.7",
            "player": dyn["player"],
            "status": dyn["status"],
            "activeMods": {},
                        "mapsSeen": static["mapsSeen"],
            "lastMapZh": static["lastMapZh"],
            "kits": static["kits"],
            "weaponsCatalog": static["weaponsCatalog"],
            "characters": static["characters"],
            "vehicles": static["vehicles"],
            "presets": dyn["presets"],
            "vehiclePresets": dyn["vehiclePresets"],
                                                            "mastery": dyn["mastery"],
            "weaponSlotZh": nz.WEAPON_SLOT_ZH,
                    }


def toggle_window_topmost(enable: bool) -> bool:
    global _topmost_enabled
    user32 = ctypes.windll.user32
    HWND_TOPMOST = -1
    HWND_NOTOPMOST = -2
    SWP_NOMOVE = 0x0002
    SWP_NOSIZE = 0x0001
    SWP_SHOWWINDOW = 0x0040

    found_hwnds: list[int] = []
    WNDENUMPROC = ctypes.WINFUNCTYPE(ctypes.c_bool, ctypes.c_void_p, ctypes.c_void_p)

    def enum_cb(hwnd, _lparam):
        if user32.IsWindowVisible(hwnd):
            length = user32.GetWindowTextLengthW(hwnd)
            if length > 0:
                buf = ctypes.create_unicode_buffer(length + 1)
                user32.GetWindowTextW(hwnd, buf, length + 1)
                if WINDOW_TITLE_MARKER in buf.value:
                    found_hwnds.append(hwnd)
        return True

    user32.EnumWindows(WNDENUMPROC(enum_cb), 0)
    flag = HWND_TOPMOST if enable else HWND_NOTOPMOST
    for hwnd in found_hwnds:
        user32.SetWindowPos(hwnd, flag, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_SHOWWINDOW)
    _topmost_enabled = enable
    return bool(found_hwnds)


