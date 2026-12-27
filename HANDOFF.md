# BFL 任务交接文件（给下一段对话）

> 更新时间：2026-12-28（GMT+8），基线提交 `f3195b1`（后续以 `git log -1` 为准）。
> BF5 配装写回（写 `loadouts.json`）的格式、槽位映射与读写细节请同步阅读同目录 **`HANDOFF_2.2.md`**。
> 新对话请先完整读完本文件再动手；本文件只放有持久价值的结论与状态，不替代源码。

---

## 0. 30 秒速览：现在在哪

- 项目：`G:\BFL_Beta`，clean-room 重写的 .NET 9 WPF 启动器，GPL-3.0-or-later，沿用 A/B/C 三栏排版。
- **BF5 离线配装链路已切到 TONGA LocalLoadouts 存档**：`%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json` 是游戏内配装的**唯一真相源**。
  - `preset.txt` 热注入已由插件端（`Tonga-Loadout/Server/init.lua`）与 BFL 双侧停用；BFL 只在 `LoadDraft()` 里读 `preset.txt` 作为草稿初值，随后用 `loadouts.json` 回读覆盖，保存按钮**不再写 `preset.txt`**。
  - 严禁写 `sync_trigger.txt`。
- **已完成并验收**：
  - TONGA 1.0.3 双格式适配（`9fbe27f`、`f3195b1`）：`version >= 3` 写 GUID hex（`bytes_le` 32 位小写 hex），旧版 `version:2` 写 `NumKey` hex，保留原 `version`、未知字段与 `talents`。
  - 步兵主武器（换枪、整枪涂装、分部位涂装、瞄具/准星）写回 `loadouts.json` 并回读显示。
  - 载具涂装 / 车体装饰 / 炮塔装饰写回 `vehicles[*].appearance`（slot 0/1/2）并回读（`84166ea`）。
  - 枪械皮肤与瞄具**按枪全局通用**（BFL 内改过一把枪，任意阵营/兵种选同一把枪都沿用该外观）；切阵营/兵种保留当前类别索引，不跳回突击兵；未保存改动在本次 BFL 运行期内切页保留（`SessionDrafts`）。
  - 专长默认折叠且只读参考、目录与页面缓存去卡顿（`d8bc4b0`）；瞄具卡片改为「左图标、中准星名称、右黑白缩略图」。
- **TONGA 底座**：已升级至 **1.0.3**（Dispatch 安装，`Tonga.dll` 位于 `%LOCALAPPDATA%\Dispatch\TONGA\Tonga.dll`）。
- **本批进行中的工作（见 `HANDOFF_2.2.md`）**：副武器 / 配备 1 / 配备 2 / 手雷 / 近战 + 士兵角色 / 精英英雄写入 `loadouts.json`；步兵页移除「衣物换装」区块。
- **明确不做 / 暂不生效**：
  - 枪械 4 层专长与载具专长写回（`talents` 多数 hex 不是静态 EBX GUID，无法与本地专长对应，已实测 30/43 全库扫描 0 命中；界面保持默认折叠、提示只读）。
  - 衣物换装写回（界面区块已按用户要求移除；模型里的 `Outfits` 字段仅为兼容旧草稿保留）。
  - v2 格式下未知名编号的配装补齐：查不到编号时跳过并在结果中说明，绝不瞎编。
- 工作区常有 `hh.txt` 等未跟踪临时文件，与代码无关；`OfflineCompany/` 已被 `.gitignore` 忽略（不入 git）。

---

## 1. 项目边界与用户已定死的规则（不可擅自突破）

1. **BFL 定位**：通用战地离线启动中间层；不替代 BF1BOT / Tonga / 游戏本体，不做热注入底座，不做 `.fbmod` 解析与 Frosty 编译，不下载分发第三方组件（「下载」页暂停）。
2. **Clean-room**：`G:\BFL_Beta` 只有自研源码与文档，不含游戏本体、bot 底座、第三方 DLL/语言包/修改器载荷。`OfflineCompany/` 下的对照表与目录数据运行时只读/按格式读写，不进 git。
3. **技术栈**：.NET 9 WPF、`Microsoft.Data.Sqlite`（仅 BF1 只读档案）、`UseWindowsForms`（仅目录选择对话框，已移除 `System.Windows.Forms` / `System.Drawing` 全局 Using 防冲突）。版本号统一在 `src/BFL/BFL.csproj`。
4. **BF4**：仅占位展示，不做业务。
5. **用户档案按「版本选择」分流**，BF1/BF4/BF5 绝不串用；用户信息固定五分区：**玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩**。
6. **协作方式（用户多次强调，务必遵守）**：
   - 一次只做用户拍板的一小块功能，做完发布成可运行的 `BFL.exe` 交给用户验收，再推进下一块。
   - 汇报用人话、少堆术语，给出**能在游戏内验证的步骤**；不要把纯技术碎片拆成汇报。
   - 不猜格式、不瞎编编号；不确定的先查证。做写回功能前必须先备份真 `loadouts.json`，自验在临时副本上做，不能拿用户真存档试。
   - 改 `loadouts.json` 必须遵守：游戏运行中拒写、写前备份（`%LOCALAPPDATA%\BFL\LoadoutBackups`，保留 20 份）、`JsonNode` 原地修改保留未知字段与 flags、原子替换。
