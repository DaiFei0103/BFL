# BF5 `loadouts.json` 格式、槽位与专长写回规范

> 本文合并并替代已删除的 `HANDOFF_2.2.md` 全部有效结论（基线 `f3195b1` → 专长正式接入 `1e16687` → 0.3 整理）。
> 原则：**不要重新挖内存造编号、不要恢复 `preset.txt` 热注入、不要写 `sync_trigger.txt`。**

## 1. 文件位置与顶层结构

- 路径：`%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json`（TONGA 1.0.3+）。
- 顶层字段：`version`、`loadouts`（兵种配装字典）、`weapons`（武器皮肤/瞄具/专长字典）、`vehicles`（载具外观/专长字典）、`characters`（v3 顶层角色表，勿动）、`old`（旧迁移残留，勿动）。
- 所有 32 位小写 hex GUID 均为 `Guid.ToByteArray()`（Python `uuid.UUID(s).bytes_le.hex()`，也称 `rev422`）的小写无横线 hex。
- 必须用 `JsonNode` 原地编辑目标属性，保留 `version`、未知字段、条目内 `flagA/flagB` 及其它未改记录；落盘走备份 + 临时文件原子替换。

## 2. 两套槽位编号（禁止混用）

### 2.1 BFL `kit.Weapons` 的 key = `CustomizationSlotType`

来源：`Tonga-Loadout/Server/init.lua` 的 `getSlotWeapons(kit, slot)` 取 `kit.WeaponTable.UnlockParts[slot + 1]`（Lua 1-based），即 BFL key = `UnlockParts` 的 0-based 下标：

| BFL `kit.Weapons` key | `CustomizationSlotType` | 含义 | 写回 |
|---|---|---|---|
| `"0"` | 0 `PrimaryWeapon` | 主武器 | 写 |
| `"1"` | 1 `SecondaryWeapon` | 副武器 | 写 |
| `"2"` | 2 `GadgetOne` | 配备 1 | 写 |
| `"3"` | 3 `Gasmask` | 工程/建造工具（固定 `U_BuildTool_Shared`） | **不写** |
| `"4"` | 4 `Unused` | 不存在 | **不写** |
| `"5"` | 5 `GadgetTwo` | 配备 2 | 写 |
| `"6"` | 6 `Grenades` | 手雷 | 写 |
| `"7"` | 7 `Melee` | 近战武器 | 写 |

### 2.2 TONGA `loadouts.<key>.slots[*].slot` = `UISoldierWeaponSlot`（合法域 `0..5`）

硬证据：
- `BFVSDK.dll` 枚举：`Primary=0, Secondary=1, GadgetOne=2, GadgetTwo=3, Grenade=4, Melee=5, Count=6`。
- TONGA 1.0.3 读盘与重装备钩子硬限制 `slot` 在 `0..5`（>5 直接丢弃）。真存档锚点：`0`=主武器、`1`=`U_M1911_Origin` 副武器、`5`=`U_Dadao` 近战。

| TONGA `slot` | 含义 | BFL `kit.Weapons` key |
|---|---|---|
| 0 | 主武器 | `"0"` |
| 1 | 副武器 | `"1"` |
| 2 | 配备 1 | `"2"` |
| 3 | 配备 2 | `"5"` |
| 4 | 手雷 | `"6"` |
| 5 | 近战 | `"7"` |

- 代码唯一准绳：`GameLoadoutWriter.BflSlotToTongaSlot`（公开静态换算表）。
- 新建 `slots` 项默认字段：`{"flagA": false, "flagB": true, "slot": <TONGA slot>, "item": ..., "itemName": ...}`；已存在项保留原 `flagA/flagB`。
- 「（未装备）」语义：TONGA `slots` 是稀疏覆盖表，**移除对应 `slot` 项即恢复默认**。只清理 UI 明确选择清空并传入 `clearedSlotKeys` 的非主武器槽，绝不能因为 `_draft.Weapons` 缺 key 就全删。

## 3. 各字典条目格式

### 3.1 `loadouts`（兵种配装条目）

- **v3（`version >= 3`）**：key = 兵种 customization asset 的 `__InstanceGuid` bytes_le hex（TONGA 1.0.3 不写 `kit` 字段）。`TryResolveKitEntryKey` 匹配顺序：条目内 `kit` 字段 → `LoadoutHexIndex.KitKeyMatches` → `KitGuidHexFor(kitKey)`（允许新建，附 `kit: "Gameplay/Kits/CombatRoles/" + kitKey`）→ 学习缓存 `%LOCALAPPDATA%\BFL\game_loadout_map.json`。
- **v2（`version: 2`）**：key 为 `NumKey(ulong n)`（前 8 字节 `n`、后 8 字节 `n+1` 小端拼接 hex），条目带 `kit` 路径；查不到编号时跳过并写中文 `SkippedReasons`，绝不编造。
- `slots[*].item`：v3 写 `LoadoutHexIndex.GuidHexForPath(assetPath)` 返回的 bytes_le hex；v2 写 `NumKey`。BFL 同步写 `itemName`（资产路径）方便可读性，回读端 `*Name` 缺失时用 `PathsForHex` 反查。
- `character`：角色 `UnlockAsset`/`Customization` 资产 bytes_le hex，同时写 `characterName`（角色 EBX 路径，如 `Characters/CD/...`）。所有非主武器与角色路径在 `loadout_guid_index.txt` 中覆盖率为 100%。

