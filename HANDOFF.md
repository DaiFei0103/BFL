# BFL 交接文档（0.3）

> 适用版本：**0.3**（提交标签 `v0.3.0`，后续以 `git log -1` 与 `git describe --tags` 为准）。
> 本文件给下一位开发者或新对话使用：只记录持久有效的架构事实、已定规则、踩坑结论与验证方法。
> 专题细节：
> - `loadouts.json` 字段格式、槽位换算、步兵/载具专长规则与种子表：**[docs/loadouts-json.md](docs/loadouts-json.md)**
> - BF5 选阵营/换队的 Lua `SetTeam` 桥接协议与排障：**[docs/team-switch-bridge.md](docs/team-switch-bridge.md)**
> 历史文件 `HANDOFF_2.2.md` 的有效内容已合并进 `docs/loadouts-json.md` 并删除，不要再沿用旧文档中「专长无法写回 / preset.txt 唯一真相源」等过期结论。

---

## 1. 30 秒速览：现在做到哪了

- **项目**：.NET 9 WPF 启动器（A 左栏 / B 52px 顶栏 / C 内容区），主项目 `src/BFL/BFL.csproj`，解决方案 `BFL.sln`，GPL-3.0-or-later。
- **BF5 配装唯一真相源**：`%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json`（TONGA 1.0.3，`version: 3`）。
  - `preset.txt` 热注入已彻底废弃：BFL 只在打开草稿时只读 `preset.txt` 作初值，随后立即用 `loadouts.json` 回读覆盖，保存按钮**不写 `preset.txt`**；**严禁写 `sync_trigger.txt`**。旧版 `LoadoutPresetService` 已精简为纯只读（`Read` + `SerializePreset`），所有 `SaveKit`/`ClearKit`/`DeployVehicle` 等写入方法已删除。
  - `LoadoutPresetService` 现在仅剩的职责：`Read`（初值回退）、`SerializePreset`（草稿脏检查快照格式，勿随意改序列化格式，否则会把已加载草稿误判为脏）、`BackupDirectory`（供 `GameLoadoutWriter` 备份目录复用）。
- **已实机验收通过**：
  - 步兵主武器换枪、整枪/分部位涂装、瞄具/准星写回与回读；副武器 / 配备 1 / 配备 2 / 手雷 / 近战、士兵角色与精英英雄写回与回读（`853ea45` 等）。
  - 载具涂装 / 车体装饰 / 炮塔装饰写回 `vehicles[*].appearance` slot 0/1/2 并回读（`84166ea` 等）。
  - BF5 进入阵营：下拉框显示当前地图精确攻防阵营名称（30 张图），未进图即可预选，点「开局 / 换图」后由 Lua 桥接自动进指定队伍；对局中可一键换到另一方；不自动切图（`94f07ba`、`d0f3bba`）。
  - 专长真读写（`1e16687`）：步兵武器专长与载具专长均已接入档案页读档回显 + 保存写回。步兵百式「左→右→右→左」4/4 游戏内实机验证通过；步兵与载具界面保存后整体经用户实机验收「基本没问题」。
- **TONGA 已知机制（不要误判为 bug）**：离线服 TONGA 不保存人物/兵种/枪械/载具等级，重启服务器等级归 0；但离线版解锁了等级门槛，0 级也能选专长、所有皮肤（含镀金）可用。
- **0.3 整理动作**：删除废弃 RCON `SendSwitchTeamAsync`、旧 `preset.txt` 写入链、死对话框 `LoadoutBackupDialog.cs`、未使用的私有方法与字段、步兵页假同步勾选框（原「同步双角色/全部兵种」在切到 `loadouts.json` 后只删内存草稿、从不写其它兵种，已移除以免误导）；6 张配装对照种子表转为内嵌资源，缺失时自动释放到 `OfflineCompany/`（详见 README「新克隆仓库为什么不会缺文件」）。

---

## 2. 项目边界与用户定死的规则

1. **BFL 定位**：通用战地离线启动与配装中间层；不替代 BF1BOT / TONGA / 游戏本体，不做热注入底座，不解析编译 `.fbmod`，不在仓库内分发第三方 DLL、底座或修改器载荷（「下载」页暂停业务）。
2. **Clean-room 与 GitHub 分发**：仓库只放自研源码、脚本、文档和纯文本元数据种子表；官方图标/模型渲染/游戏数据库一律在用户本机从正版 BF5 提取到 gitignored 的 `OfflineCompany/`。提交前跑 `git status --ignored` 确认没有把 `OfflineCompany/`、`BFL.exe`、`Logs/` 误加进 git。
3. **技术栈**：.NET 9 WPF、`Microsoft.Data.Sqlite`（仅 BF1 只读档案）、`UseWindowsForms`（仅目录选择对话框，`csproj` 已移除 `System.Windows.Forms`/`System.Drawing` 全局 Using）。版本号统一在 `src/BFL/BFL.csproj` 的 `<Version>`。
4. **档案五分区**：`玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩`，按「版本选择」分流，BF1/BF4/BF5 不串数据；BF4 仅占位。
5. **协作方式（务必遵守）**：
   - 一次只做用户拍板的一块功能，做完发布成 `G:\BFL_Beta\BFL.exe` 交给用户实机验收，再推进下一块。
   - 汇报用人话、少堆术语，给出**能在游戏内验证的步骤**；不要拆碎成技术流水账。
   - 不猜格式、不瞎编 GUID 或编号；写回前必须先备份真 `loadouts.json`，自验只在临时副本上做（用 `loadoutsPathOverride`），绝不拿真存档试错。
   - 写 `loadouts.json` 铁律：游戏（`bfv.exe`）运行中拒写、写前备份（`%LOCALAPPDATA%\BFL\LoadoutBackups`，保留 20 份）、`JsonNode` 原地改目标字段保留未知字段、临时文件原子替换。
