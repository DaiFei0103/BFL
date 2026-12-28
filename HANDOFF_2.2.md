# BFL BF5 配装写回（2.2：写 `loadouts.json`）交接档案

> 更新时间：2026-12-28（GMT+8），基线提交 `f3195b1`（随后续提交推进，用 `git log -1` 查看）。
> 本文件记录 `loadouts.json` 的真实格式、两套槽位编号换算、已完成的写回范围与自验方法。
> 配合 `HANDOFF.md` 一起读。**不要重新挖内存、不要重造 GUID 对照表、不要恢复 `preset.txt` 热注入。**

---

## 1. 一句话现状

- **唯一真相源**：`%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json`（TONGA 1.0.3 的 LocalLoadouts 存档）。
  - `preset.txt` 热注入已废弃（插件 `Tonga-Loadout/Server/init.lua` 与 BFL 均已停用）；BFL 仅在打开草稿时读它作初值，随后用 `loadouts.json` 覆盖，保存按钮不写 `preset.txt`，严禁写 `sync_trigger.txt`。
- **已完成并验收**：主武器换枪 + 整枪涂装 + 分部位涂装 + 瞄具写回与回读；载具涂装 / 车体装饰 / 炮塔装饰写回与回读；TONGA 1.0.3 v3（GUID hex）与旧 v2（NumKey hex）双格式分流；皮肤/瞄具按枪全局通用。
- **本批功能块（用户拍板范围）**：
  1. 副武器 / 配备 1 / 配备 2 / 手雷 / 近战写入 `loadouts.json`（含「（未装备）」清空该槽自定义项）。
  2. 士兵角色 / 精英英雄写入 `loadouts.json` 的 `character`。
  3. 步兵档案右侧面板**移除衣物换装区块**，只保留「士兵角色 · 精英英雄」。
- **更新（2026-12-28 已实机验证并正式接入）**：~~专长写回不做~~ → **步兵武器与载具专长均已正式读写**！规则：步兵 `talents` = `{slot: Tier(0..3), talent: 节点 UnlockGuid 的 bytes_le hex}`；载具 `talents` = `{slot: Tier(0..5), talent: 官方树节点 U_VEH_*/MU_VEH_* UnlockAsset 根实例 GUID 的 bytes_le hex}`，外层挂该车型号的 `*_Customization_Asset` GUID key。载具 token→hex 对照内嵌在 `Resources/OfflineCompany/vehicle_talent_guids.json`（由 `TalentGuidService` 读取）。仍不做：衣物写回、v2 未知编号补齐（查不到就跳过并说明，绝不编造）。

---

## 2. 两套槽位编号（本批最关键，禁止直接拿 BFL 槽号写盘！）

### 2.1 BFL 界面槽号（`kit.Weapons` 的 key）= `CustomizationSlotType` 数值

来源已核实：`Tonga-Loadout/Server/init.lua` 的 `getSlotWeapons(kit, slot)`（271–294 行）取 `kit.WeaponTable.UnlockParts[slot + 1]`（Lua 1-based），即 **BFL key = `UnlockParts` 的 0-based 下标 = `CustomizationSlotType`**：

| BFL `kit.Weapons` key | `CustomizationSlotType` | 含义 | 备注 |
|---|---|---|---|
| `"0"` | 0 `PrimaryWeapon` | 主武器 | 所有兵种都有 |
| `"1"` | 1 `SecondaryWeapon` | 副武器（手枪等） | |
| `"2"` | 2 `GadgetOne` | 配备 1（筒子 / PIAT / 医疗包等） | |
| `"3"` | 3 `Gasmask` | **工程/建造工具** | 实测 32 个兵种这里固定只有 `U_BuildTool_Shared`，不属 TONGA 6 槽，不写 |
| `"4"` | 4 `Unused` | 不存在于目录 | 32 兵种均不出现 |
| `"5"` | 5 `GadgetTwo` | 配备 2（炸药 / 地雷 / 烟雾枪等） | |
| `"6"` | 6 `Grenades` | 手雷 | |
| `"7"` | 7 `Melee` | 近战武器（大刀 / 刺刀等） | |

### 2.2 TONGA 存档 `loadouts.<key>.slots[*].slot` = `UISoldierWeaponSlot`（合法域 `0..5`）

硬证据链：
1. `BFVSDK.dll` 中 `UISoldierWeaponSlot` 枚举精确定义了游戏的 6 个武器槽：
   `Primary=0, Secondary=1, GadgetOne=2, GadgetTwo=3, Grenade=4, Melee=5, Count=6`。