7. **UI 风格（定稿规则）**：
   - 简洁、不堆说明文字；说明挂 ToolTip；五个分区顶部各一个「保存」按钮；圆形回顶按钮 `ToTopButton`（42×42）。
   - 枪械皮肤/瞄具按枪全局通用；步兵右侧只保留「士兵角色 · 精英英雄」（衣物区块已移除）。
   - 载具上四列卡片选择、下专长树（专长同样只读参考）；不虚构存档里不存在的勋章/任务。

---

## 2. 仓库、发布与运行环境

- 仓库：`G:\BFL_Beta`，主项目 `src\BFL\BFL.csproj`。
- **正确发布命令（重要：严禁 `--self-contained true`）**：
  ```bash
  cd /g/BFL_Beta
  dotnet build src/BFL/BFL.csproj -c Release --nologo
  taskkill //IM BFL.exe //F 2>/dev/null   # 覆盖根目录 BFL.exe 前必须先结束进程（确认游戏 bfv.exe 也未运行）
  PUBDIR=$(mktemp -d)
  dotnet publish src/BFL/BFL.csproj -c Release -r win-x64 --self-contained false \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PUBDIR" --nologo -v q
  cp "$PUBDIR/BFL.exe" /g/BFL_Beta/BFL.exe   # 正常产物约 4.28 MB；若得到 ~174 MB 说明参数错了
  rm -rf "$PUBDIR"
  ```
- 用户日常运行的是 `G:\BFL_Beta\BFL.exe`（不是 `dotnet run`）。交付验收要发布覆盖并重启它。
- `%LOCALAPPDATA%\BFL\`：`theme.json`、`profiles.json`、`game_loadout_map.json`（条目 key ↔ 兵种/载具学习缓存）、`LoadoutBackups\`、`SkinIcons\` 等。
- 离线连队运行目录：`G:\BFL_Beta\OfflineCompany\`（`OfflineCompanyPaths.RootDir`：开发态取仓库根 `OfflineCompany`，发布态取 `BFL.exe` 同级目录）。核心表：
  - `loadout_guid_index.txt`：`H\t<guidHex>\t<path>` 与 `P\t<path>\t<hex>` 行，供 v3 GUID 与路径互查（封装在 `LoadoutHexIndex.cs`）。
  - `loadout_map_final.json`：`assets`（路径小写→编号 hex）、`numbers`（编号 hex→name 等），供 v2 `NumKey` 与部件编号查询。
  - `loadout_sight_values.json`、`loadout_weapon_catalog.json`：瞄具 value 与皮肤部件展开。
  - `vehicle_appearance_catalog.json`：载具变体编号与外观项（含 `value3` GUID 字段）。
  - `state_cache.json`、`catalog_merged.json` 等：离线连队兵种/武器/角色目录缓存（工作台 API `http://127.0.0.1:18555` 可用时也会合并最新状态）。

---

## 3. 已完成模块地图（源码索引）

### 3.1 骨架 / 主题 / 启动（稳定，少动）
- `App.xaml(.cs)`、`ThemeService.cs`（原地改 `SolidColorBrush.Color`）、`MainWindow.xaml(.cs)`：A 左栏 / B 52px 顶栏 / C 内容区；B 只有「启动」时 A 为一级页签，其余时 A 切二级标签。
- 启动与底座：`Services/VersionScanner.cs`（`ScanBaseLaunchersForFamily` 排除 Frosty 误候选、补扫同版本底座目录）、`Services/LaunchService.cs`、`Models/GameProfile.cs`、`Services/ProfileStore.cs`。
- BF5 离线真实启动器在 `G:\zhandiwuBOT\Tonga\TongaLauncher.exe`（自动探测常先命中含指纹但无 exe 的 `plugins` 目录，已做补扫）。
- BF5 游戏运行状态判断口径：按进程 `bfv` 与窗口/启动器实际状态判断（此前修过「游戏已关还显示游戏中 / 已开显示未启动」的问题）。

### 3.2 BF5 步兵与载具配装（核心活跃区）
- 读取/状态：`Models/OfflineCompanyState.cs`、`Services/OfflineCompanyStateService.cs`（`state_cache.json` + 工作台 API 合并、皮肤图标、瞄具目录、缓存加速）。
- `Services/GameLoadoutService.cs`（**只读**回读 `loadouts.json`）：
  - `GetKitOverlay(kitKey, kit, state, loadoutsPathOverride)`：回读 `slots`（优先匹配 `kit.Weapons[slotNum]`，匹配不到则按物品路径遍历所有 BFL 槽位列表定位，因此存档近战 `slot:5` 会自动归到 BFL `"7"`）、主武器瞄具/皮肤/分部位、角色（`characterName` 或 `PathsForHex(character)` 匹配 `kit.Characters`）。
  - `GetVehicleOverlay`：载具外观 slot 0/1/2 回读为 token。