6. **UI 定稿风格**：简洁不堆说明，说明挂 ToolTip；各分区顶部/底部主保存按钮明确；衣物换装区块已按用户要求移除（模型里的 `Outfits` 仅为兼容旧 `preset.txt` 解析保留，不写回）。

---

## 3. 构建、发布与运行环境

- 发布产物为单文件框架依赖版（约 19 MB，因内嵌 6 张对照种子表）。
- 仓库根目录现在带 `BFL.sln`，可直接 `dotnet build BFL.sln -c Release` 或用 Visual Studio 2022 打开。
- 日常用户运行的是**仓库根目录的 `BFL.exe`**（不是 `dotnet run`）。发布前确认 `bfv.exe` 未运行，并先结束旧 `BFL.exe`：

```bash
cd /g/BFL_Beta
tasklist //FI "IMAGENAME eq bfv.exe"
taskkill //IM BFL.exe //F 2>/dev/null
PUBDIR=$(mktemp -d)
dotnet publish src/BFL/BFL.csproj -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o "$PUBDIR" --nologo -v q
cp "$PUBDIR/BFL.exe" /g/BFL_Beta/BFL.exe
rm -rf "$PUBDIR"
# 后台启动验收
(cd /g/BFL_Beta && ./BFL.exe >/dev/null 2>&1 &)
```