### 3.2 `weapons`（武器皮肤、瞄具、专长）

- key = 主武器 `item` 值（v3 为 `u_<weapon>` 资产 bytes_le hex，如百式 `u_type100` = `564041ae1daf80479b093c277f6bc550`）。
- 记录结构：`name`、`skin`（数组）、`talents`（数组），保留其它未知字段。
- `skin[*]`：`slot`（0 sights, 1 receiver, 2 stock, 3 barrel, 4 muzzle, 6 magazine, 7 grip；charm 8 保留不动）、`slotName`、`value`、`valueName`。
  - 已有 `skin` 数组时只替换对应部位/瞄具；新建记录按 `KnownSkinSlotsOrder` 生成非默认部位。
  - v3 的 `value` 优先用 `LoadoutHexIndex.GuidHexForPath(部件路径)`；副武器/配备/手雷/近战只写 `slots`，不碰 `weapons` 字典。
  - 注意区分「兵种可用武器候选列表」（`kit.Weapons["0"]`）与「存档当前已装备主武器」（`GetKitOverlay` 读出的 `slot:0`）。

### 3.3 `vehicles`（载具外观与专长）

- key = 该子型号 `*_Customization_Asset` 根资产 GUID 的 bytes_le hex（`LoadoutHexIndex.CustomizationGuidHexFor(variantAssetShort)`）。多子型号车（如 `veh_..._mki_customization_asset` / `mkif_...`）各自独立条目，读写必须落在同一 key 上（`GetCustomizationEntryKey` / `GetKnownVehicleEntryKey` / `TryResolveWriteVehicleEntryKey`）。
- `appearance`：`slot 0` = 涂装、`slot 1` = 车体装饰、`slot 2` = 炮塔装饰，元素 `{"slot": n, "value": ..., "valueName": ...}`。
  - v3 用对照表项 `value3`（UnlockAsset 实例 GUID bytes_le hex），v2 用 `value`（`NumKey`）。`kind == "default"` 表示省略该槽用默认；保留非 0/1/2 槽与 `slots`（阵营数据）。

## 4. 专长 `talents`（已实机验证）

### 4.1 步兵武器专长（百式 4/4 实机验证通过）

- 写入位置：`weapons[<主武器 item hex>].talents` = 数组 `[{ "slot": Tier, "talent": "<UnlockAssetGuid bytes_le hex>" }]`。
- `slot` 是 **`Tier` 层号（0~3），不是树里 Item 下标**：官方 `SpecializationTreeAsset` 根对象 `Item0`~`Item17` 共 18 个 `SpecializationItem`（字段 `UnlockAssetGuid`、`Tier`=`UISpecializationTier_0..3`、`Column`=`UISpecializationColumn_0..1`；`SpecializationLink` 只是 `SourceIndex`/`TargetIndex` 连线）。
- `talent` hex 直接等于 `OfflineSpecNode.UnlockGuid`（来自 `state_cache.json` `weaponsCatalog[*].specTree`）经 `TalentGuidService.GuidToLeHex` 转换的值（与官方树 `UnlockAssetGuid` 全库 553/553 一致，且等于 `U_Spec_*` `UnlockAsset` 根对象 `__InstanceGuid`）。
  - 反面教训：早期 A/B 实验写进了另一清单里的错误包装 GUID 导致 0 生效；用对 `UnlockGuid` 后二式、百式均 4/4 精确生效。
  - 百式实测「左、右、右、左」：`cc4d22d0d300634ea778218187107140`(slot0)、`ee2242edb93a724295d72c73ec2675a7`(slot1)、`587eda22c9dffa47a1947120cf262477`(slot2)、`fb3c86b7b1115332ae3af43a4bc99e00`(slot3)。

### 4.2 载具专长（与灰狗真实存档 6/6 对齐）