2. TONGA 1.0.3 反汇编证实读盘与钩子都硬限制 `0..5`：
   - 读盘处 `cmp slot, 5; ja skip`（>5 或负数直接丢弃；BFL 近战若误写 `slot:7` 会被丢掉，`slot:5` 会串到近战槽）。
   - TONGA 挂在游戏 `0x140ac37f0`（基址 `0x1409a1f50 + 0x1218a0`）的钩子 `0x180128530`：入参 `r9d = slot` 判 `< 6` 后按 `slot` 存入缓存与 JSON；重装备时 `slot` 原样回传游戏函数，TONGA 自身不做 `CustomizationSlotType` 换算。
   - 自检处按 `[kitObj + 0x50 + slot*16]` 比较 6 个槽位的物品 GUID（连续 6×16 字节）。
3. 真存档锚点实测：`slot 0` = 主武器（FG42 / 99式 / M2 卡宾等）、`slot 1` = 副武器（`U_M1911_Origin`）、`slot 5` = 近战（`U_Dadao` 大刀）。三点与 `UISoldierWeaponSlot` 完全吻合；全盘历史备份从未出现 `slot 2/3/4` 之外的值，也没有 6/7。

### 2.3 固定换算表（代码唯一准绳）

| TONGA `slot` | 含义（`UISoldierWeaponSlot`） | BFL `kit.Weapons` key |
|---|---|---|
| 0 | 主武器（`Primary`） | `"0"` |
| 1 | 副武器（`Secondary`） | `"1"` |
| 2 | 配备 1（`GadgetOne`） | `"2"` |
| 3 | 配备 2（`GadgetTwo`） | `"5"` |
| 4 | 手雷（`Grenade`） | `"6"` |
| 5 | 近战（`Melee`） | `"7"` |

- 反向（存档 → BFL）：BFL key `"1"→1, "2"→2, "5"→3, "6"→4, "7"→5, "0"→0`。BFL `"3"`（建造工具）不参与写回。
- 新建 `slots` 项默认字段：`{"flagA": false, "flagB": true, "slot": <TONGA slot>, "item": ..., "itemName": ...}`；已存在的项保留其原 `flagA/flagB`。
- 「（未装备）」语义：从 `slots` 数组中移除对应 TONGA `slot` 的项（TONGA 的 `slots` 是稀疏覆盖表，缺席即使用默认配备）。**不能**因为 `_draft.Weapons` 缺某个 key 就全删，只删 UI 明确标记清空（`clearedSlotKeys`）且在本兵种 `kitInfo.Weapons` 中存在的非主武器槽。

---

## 3. `loadouts.json` 字段格式（v3 与 v2）

顶层字段：`version`、`loadouts`（兵种配装字典）、`weapons`（武器皮肤/瞄具/专长字典）、`vehicles`（载具外观字典）、`characters`（v3 顶层角色表，勿动）、`old`（旧数据迁移残留，勿动）。修改时用 `JsonNode` 原地编辑，保留所有未知字段。

### 3.1 `loadouts` 条目键（key）与兵种匹配

- **v3（`root.version >= 3`）**：key 是兵种 customization asset 的 `__InstanceGuid` 的 `Guid.ToByteArray()`（即 `bytes_le`）32 位小写 hex，例如 `AlliedMedic_Base` 等。**TONGA 1.0.3 不再写 `kit` 字段**。匹配优先级（`TryResolveKitEntryKey`）：
  1. 已有条目的 `kit` 字段末段或 `LoadoutHexIndex.KitKeyMatches(prop.Key, kitKey)` 命中；
  2. `LoadoutHexIndex.KitGuidHexFor(kitKey)`（v3 允许新建，附 `kit: "Gameplay/Kits/CombatRoles/" + kitKey`，TONGA 读取按 GUID 匹配）；
  3. 已知编号 / 已学习键（`%LOCALAPPDATA%\BFL\game_loadout_map.json`）。
- **v2（`version: 2`）**：key 是兵种 `NumKey`（格式见下），条目内有 `kit` 路径字段。内置已知 13 份兵种编号（`KnownKitNumbers`），其余需条目已存在或已被学习，否则提示「先在游戏里切到该兵种保存一次让 BFL 学会编号」。

### 3.2 `slots[*]` 与 `character` 的 `item` / `character` 值

- **v3**：写 `Guid.ToByteArray()` 的 32 位小写 hex。BFL 统一通过 `LoadoutHexIndex.GuidHexForPath(assetPath)` 获取（`loadout_guid_index.txt` 提供）。
  - 实测覆盖率：BFL 全部非主武器选项（key 1/2/5/6/7）与全部 71 个角色路径的 GUID 覆盖率均为 **100%**。
- **v2**：写 `NumKey(ulong n)`：16 字节小端拼接——前 8 字节为 `n`，后 8 字节为 `n + 1`，转小写 hex（见 `NumKey()`）。
  - 编号来自 `loadout_map_final.json` 的 `assets`（路径小写反查）或唯一内部解锁名兜底（`TryFindPartNumber`）。
  - v2 覆盖率不全（副武器、配备、手雷、近战约缺 1 成，角色 53/71），查不到编号时必须**保留原值、跳过该项并写入中文 `SkippedReasons`**。