- **路径探测逻辑（跨机器通用，不依赖某台电脑固定盘符）**：
  - `OfflineCompanyPaths.RootDir`：从 `AppContext.BaseDirectory` 向上最多 8 级找含 `.git` / `BFL.sln` / `src/BFL` 的目录作为安装根（开发态即仓库根），否则用 `AppContext.BaseDirectory` 自身；`RootDir = <安装根>\OfflineCompany`。
  - `LaunchService.LogDir`：优先 `<BFL根>\Logs`，非仓库目录退回 `%LOCALAPPDATA%\BFL\Logs`。
  - `OfflineCompanyPaths.ResolveGameDir`：按 profile 配置 → 扫描候选 → Steam 库目录 → 注册表顺序自动找含 `bfv.exe` 的 BF5 目录。换队桥接写的是 `<游戏目录>\plugins\Tonga-Loadout\data\bfl_team_pref.txt`，跟仓库位置无关。
  - 本机开发参考：BF5 游戏目录 `D:\Steam\steamapps\common\Battlefield V`，Frosty SDK `G:\zhandiwuBOT\FrostyModManager`，TONGA 离线底座由 Dispatch 安装（`%LOCALAPPDATA%\Dispatch\TONGA\`）。其它开发者机器由自动探测处理，不要把这些盘符硬编码进代码。

---

## 4. 模块地图（当前源码索引）

- **骨架 / 主题 / 启动**：`App.xaml(.cs)`、`ThemeService.cs`（原地改 `SolidColorBrush.Color`）、`MainWindow.xaml(.cs)`（A/B/C 布局、版本分流、BF5 运行态 2s 轮询）、`Services/VersionScanner.cs`、`LaunchService.cs`、`Bf5DirectLaunchService.cs`、`ProfileStore.cs`。
- **BF5 会话与控制**：`Bf5Session.cs`（唯一控制长连接、开局 `SendServerAsync`、回合重载按轮换切图、BF5 规则下发 `ApplyRulesAsync`；**已删除**无效的 `SendSwitchTeamAsync`）、`DispatchRconClient.cs`（保留 11790 协议收发与 `switchteam` 广播解析）。
- **BF5 换队**：`Bf5TeamService.cs`（地图攻防表、写/删 `bfl_team_pref.txt`、单次 `bfl_team_once.txt`、后台监控确认、诊断日志）、`Resources/OfflineCompany/Tonga-Loadout/Server/init.lua`（`tickBflTeamControl` 每 0.4s 轮询并调 `pl:SetTeam`）。
- **BF5 配装读写**：
  - 只读回读：`GameLoadoutService.cs`（`GetKitOverlay`、`GetVehicleOverlay`；`Learn` 会把学到的条目 key 记入 `%LOCALAPPDATA%\BFL\game_loadout_map.json`）。
  - 写回：`GameLoadoutWriter.cs`（`WriteKitLoadout(..., clearedSlotKeys)` 与 `WriteVehicleAppearance(..., specSelection)`，支持 `loadoutsPathOverride`）。
  - 索引与表：`LoadoutHexIndex.cs`（v3 路径↔GUID 与兵种 customization 匹配、v2 NumKey 兼容）、`LoadoutTableResources.cs`（内嵌种子表按需释放，绝不覆盖已有文件）、`TalentGuidService.cs`（`vehicle_talent_guids.json` 内嵌 `byToken` 表与 `GuidToLeHex`）。
  - 目录状态与资产：`OfflineCompanyStateService.cs`（`state_cache.json` 内存缓存 + 本地引擎刷新 + lastgood 降级）、`OfflineCompanySetupService.cs`（首次下载 Frosty/Python、跑内置 PS/Python 提取脚本、释放内置脚本与对照表种子）、`OfflineCompanyPaths.cs`（`RootDir`、`ResolveGameDir`、`ResolveFrostyDir`、`InstallBundledPlugin`）。
  - 外观记忆：`WeaponAppearanceService.cs`（皮肤/瞄具按枪全局通用）、`WeaponSightCatalogService.cs`（基于 `weapon_sight_catalog.json` 的瞄具选项与准星缩略图）。
- **视图**：`Views/ArchiveInfantryView.xaml.cs`（步兵）、`ArchiveVehicleView.xaml.cs`（载具，含 `CheckExternalChange` 外部存档变更监听）、`ArchivePlayerInfoView` / `ArchiveWeaponMasteryView` / `ArchiveHonoursView`（玩家信息、武器六维预览、功勋派生统计）。
- **BF1 只读档案**：`Bf1ArchiveService` + `Bf1ArchiveView`（`bf1stats_v2.bin` SQLite `mode=ro`；`native_stats.bits` 按 IEEE754 float32 解读，成就判定 `float > 0.5f`，账户按 Identity 或 Name 匹配）。

---

## 5. 踩坑速查表

| 现象 | 根因 / 解法 |
|---|---|
| 游戏退出后 `loadouts.json` 改动被还原 | TONGA 退出时用内存覆盖存档。写前必须检查 `bfv.exe` 运行中并拒写，提示先关游戏。 |
| RCON `switchteam` 发了完全没反应 | TONGA 只入队等内部事件，该事件不触发。已改用 Lua 插件 `ServerPlayer:SetTeam` 文件桥接（见 `docs/team-switch-bridge.md`），不要再恢复 RCON 换队。 |
| 同一张图第二次开局才换边 | 那是游戏原生换边特性，不是 BFL 生效。确认 `bfl_team_pref.txt` 内容与 TONGA 日志里**新发生**的 `assigned to team #N`。 |
| 配装保存后专长没变化 | 检查写入的是否是玩家当前兵种变体的条目（如 `axismedic_base_jpn` vs 通用 `axismedic_base`），以及武器是否真装备在身上；TONGA 日志 `re-equipped ... talents (N of M live)` 中 `live` 才是真正装到参与重装备对象上的数量。 |
| 把 BFL 槽号直接写进 TONGA `slot` | 两套编号不同：BFL key 是 `CustomizationSlotType`（0/1/2/3/5/6/7），TONGA `slot` 是 `UISoldierWeaponSlot`（0..5）。必须走 `GameLoadoutWriter.BflSlotToTongaSlot` 换算。 |
| `loadouts.json` 写坏或丢字段 | 禁止重建整棵 JSON；用 `JsonNode` 原地改目标属性，保留 `version`、`flagA/flagB`、未知字段与未编辑条目。 |
| 发布包变成 ~174MB | 误加 `--self-contained true`。必须用第 3 节框架依赖单文件命令。 |
| 换肤不生效 / XAML 事件重复触发 | `ThemeService` 原地改颜色、`DynamicResource`；视图事件绑定加 `_initialized` 守卫。 |
| PowerShell 从 Git Bash 直接调用被沙箱拦截 | 自动化脚本里可用 `cmd //c powershell -NoProfile -ExecutionPolicy Bypass -File ...`；BFL 运行时内是直接用 `ProcessStartInfo("powershell.exe")` 不受此限。 |
| Frosty `TypeLibrary.Initialize` 在 .NET 9 报 `DefineDynamicAssembly` 找不到 | Frosty SDK 依赖 .NET Framework（Windows PowerShell 5.1）。离线探针用 `powershell.exe` 内联 C#（参照 `scripts/extract_ebx_names.ps1`），不要用 .NET 9 控制台直连 Frosty。 |

---

## 6. 后续可选候选（未开工，须用户拍板后单块推进）

1. 衣物/套装外观是否以某种官方资产方式写回（当前界面已移除，未研究格式前不承诺）。
2. BF1 AI 参数精调（BF1 独占 ini/preset 参考）与 BF1 配装方案库（`config.txt` + `class_equipment.json`）。
3. 组件安装状态展示页（只展示本地组件状态，不分发第三方二进制）。
4. 持续收集多车种 / 多兵种变体的专长实机反馈（当前规则已对齐灰狗真实存档 6/6 与全量 514 个车辆专长节点映射）。