- `Services/GameLoadoutWriter.cs`（**写** `loadouts.json`，支持 `loadoutsPathOverride` 供副本自验）：
  - `WritePrimaryLoadout`（主武器/皮肤/瞄具，本批扩展为非主武器与角色写回）与 `WriteVehicleAppearance`（载具涂装/车体/炮塔装饰）。
  - 辅助：`LoadoutHexIndex.cs`（`GuidHexForPath` / `PathsForHex` / `KitGuidHexFor` / `KitKeyMatches` / `CustomizationGuidHexFor` / `SlotNameFor`）。
- `Services/WeaponAppearanceService.cs`：按枪资产路径全局记忆皮肤/分部位/瞄具，切枪自动套用。
- `Services/WeaponSightCatalogService.cs`：瞄具与涂装瞄具合并选项、`WeaponSocket_Optics` 真实瞄具列表匹配。
- 视图：
  - `Views/ArchiveInfantryView.xaml.cs`：阵营/兵种/战斗角色平行筛选、主武器下拉、专长（默认折叠只读）、瞄具卡、整枪/分部位涂装、副武器·近战·配备·手雷下拉、右侧士兵角色·精英英雄。
  - `Views/ArchiveVehicleView.xaml.cs`：载具皮肤/车体/炮塔装饰与保存写回。

### 3.3 BF1 档案（已完成只读）
- 真实数据源：`D:\Steam\steamapps\common\Battlefield 1\BF1BOT_Alpha_Solo\bf1stats_v2.bin`（14MB SQLite，只读打开）。
- `Bf1ArchiveService` / `Bf1ArchiveView`：`native_stats.bits` 按 IEEE754 float32 解读；`settings.battlepacks:<identity>` 按账户精确隔离；`bits` 成就判定用 `float > 0.5f`；账户匹配按 Identity **或** Name 双重匹配；卡片点击统一走 `RenderCurrent(snap)` 防整页重复追加。

---

## 4. 已踩过的坑与解法

| 现象 | 根因 / 解法 |
|---|---|
| 游戏退出后 `loadouts.json` 改动被还原 | TONGA 退出时用内存覆盖存档。写前必须检查 `bfv.exe` 运行中并拒写，提示先关游戏。 |
| BFL 写入后部署界面没皮/准星不对 | 槽位/皮肤键不匹配或部件未写全。瞄具用真实 `WeaponSocket_Optics` 列表与 `sight` value；皮肤按 `slotName` 写入并保留原有部位。 |
| 把 BFL 槽号直接写进 TONGA `slot` | 两套编号不同：TONGA `slot` 是 `UISoldierWeaponSlot`（0..5：主/副/配1/配2/雷/近战），BFL key 是 `CustomizationSlotType` 下标（0,1,2,3,5,6,7）。必须按映射表换算（见 `HANDOFF_2.2.md`）。 |
| `loadouts.json` 写坏或丢字段 | 禁止重建整棵 JSON；用 `JsonNode` 原地改目标属性，保留 `version`、`talents`、`flagA/flagB`、未知字段。 |
| 发布包变成 ~174MB | 误加 `--self-contained true`。必须用第 2 节的框架依赖单文件命令（约 4.28MB）。 |
| 换肤不生效 / 启动 XAML 崩溃 | `ThemeService` 原地改颜色、`DynamicResource`；事件绑定需 `_initialized` 守卫。 |
| 专长无法写回游戏 | `talents` 多数 hex 非静态 EBX 解锁 GUID，已用 Frosty 全库扫描证实；不要硬写本地 `SpecTree` 的 GUID。 |
| PowerShell 从 Bash 调用被沙箱拦截 | 避免在 Bash 里调 `powershell.exe`；反射/解析任务用临时 C# `dotnet run` 或 Python 完成。 |

---

## 5. 常用命令与后续候选

```bash
# 检查进程与仓库
tasklist //FI "IMAGENAME eq BFL.exe"
tasklist //FI "IMAGENAME eq bfv.exe"
git -C "G:/BFL_Beta" status --short && git -C "G:/BFL_Beta" log --oneline -5
sha256sum "C:/Users/DaiFei/AppData/Local/Dispatch/TONGA/loadouts.json"
```

后续候选（均未开工，须用户拍板后单块推进）：
1. BF1 AI 参数精调（参考 `BF1BOT-AI-Patch-v0.8.1` 的 ini/preset，BF1 独占）。
2. BF1 配装方案库（`BF1BOT_Alpha_Solo\config.txt` + `class_equipment.json`）。
3. 「下载」页与组件安装状态展示（只展示状态，不分发第三方组件）。