- **辅助字段**：BFL 写入时同步写 `itemName`（资产路径）与 `characterName`（角色 EBX 路径，形如 `Characters/CD/Soldier/...`）。TONGA 自己保存时不写 `*Name`，BFL 回读侧 `GameLoadoutService` 两者都支持（优先 `*Name`，缺失时 `PathsForHex` 反查）。

### 3.3 主武器皮肤与瞄具（`weapons` 字典）

- key = 主武器的 `item` 值（v3 GUID hex / v2 `NumKey`），记录结构：`name`、`skin`（数组）、`talents`（数组，v3 按 `preset.Specs` 写回 `slot=Tier / talent=UnlockGuid bytes_le`）。
- `skin[*]`：`slot`（0 sights, 1 receiver, 2 stock, 3 barrel, 4 muzzle, 6 magazine, 7 grip；charm 8 保留不动，frontsight 5 不主动生成）、`slotName`、`value`、`valueName`。
- 已有 `skin` 数组时只替换已存在对应部位 + 瞄具（瞄具原本没有但玩家选了则补 slot 0 项）；新建武器记录才按 `KnownSkinSlotsOrder` 生成非默认部位。
- 注意：副武器 / 配备 / 手雷 / 近战**只写 `slots` 条目**，不碰 `weapons` 里的皮肤记录。

### 3.4 载具外观（`vehicles`）

- `WriteVehicleAppearance` 写 `vehicles[key].appearance` 的 `slot 0`（涂装 `skins`）、`slot 1`（车体装饰 `chassis`）、`slot 2`（炮塔装饰 `turret`），元素为 `{"slot": n, "value": ..., "valueName": ...}`。
- v3 用对照表项的 `value3`（`__InstanceGuid` hex），v2 用 `value`（`NumKey`）；`kind == "default"` 表示省略该槽用默认；保留非 0/1/2 槽、`slots`（阵营）、`talents`。

---

## 4. 代码入口与职责

- `src/BFL/Services/GameLoadoutService.cs`（只读）：
  - `LoadoutsPath`、`GetKitOverlay(kitKey, kit, state, loadoutsPathOverride)`（支持非 0 槽与角色回读）、`GetVehicleOverlay`。
  - `Learn()` 会把带 `kit` 字段或已知键的条目记入 `%LOCALAPPDATA%\BFL\game_loadout_map.json`；`loadoutsPathOverride` 不阻止 `Learn`（回读含 `kit` 字段的测试副本后若污染学习缓存需还原）。
- `src/BFL/Services/GameLoadoutWriter.cs`（写入，全部 `lock (Sync)` + `IsGameRunning()` 拒写 + `CreateBackup` + `WriteAtomic`）：
  - `WriteKitLoadout(kitKey, preset, kitInfo = null, weaponInfo = null, loadoutsPathOverride = null, clearedSlotKeys = null)`：步兵配装写回（主武器/皮肤/瞄具 + 非主武器槽 + 角色/精英英雄 + 显式清空槽 `clearedSlotKeys`）。槽位换算常量表为公开的 `GameLoadoutWriter.BflSlotToTongaSlot`。
  - `WriteVehicleAppearance(...)`：载具外观写回。
  - `TryFindPartNumber` / `_assetToNum`（v2 编号）、`LoadoutHexIndex`（v3 GUID 与路径反查）。
- `src/BFL/Services/LoadoutHexIndex.cs`：`GuidHexForPath`、`PathsForHex`、`KitGuidHexFor`、`KitKeyMatches`、`CustomizationGuidHexFor`、`SlotNameFor`。
- `src/BFL/Views/ArchiveInfantryView.xaml.cs`：
  - `LoadDraft()`：先 `LoadoutPresetService.Read`（preset.txt 初值）→ `GameLoadoutService.GetKitOverlay` 覆盖 → 恢复 `SessionDrafts` 会话草稿 → `WeaponAppearanceService.ApplyWithSeed` 套通用皮肤。
  - `BuildSlotCards`：非主武器下拉（首项「（未装备）」Tag `""`），选择写 `_draft.Weapons[slotKey]` 或移除并记入 `_clearedSlots`。
  - `BuildRightPanel`：只渲染士兵角色/精英英雄 `Tile`（设 `_draft.Char = ch.Id`），不渲染衣物。
  - `RenderActionBar`「保存」：更新通用外观 `WeaponAppearanceService.SaveFromDraft` → `GameLoadoutWriter` 写 `loadouts.json`（传 `_clearedSlots`）→ 成功后清对应 `SessionDrafts` 与 `_clearedSlots` → `LoadDraft()` + `RenderAll()` 回读显示。