- 写入位置：`vehicles[<Customization_Asset hex>].talents` = 数组 `[{ "slot": Tier, "talent": "<节点 UnlockAsset 根实例 GUID bytes_le hex>" }]`。
- `slot` 是 **`Tier` 层号（0~5）**，不是战斗装备槽名。证据：灰狗存档自带 6 个 `talent` hex 与其官方 `SpecializationTreeAsset` 的 `Tier0`~`Tier5` 选中节点 6/6 顺序精确匹配。
- 车辆树同样为 `Item0..17`，共 6 层 × 最多 3 列（部分车部分层只有 2 列）。节点解锁资产分 `U_VEH_*`（UnlockAsset）和 `MU_VEH_*`（MultiUnlockAsset）两类，必须都包含。
- BFL 侧映射：`state_cache.json` 车辆 `variants[*].specTree.nodes` 的 `token`（小写）= 对应 `U_VEH_*`/`MU_VEH_*` 资产文件名小写（514/514 界面节点全中、0 冲突），去重后 470 条 `token -> guidLe` 存入 `Resources/OfflineCompany/vehicle_talent_guids.json`（`{"byToken": {...}}`），已作为 `EmbeddedResource` 内嵌并由 `TalentGuidService.VehicleTalentHex(token)` 读取。
- **过期旧 hex**：个别车（如美洲狮 Puma）老存档里残留的 6 个 `talent` hex 在当前全部 EBX 资产和字段 GUID 中都查不到，属历史旧 GUID，所以以前怎么配都不生效。BFL 保存一次会用当前官方树 GUID 覆盖即可（旧记录未保存前保持原样）。
- 保存规则：按 `preset.Specs`（Token 列表）解析出节点写入 `slot=node.Tier`、`talent=hex`；无映射节点跳过并记入 `SkippedReasons`，不瞎编 hex。

### 4.3 TONGA 装备与回读机制

- `Tonga.dll` 装备循环（约 `0x18005bb30`）遍历 `talents`，拿 `talent` GUID 与当前武器/载具实例的解锁部件列表逐项比对，命中才调 `vtable+0x1e0` 装备。
- 日志 `re-equipped ... talents (N of M live)`：`M` 是存档里全部武器+载具 `talents` 条目总数，`live` 是真正装到当前参与重装备对象上的数量。未拿在手上的枪专长不会在该次显示生效。

## 5. 种子对照表与 `LoadoutTableResources`

`src/BFL/Resources/OfflineCompany/LoadoutTables/` 内 6 张表均已内嵌为 `EmbeddedResource`（LogicalName 前缀 `BFL.OfflineCompany.Tables.`），运行时 `LoadoutTableResources.EnsureAvailable()` 在 `LoadoutHexIndex`、`GameLoadoutWriter`、`WeaponSightCatalogService`、`OfflineCompanySetupService` 读表前自动补齐缺失文件：

| 文件 | 用途 |
|---|---|
| `loadout_guid_index.txt` | v3 主索引（`H\t<hex>\t<path(s)>`、`P\t<path>\t<hex>`），覆盖武器/部件/瞄具/角色/兵种 customization 等 |
| `loadout_map_final.json` | 旧 v2 编号主字典（`assets`、`numbers`、`kitKeys` 等），仅 v2 需要 |
| `loadout_sight_values.json` | `sightValues` 瞄具路径小写 → 默认 `value` hex（v3 优先走 `GuidHexForPath`） |
| `loadout_weapon_catalog.json` | `catalog` 武器涂装部位展开（源自内置 `Catalog.lua`），写套装皮肤时展开各部件路径 |
| `vehicle_appearance_catalog.json` | 载具变体编号、外观桶 token → `{kind, value, valueName, value3}`、`teams` 阵营项 |
| `weapon_sight_catalog.json` | 各武器 `WeaponSocket_Optics` 有序瞄具列表与涂装/准星 SVG 相对路径（图标文件由 `export_ui_icons.ps1` 在首次提取时导出） |

释放策略：**本地已存在同名文件一律跳过不覆盖**；`LoadoutHexIndex` 与 `GameLoadoutWriter.EnsureTables` 对每张表独立 try/catch 加载，单张损坏不会拖垮其余表。

## 6. 安全自验规范（必做）

1. 自验前后记录真 `loadouts.json` 的 SHA-256，测试结束后核对**完全未变**。
2. 所有 `WriteKitLoadout` / `WriteVehicleAppearance` / `GetKitOverlay` / `GetVehicleOverlay` 测试传 `loadoutsPathOverride` 指向临时目录里的副本（覆盖 v3；涉及 v2 时另备 `version:2` 副本）。
3. 注意 `GameLoadoutService.Learn()` 会学习带 `kit` 字段的条目写入 `%LOCALAPPDATA%\BFL\game_loadout_map.json`——副本自验前备份该文件，若被测试写入则还原。
4. 自验程序若要读 `OfflineCompany/`，运行目录需在仓库内（如 `G:\BFL_Beta\.selftest_bin`，测试完删除），使 `OfflineCompanyPaths.RootDir` 能向上定位到仓库根。
5. 断言参考：非目标武器记录序列化完全不变、皮肤项数不被意外清空、`slots` 中 TONGA `slot` 全部 `0..5` 且一一对应、专长写后 `GetKitOverlay` 回读的 `SpecTokensByWeapon` / `TalentEntries` 与勾选一致、游戏运行中拒写生效。
