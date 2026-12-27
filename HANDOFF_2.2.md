# BFL BF5 配装写回(2.2)交接档案

> 生成时间:2026-12-27 16:57(GMT+8)。用户将**新开一个对话**继续此项目。
> 新对话请先完整读完本文件(必要时再参考旧 `HANDOFF.md` 与源码),不必重新挖内存、不必重做映射表、不必重新调研存档格式——这些都已完成并验收。
> **一句话现状:2.2 写回代码一行都还没写,但所需的"字典/对照表"已经全部备好并通过交叉验证。代码停在 commit `eea8d04`,git 工作区干净,玩家真实存档未被测试改动。**

---

## 1. 用户速览:现在做到哪了、还差什么

- **2.1(已完成)**:BFL 能**读出**游戏存档 `loadouts.json` 里已保存的配装,并叠加显示在步兵/载具档案页。
- **2.2(目标,未开工写代码)**:让玩家在 BFL 档案页改配装(换枪、换瞄具、换皮肤等),保存后**写进** `loadouts.json`,进游戏也生效。
- 为什么拖了这么久:发现 Tonga 恢复配装**只认十六进制物品编号**,不认名字。所以先从运行中的游戏内存里把"编号 ↔ 名称/资产路径"字典挖了出来。
- **字典已挖好并验收通过**,按用户决定先放在 `OfflineCompany\` 下使用(跑通后再考虑收编进 `BFL.exe`)。
- 第一刀(最小可用写回)的范围已经讨论好,用户最后还没拍板"先做第一刀"还是"先把另外 19 份兵种变体的编号挖齐一起做"。

---

## 2. 与用户协作的规则(务必遵守,含本轮新反馈)

1. **老规则(2026-12-26)**:大任务拆成小步骤,每步完成后汇报并等用户验收,不要一口气全做完让用户没机会纠错。
2. **本轮新反馈(很重要,2026-12-27 16:57)**:用户明确说"我都看不懂了,现在是在干嘛""分的太细了,我看不懂"。
   - **不要**按"只加一个加载方法""只加一个常量"这种纯技术碎片切步再逐步汇报——用户看不懂也验收不了。
   - **要**按**用户能在游戏里看到/验证的功能块**切分(例如"第一步:能写回主武器和枪皮;第二步:补全其余兵种编号"),每一块做完给出**人话总结**:现在能干什么、还有什么不能干、请你做哪 1~3 步来验收。
   - 汇报少用 `0x` 十六进制、哈希表、内存偏移、`slotName` 等黑话;必要的术语第一次出现时用大白话解释。
   - 少抛技术选择题给用户,给明确推荐并说明理由。
3. **映射表位置决策(用户拍板)**:
   - 先放 `G:\BFL_Beta\OfflineCompany\` 跑通,跑通后再收编成 `EmbeddedResource` 打进 `BFL.exe`。
   - **不要放仓库根目录**。`.gitignore` 已忽略 `/OfflineCompany/`、`/Logs/`、`/BFL.exe`。
   - `_work\` 里的中间产物**不要搬进 `BFL_Beta`**。
4. **旧 `HANDOFF.md` 里的硬约束仍有效**:
   - 严禁写 `sync_trigger.txt`;`preset.txt` 测试不能被污染(截至目前 mtime 仍是 `Dec 24 19:13`)。
   - Clean-room:游戏数据、`loadout_map_final.json` 等都不进 git(已在 `OfflineCompany\` 下被 ignore)。
   - **张力提醒**:旧 `HANDOFF.md` 写"`preset.txt` 是唯一真相源,只写它"。而 2.2 要写的是**另一套文件** `loadouts.json`(DISPATCH/TONGA 客户端 LocalLoadouts 的存档,不是插件 preset)。这是用户明确要求的方向。`preset.txt`(插件热注入)与 `loadouts.json`(客户端存档)在游戏内同时存在时**谁覆盖谁、是否冲突,尚未实测**,第一刀就是实测这件事。

---

## 3. 关键路径与文件清单

### 3.1 仓库与编译
- 仓库:`G:\BFL_Beta`(.NET 9 WPF,主项目 `src\BFL\BFL.csproj`)
- 最新提交:`eea8d04`(载具涂装/装饰图标),其前:`c3e1098`(载具档案精简)、`432c3bd`(2.1 档案读取 loadouts.json)、`b0716d8`(档案离线容错)。
- 编译与发布单文件(替换根目录 `BFL.exe` 前先结束进程):
  ```bash
  cd /g/BFL_Beta && dotnet build src/BFL/BFL.csproj -c Release --nologo
  taskkill //IM BFL.exe 2>/dev/null
  dotnet publish src/BFL/BFL.csproj -c Release -r win-x64 --self-contained false \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o /tmp/bfl-publish
  cp /tmp/bfl-publish/BFL.exe /g/BFL_Beta/BFL.exe
  ```

### 3.2 2.2 目标与现成数据表(都在 `OfflineCompany\`,程序用 `OfflineCompanyPaths.RootDir` 定位)
`OfflineCompanyPaths.RootDir` 定义在 `src\BFL\Services\OfflineCompanyPaths.cs:16`:开发态为仓库根 `OfflineCompany`,发布态为 `BFL.exe` 同级 `OfflineCompany`。

| 文件 | 用途 | 状态 |
|---|---|---|
| `%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json` | **2.2 写回目标**。Tonga 客户端 LocalLoadouts 存档 | 原始未动,已备份 |
| `OfflineCompany\loadout_map_final.json` (1.86MB) | 编号主字典。键: `numbers`(8588)、`assets`(8630, 编号hex→EBX 路径小写)、`dressingTokens`(126, BFL装饰token→编号hex)、`kitKeys`/`vehicleKeys`、`guidRule`、`_note`、`unresolvedAssets`(3) | 已验收,键是**不带 0x 的小写十六进制字符串** |
| `OfflineCompany\loadout_sight_values.json` | 瞄具写回表。`sightValues`: `<瞄具完整资产路径小写>` → `32hex value` | **本次交接新增**,200 条全,已验证 |
| `OfflineCompany\loadout_weapon_catalog.json` (557KB) | 皮肤展开表。`catalog`: `<类别>/<武器名>小写`(如 `smg/nambu_type_2a`)→ `{defaults, sights, skins, skinOptics}` | **本次交接新增**,87 把武器,经真实存档 13 部位交叉验证吻合 |
| 备份 1 | `_work\loadout_backups\loadouts_20261227_163517.json` | 16:35 备份 |
| 备份 2 | `OfflineCompany\loadouts_backup_2.2_start.json` | 同上内容(9,789 字节) |

复现脚本:`C:\Users\DaiFei\WorkBuddy\2026-12-25-21-51-41\_work\prepare_2_2_tables.py`(重新生成后两张表)。

### 3.3 其它重要路径
- BFL 2.1 读取代码:`src\BFL\Services\GameLoadoutService.cs`
  - 内置已知键(`KnownKitGuids`/`KnownVehicleGuids`)、`Learn()` 学习机制,学习文件在 `%LOCALAPPDATA%\BFL\game_loadout_map.json`。
  - `GetKitOverlay` / `GetVehicleOverlay` / `ApplyWeaponSkin` 实现了 `loadouts.json` → BFL token 的转换,写回是它的**逆运算**,代码可直接参考复用。
- 预设保存:`src\BFL\Services\LoadoutPresetService.cs`(`SaveKit` / `SaveVehicle` 写 `preset.txt`,自带 `CreateBackup` / `WriteAtomic` 模式可参考)。
- 兵种分组显示逻辑:`src\BFL\Services\Bf5ArchiveService.cs:430-461`(`ClassName` 归类为 4 兵种,`Role` 区分基础/战斗角色)。
- 插件热注入代码(只读参考,2.2 **不改它**):
  - `D:\Steam\steamapps\common\Battlefield V\plugins\Tonga-Loadout\Server\init.lua`
    - `applyWeaponPreset`(约 866 行):`preset.txt` 的热注入逻辑,**注意**:热注入时 `unlockAssets` 必须包含全部默认部位,否则枪身隐形(`init.lua:923-925` 注释)。这是热注入的规则;**`loadouts.json` 是 Tonga 客户端存档,它自己保存时只写非默认改动部位**(见第 5 节)。
  - `Server\Catalog.lua`:武器皮肤 `defaults`/`skins`/`skinOptics` 数据源(已转成 JSON 放在 `OfflineCompany`)。
  - `plugins\Tonga-Loadout\data\preset.txt`:BFL 档案当前写的地方(玩家名 `HonourToyoro`,已有 5 套兵种配置)。
- 内存调研原始材料(在 workspace `_work\` 下,**不要删 `_work`**):
  - `ebx_index.tsv`(208,796 条 EBX:名称/类型/RootInstanceGuid/FileGuid)
  - `ebx_unlocksub.tsv`、`dressing_map.json`、`catalog_names.json`、`idmap_raw.json`、`vehskin_table.json`、`unlock_names.json`、`mem_probe.py` 等。
  - 详细日志见 `C:\Users\DaiFei\WorkBuddy\2026-12-25-21-51-41\.workbuddy\memory\2026-12-27.md`。

---

## 4. `loadouts.json` 的精确结构(来自真实文件,version = 2)

顶层键:`characters`(空 dict)、`loadouts`(dict)、`vehicles`(dict)、`weapons`(dict)、`version`(int=2)。

**数字编号在 JSON 中的字符串形式**:16 字节小端 = `(n, n+1)` 两个 uint64 拼接。
- 例:`n = 0x36a`(二式冲锋枪)→ `"6a030000000000006b03000000000000"`。
- C# 写法:
  ```csharp
  static string NumKey(ulong n) {
      var b = new byte[16];
      BitConverter.GetBytes(n).CopyTo(b, 0);
      BitConverter.GetBytes(n + 1).CopyTo(b, 8);
      return Convert.ToHexString(b).ToLowerInvariant();
  }
  static bool TryParseNum(string? s, out ulong n) { // 按小端字节解析并校验 hi == lo + 1
  static bool TryParseNum(string? s, out ulong n) {
      n = 0;
      if (string.IsNullOrEmpty(s) || s.Length != 32) return false;
      var bytes = Convert.FromHexString(s);
      var lo = BitConverter.ToUInt64(bytes, 0);
      var hi = BitConverter.ToUInt64(bytes, 8);
      if (hi != lo + 1) return false;
      n = lo; return true;
  }
  ```

### 4.1 `loadouts.<兵种编号 key32>`
真实样例(`0x10d3` 轴心医疗兵):
- `kit`: `"Gameplay/Kits/CombatRoles/AxisMedic_Base"`(资产路径;有的条目如 `0x1358` **没有 `kit` 字段**)
- `slots`: 数组,每项 `{ "flagA": false, "flagB": true, "item": "<物品编号key32>", "itemName": "Gameplay/Weapons/...", "slot": 0 }`
  - **游戏存档里的槽号 `slot` 与 BFL/preset.txt 的槽号不是同一套**:
    - 已证实:存档 `slot:0` = 主武器、`slot:1` = 副武器(`U_M1911_Origin`)、`slot:5` = 近战(`U_Dadao`)。
    - 而 `preset.txt` 里近战在 `7`、装备在 `2`、手雷在 `6`。
  - **因此第一刀只改 `slot == 0` 的主武器项,其他槽位一律原样保留**,不要新增其它槽位。
- `character`: 角色编号 key32 + `characterName`: 角色资产路径(`Characters/CD/Elite/...`)。

### 4.2 `weapons.<武器编号 key32>`
真实样例(键 `"6a03..."` = `0x36a` Nambu):
- `name`: `"Gameplay/Weapons/SMG/Nambu_Type_2A/U_Nambu_Type_2A"`(武器资产路径)
- `skin`: 数组,每项 `{ "slot": 整数, "slotName": 字符串, "value": "<编号或GUID的32hex>", "valueName": "资产路径" }`
  - 已实测出现的 `slot` / `slotName` 对应:
    - `0` = `"sights"`(**值 `value` 是瞄具 GUID 形式的编号**,不是数字编号对)
    - `1` = `"receiver"`、`2` = `"stock"`、`3` = `"barrel"`、`4` = `"muzzle"`、`6` = `"magazine"`、`7` = `"grip"`
    - `8` = `"charm"`(挂件,真实存档里默认是 `CanOpener_01_Charm_Default_Unlock`,编号 `0x156e`)
    - **`slot 5` 在这两把枪的存档里都没出现**;`Catalog` 里的 `frontsight` 部位在存档 `skin` 里也没出现,`frontsight` 对应的 slot 编号**未确认**。
  - **结论**:写 `skin` 时**不要自造未知部位项**。
    - 若该武器在 `weapons` 中**已有记录**:保留原数组的项集合与每项 `slot`/`slotName`,只替换能对应上的项的 `value`/`valueName`;原有的 `charm` 原样保留。
    - 若需**新建**该武器的 `weapons` 记录:`skin` 只写你有确定 `slot` 编号的 7 个 `slotName`(`sights/receiver/stock/barrel/muzzle/magazine/grip`),`charm` 和 `frontsight` 省略不写;`talents` 数组若新建可为 `[]`(专长不写)。
- `talents`: 4 项 `[{ "slot": 0, "talent": "8e8350b0..." }]`。**不写专长**(见第 5 节)。

### 4.3 `vehicles.<载具编号 key32>`(第一刀不写,仅供后续参考)
- `appearance`: `[{"slot":0,"value":"<涂装编号hex>","valueName":"..."}, ...]` —— `0` 涂装、`1` 车体装饰、`2` 炮塔装饰。
- `slots`: `[{"slot":0,"value":"8aeb4e5d...","valueName":"Gameplay/Teams/BFTeamData_GER_Europe"}]` —— **这里是阵营(德军/英军等),不是武器槽!** 新建载具条目时若乱写 `slots` 会出问题,建议若写新车直接照抄同阵营已有载具的 `slots`。
- `talents`: 6 项 GUID。

### 4.4 编号换算规则(`guidRule` / `rev422`)
- **数字编号** ↔ 32hex key:`NumKey(n)`(见上)。字典 `numbers` / `assets` / `dressingTokens` 的键都是不带 `0x` 的十六进制 `n`(如 `"af4"` 表示 `0xaf4`)。
- **瞄具 `value`**:`rev422(RootInstanceGuid)`(RootInstanceGuid 取 EBX 属性,字节序:前 4 字节反序,接 2 字节反序,接 2 字节反序,后 8 字节不动)。
  - 已验证:Nydar 瞄具 `RootInstanceGuid = 024a43d0f748475a874ba404bf35c1b2` → `rev422` = `d0434a0248f75a47874ba404bf35c1b2`,与真实存档 `value` **一字不差**。
  - 已预生成 `loadout_sight_values.json`,直接查表即可,不用在 C# 里实现 `rev422` 和读 EBX。

---

## 5. 实测覆盖率与"哪些能写/哪些不能写"的结论

1. **主武器编号(写 `loadouts.slots[0].item` 与 `weapons` 的键)**:
   - 方法:武器资产路径 `name`(如 `Gameplay/Weapons/.../U_Xxx`)去 `loadout_map_final.json` 的 `assets` 里做**小写精确匹配**,得到编号 hex → `NumKey` 转 32hex。
   - 实测:**184 / 213 命中**。未命中主要是手雷、工具、部分副武器——遇到未命中**跳过并在结果提示里说明**,不要瞎写。
2. **皮肤部件编号(写 `weapons.skin[*].value`)**:
   - 方法:拼路径 `folder + '/' + rel`(其中 `folder` = 武器资产路径去掉最后一段,`rel` 来自 BFL 或 `loadout_weapon_catalog.json` 的 `skins[skinKey][part]` 值,**注意保留 `skins` 字典里的键名但按下面规则映射 slotName**),小写去 `assets` 查编号。
   - 实测:**非默认皮肤部件 6410 / 6469 = 99.09% 命中**;未命中的绝大多数是 `default/` 开头的**默认外观**——游戏里"默认"就是不写该项,**跳过即可**,不是缺陷。
3. **皮肤展开方式(`KK` 整枪皮肤 + `PartSkins` 自定义部位 → 各部位 rel)**:
   - 数据源:`OfflineCompany\loadout_weapon_catalog.json` 的 `catalog`(key = 武器资产路径文件夹最后两段小写,如 `smg/nambu_type_2a`)。
   - **键名与 slotName 换算(重要)**:
     - `Catalog` 的部位键叫 **`foregrip`**,但它对应的 `rel` 文件名是 `..._grip_...`,存档 `slotName` 是 **`grip`**,`slot = 7`。
     - BFL 的 `PartSkins` 键(`p.PartSkins` 里的槽位键)也是 **`foregrip`**(2.1 代码 `slotName == "grip" ? "foregrip" : slotName` 可证)。
     - 其余:键名与 `slotName` 一致(`receiver`/`stock`/`barrel`/`muzzle`/`magazine`)。
   - **写回用"非默认改动项"策略,不要照搬热注入的 defaults 打底**:
     - 整枪皮 `Skin = kk` 时:取 `catalog[key].skins[kk]` 字典,逐部位得到 `rel`,按上面的 slotName 映射后,**只写入该字典里有的部位**(不要额外把 `defaults` 全部写进去)。
     - 若另有 `PartSkins[bflSlot] = rel`(`rel` 形如 `engravedgold/xxx_unlock`,已是相对 `folder` 的相对路径),再用它覆盖对应部位。最终资产路径 = `folder + "/" + rel`。
     - 已交叉验证:对 Nambu `engravedgold` 与 ZK383 `engravedgold` 用 `skins[kk]` 展开,与真实存档里的部位资产路径**完全一致**(金皮该有的部位一个不差)。
     - 若第一刀想更保守:**在已有 `weapons` 记录上改皮肤时,只更新原 `skin` 数组里已存在的 `slotName` 项**,新增部位先不写,风险最低。
4. **瞄具**:
   - `rel` 来自 `OfflineKitPreset.Sight`(形如 `default/type_2a_nydar_default_unlock`)。
   - 资产路径 = `folder + "/" + rel` 小写 → 查 `loadout_sight_values.json` 的 `sightValues` 得 `value`(32hex)。
   - 写入项:`slot: 0, slotName: "sights", value: <查到的>, valueName: folder + "/" + rel`。未选瞄具或查不到就不动原瞄具项。
5. **专长 `talents` —— 明确不写**:
   - 存档里 `talent` 是 32hex **实例 GUID**(如 `8e8350b0552e9648cafcf008ddd8533b`),不是 EBX `RootInstanceGuid`(去连字符、或 `rev422` 后都在 `ebx_index.tsv` 查不到,与 `specTree.unlockGuid` 也对不上)。
   - 跟 2.1 一样只读数量。强行写会写坏专长,**跳过**。
6. **兵种写入键(`loadouts` 的键)—— 只能确定 32 份中的 13 份**:
   - 优先用 `loadouts.json` 里**已存在条目的键**(键已在,100% 不会认错人);其次用下表已知编号:
     | BFL kitKey | 编号 hex |
     |---|---|
     | `AlliedMedic_Base` | `1358` |
     | `AlliedMedic_Base_US` | `2027` |
     | `AxisMedic_Base` | `10d3` |
     | `AlliedAssault_Base` | `f1b` |
     | `AlliedAssault_Base_US` | `22dc` |
     | `AlliedRecon_Base_US` | `c40` |
     | `AlliedSupport_Base` | `3fc` |
     | `AlliedSupport_Base_US` | `1678` |
     | `AxisAssault_Base` | `35` |
     | `AxisMedic_Base_JPN` | `21ba` |
     | `AxisRecon_Base_JPN` | `1823` |
     | `AxisSupport_Base` | `2280` |
     | `AxisSupport_Base_JPN` | `2225` |
   - 其余 19 份(`*_CombatRole2*` 全部、`AlliedRecon_Base`、`AxisAssault_Base_JPN`、`AxisRecon_Base` 等)**键编号未知 → 第一刀直接跳过并给玩家一句人话提示**(如"该兵种配装需先在游戏里保存过一次才能写回")。
   - 注意 `1358` 那条存档里**没有 `kit` 字段**,所以按编号键(`NumKey(0x1358) = 58130000000000005913000000000000`)找条目比按 `kit` 字段找更可靠。
7. **载具涂装写回 —— 第一刀不做**:
   - 35 辆车只知 3 个编号(`puma`=`0x2287`、`greyhound`=`0xf88`、`valentineaa`=`0x11b0`)。
   - 涂装编号在 `numbers` 里不全:`puma` 9 个皮肤 token 只能匹配到 4 个(`numbers` 中 `class == 'paint_variation'` 的运行时名是 `Puma_Paint_QuadColour` 这种 `<车内部名>_Paint_<Token>` 格式;`default`/`olivedrab` 等找不到)。且车内部名与 BFL id 不一致(如 BFL `wirbelwind` ↔ 运行时 `FlakpanzerIV`,`sturmgeschutziv` ↔ `StugIV`)。
   - 装饰倒是全的:`dressingTokens` 126 个非默认 token 100% 有编号;68 个 `*_default_*` / `*_none` 无编号(表示不选/默认)。留待后续做。
8. **角色 `character`**:
   - 存档里 `character` = 角色编号 key32,`characterName` = 资产路径。
   - `assets` 里有 68 条 `characters/` 开头的路径可反查编号(如 `characters/cd/elite/cd_ww2_ger_elite_05` → `262e`)。BFL 角色的 `Name` 是资产路径,可同样反查。**建议第一刀先不改角色,聚焦主武器/皮肤验证**,或作为可选附加。

---

## 6. "为什么有 32 份、19 份写不了"——用户已经问过,别再说错

- 游戏兵种**只有 4 个**(突击、医疗、支援、侦察)。BFL 档案页顶部写的也是"4 个兵种"。
- "32"是**配装条目数**:游戏把每个兵种按 **阵营(Allied/Axis)× 国家后缀(无 / `_US` 或 `_JPN`)× 战斗角色(`Base` / `Base_CombatRole2`)** 拆成 **8 份**独立配装,4 × 8 = 32 份。每份在游戏里是独立的物品编号。
  - 例:医疗兵 8 份 = 盟军基础(`1358`)、美军基础(`2027`)、轴心基础(`10d3`)、日军基础(`21ba`),以及对应的 4 份 `CombatRole2` 版本。
- 所以"13/32 能写"是指 32 份配装条目里 13 份编号已知;摊到 4 个兵种:
  - 医疗 4 份能写、支援 4 份能写、突击 3 份能写、侦察 2 份能写。
- **补齐另外 19 份编号的两条可行路径**(等第一刀链路验证通过后做):
  - **A. 学习补齐(零风险、不用写代码挖内存)**:让玩家在游戏里切到那份兵种配装,改一下保存,Tonga 会把该兵种的编号和 `kit` 路径写进 `loadouts.json`;2.1 已有的 `ResolveKitKey` 会自动 `Learn` 到 `game_loadout_map.json`。写回代码查键时把 `Learned["kits"]` 和 `loadouts.json` 里 `kit` 末段也纳入,即可自动支持。
  - **B. 再扫一次游戏内存(一次补齐全部 32 份)**:让玩家按老流程开游戏进**离线主菜单**(用 BFL 启动 → 开一局 → 退出回主菜单,保持进程;用户明确指出直接停在主菜单还是在线模式,必须开局再退)。然后用只读内存扫描(参考 `_work\scan_back.py` / `hits_back.json` 的 `[GUID][数字编号对]` 负偏移结构,`SHIFTS = (-16, -24, -32, -40)`),专门用这 19 个 kit 资产的 `RootInstanceGuid` 去匹配编号对。之前 `assets` 只覆盖 16 条 `gameplay/kits` 路径,说明这批资产没在前次扫描偏移下命中,这次定向搜它们的 GUID 上下文。

---

## 7. 建议的第一刀方案(新对话可直接拿给用户确认后开工)

### 7.1 范围(建议)
- **写回内容**:仅主武器(`slots` 中 `slot==0` 的 `item`/`itemName`)+ 该主武器对应的 `weapons` 条目里的皮肤部件与瞄具。不动其它武器槽、装备、近战、角色、专长、载具。
- **写入兵种**:只写编号已知的 13 份(优先 `AlliedMedic_Base`,编号 `1358`,存档已有键 `58130000000000005913000000000000`)。其余跳过并在保存结果里给玩家一句中文提示。
- **安全规则**:
  1. **游戏运行中拒绝写**(`Process.GetProcessesByName("bfv")` 检测到就提示"请先关闭游戏再保存到游戏存档",或者只写 `preset.txt` 而跳过 `loadouts.json` 并提示)。原因:游戏开着时写,游戏退出可能用内存旧值覆盖。
  2. 写前自动备份到 `%LOCALAPPDATA%\BFL\LoadoutBackups\loadouts-<时间戳>-before-save.json`(沿用 `LoadoutPresetService` 的备份习惯,保留最近 20 份)。
  3. 原子写:写 `.bfl.tmp` 再 `File.Move(tmp, path, true)`,UTF-8 无 BOM。
  4. **保留未知字段**:用 `JsonNode`(`System.Text.Json.Nodes`)加载并原地改,不要用匿名类重新序列化导致丢字段。原文件字段顺序/缩进变化可接受。
  5. 失败不阻断原 `preset.txt` 保存,只把错误信息显示给用户。

### 7.2 代码落点建议
- 新建 `src\BFL\Services\GameLoadoutWriter.cs`,与 2.1 的 `GameLoadoutService` 分开(或部分共用 `LoadoutsPath`)。
  - 懒加载三份 JSON(`loadout_map_final.json`、`loadout_sight_values.json`、`loadout_weapon_catalog.json`),建反向字典 `assetPathLower -> numHex`(`assets` 反查,注意一对多取第一个即可,必要时参考 `PRI` 优先级)。
  - 公共方法示例:
    ```csharp
    public static GameLoadoutWriteResult WritePrimaryLoadout(
        string kitKey, OfflineKitPreset preset, OfflineKitInfo kitInfo)
    ```
    返回结构里带 `bool Written`、`List<string> Applied`、`List<string> SkippedReasons`(中文人话,便于 UI 直接展示)。
  - 兵种键查找顺序:
    1) 读 `loadouts.json`,遍历 `loadouts` 属性:若属性值有 `kit` 字段且末段等于 `kitKey`,用该属性键;
    2) 若 `kitKey == "AlliedMedic_Base"` 且存在键 `NumKey(0x1358)` 的条目,用该键;
    3) 内置已知 13 项编号 → `NumKey(hex)`;
    4) `game_loadout_map.json` 已学习的 `kits` 键(键即编号 key32 形式,见现有 `Learn("kits", guid, last)` 存储格式,注意 `KnownKitGuids` 的键就是 key32)。
- **接入保存流程**:档案保存入口(调用 `LoadoutPresetService.SaveKit` 的地方,如档案 View 的保存按钮 handler;搜索 `SaveKit(` 定位)在写完 `preset.txt` 后调用它,并把 `SkippedReasons` 追加到保存提示里。**先只写 `loadouts.json` 的代码不要改 `SaveKit` 内部逻辑**,避免影响现有 `preset.txt` 保存。

### 7.3 编译发布与用户验收步骤(给用户的人话版,三步)
1. 先确认游戏已关闭。用户在 BFL 步兵档案找到 **盟军基础医疗兵(AlliedMedic_Base)**——它在 `preset.txt` 里**没有配置**,不会跟现有插件配装互相覆盖。
2. 在主武器里换一把好认的枪(例如从 ZK383 换成二式冲锋枪,或反过来;当前存档这条 `slots` 只有 slot 0 = ZK383 `0xfae`),或者保持枪不变、把皮肤换成另一套(如金皮 `engravedgold` → `factorynew` 之类目录里有的皮肤)→ 点保存。
3. 开游戏进对局(部署出生),看这个兵种手里的枪 / 皮肤是否变成 BFL 里选的那套。
   - 同时可查 `%LOCALAPPDATA%\Dispatch\TONGA\logs\` 最新日志里 `LocalLoadouts` 相关行(`re-equipped N of M saved slots`)。
   - 如果不生效,依次排查:① Tonga 是不是在主菜单就读了 `loadouts.json`(让用户先在主菜单看一眼连队武器模型再开局);② 是否与 `preset.txt` 冲突(这条兵种不在 preset.txt,基本排除);③ `weapons` 键是否与 `slots[0].item` 同步更新了(**改枪时必须保证 `weapons` 的皮肤挂在新的主武器编号键下,否则皮肤挂在旧枪上**)。
   - 出问题随时用第 3.2 节的备份覆盖回 `%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json`。

---

## 8. 已完成的功能提交记录(供参考)

- 步兵档案相关功能用户已验收"没问题"。
- `c3e1098` 载具档案精简:只留专长树与涂装区(删掉主副武器装备槽选择 UI,底层仍写完整 VP tokens),用户已验收。
- `eea8d04` 载具涂装/装饰原生图标:导出 138 张 `VehicleSkins` 贴图,`official_resolver.py` 的 `imageUrl` 回退规则,重建 `state_cache.json`(旧备份在 `_backup\state_cache_before_vehicons_1255.json`),用户已验收。
- `432c3bd` 2.1:档案页显示游戏内保存的配装/载具外观(`GameLoadoutService.cs`)。
- 启动流程:`091c769` 不再自动开房,停在主菜单等玩家开局。

---

## 9. 历史搁置项(不在本次 2.2 范围,用户没提不要主动做)

- 载具涂装/装饰写回 `loadouts.json`(编号缺口见第 5.7 节,可通过 `dressingTokens` + 补载具编号再做)。
- 其余 19 份兵种条目编号补齐(第 6 节方案 A/B)。
- 武器/兵种专精写回(专长实例 GUID 机制未破解;兵种专长中文名映射也未做)。
- 角色(`character`)写回(编号可反查,未做)。
- 更早搁置的:DISPATCH 全程隐藏、伤害热调与 `.fbmod` 编译、离线连队 runtime 自动修复方案 A 加固、BF1 相关。