---

## 5. 数据表与路径清单（`OfflineCompany/`，不入 git）

| 文件 | 用途 |
|---|---|
| `loadout_guid_index.txt` | v3 主索引（`H\t<hex>\t<path>`、`P\t<path>\t<hex>`），覆盖武器、皮肤部件、瞄具、角色、兵种 customization |
| `loadout_map_final.json` | v2 编号主字典：`assets`（路径小写→编号 hex）、`numbers`（编号 hex→`{name,...}`） |
| `loadout_sight_values.json` | `sightValues`：瞄具路径小写 → `value` |
| `loadout_weapon_catalog.json` | `catalog`：武器目录键 → `{defaults, skins: {皮肤键: {部件: rel}}}` |
| `vehicle_appearance_catalog.json` | `teams` 阵营编号、`vehicles` 各变体 `variants` 编号与 `skins/chassis/turret` 桶（含 `value` 与 `value3`） |
| `state_cache.json` | 32 兵种缓存：`kits[*]` 含 `key`、`meta`（`Faction/Class/IsRole2/Label`）、`weapons`（BFL 槽号 key → `{name,label,...}` 列表）、`characters`（`name` 路径、`label`、`isElite`、`id`） |

---

## 6. 安全自验与发布流程（必须照做）

1. **写代码前**：复制备份真存档（例如 `loadouts.backup_xxx_<时间戳>.json`），记录真存档 SHA-256。测试绝不用真存档路径——用 `loadoutsPathOverride` 指向临时副本（同时准备一份 `version:3` 与一份 `version:2` 测试副本）。
2. **副本自验**：
   - 临时写一个 .NET 测试入口或临时控制台脚本调用 `GameLoadoutWriter` + `GameLoadoutService.GetKitOverlay` 做闭环断言：
     - 换副武器（BFL `"1"` → 存档 `slot 1`）、配备 1（`"2"` → `slot 2`）、配备 2（`"5"` → `slot 3`）、手雷（`"6"` → `slot 4`）、近战（`"7"` → `slot 5`）。
     - 断言**不会**出现 `slot > 5`，且 `slots` 中所有 `slot` 与目标一一对应。
     - 主动清空某槽（传 `clearedSlotKeys`）→ 对应 TONGA `slot` 项被移除，其它槽不动；未改动的 `flagA/flagB` 与 `talents` 保留。
     - 换士兵角色与精英英雄 → `character` 更新且 `GetKitOverlay` 回读 `overlay.Char == 所选 Id`。
     - v2 下选一个已知无编号的物品 → 跳过、原值不变、有中文 `SkippedReasons`。
     - 原有主武器/皮肤/瞄具写回与载具外观写回回归通过。
   - 自验前后核对真 `loadouts.json` SHA-256 完全不变；若 `%LOCALAPPDATA%\BFL\game_loadout_map.json` 被学习写入测试数据则还原。
3. **发布与重启**（先确认 `bfv.exe` 未运行并关闭 `BFL.exe`）：
   ```bash
   cd /g/BFL_Beta
   taskkill //IM BFL.exe //F 2>/dev/null
   PUBDIR=$(mktemp -d)
   dotnet publish src/BFL/BFL.csproj -c Release -r win-x64 --self-contained false \
     -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PUBDIR" --nologo -v q
   cp "$PUBDIR/BFL.exe" /g/BFL_Beta/BFL.exe
   ls -la /g/BFL_Beta/BFL.exe   # 预期约 4.28MB，绝不能是 174MB
   rm -rf "$PUBDIR"
   (cd /g/BFL_Beta && ./BFL.exe >/dev/null 2>&1 &)
   ```
   不要用 `--self-contained true`，不要从 Bash 调 PowerShell。提交代码与两份文档到 git，清理临时分析产物后再向用户汇报验收步骤。

---

## 7. 游戏内验收口径（汇报给用户的话术参考）

- 验收前先关游戏。打开 BFL → 用户档案 → 步兵档案：
  1. 选一个兵种，换副武器、配备 1、配备 2、手雷、近战，再换一名士兵角色（或精英英雄），点「保存」。
  2. 开游戏进离线对局部署该兵种，确认上述武器/配备/手雷/近战与角色外观生效；近战装备到身上、配备与手雷数量/种类正确（验证 `slot 2/3/4` 映射没有错位）。
  3. 回 BFL 把其中一项改为「（未装备）」并保存，重进/重部署确认恢复默认；右侧不再出现衣物换装区块。
- 专长现已支持真读写并默认折叠展示已勾选数（2026-12-28 实机验证：百式 4/4 专长按 BFL 指定分支精确生效；载具灰狗存档 6 项专长 6/6 对上官方 6 层树）。
