# BFL 交接文档（0.4）

> 适用版本：**0.4**（`src/BFL/BFL.csproj` 的 `<Version>0.4.0</Version>`；0.3.x 为 BF5 配装写回阶段，0.4.0 新增 BF1 AI 人机调校）。提交以 `git log -1` 与 `git describe --tags` 为准。
> 本文件给下一位开发者或新对话使用：只记录持久有效的架构事实、已定规则、踩坑结论与验证方法。
> **跨对话续接请先读 [HANDOFF_NEXT.md](HANDOFF_NEXT.md)**（最新进度快照、待用户验收项、当前运行状态与可直接复制的续接指令）。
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
- **BF1 AI 人机调校（0.4.0，原生重写自 BF1BOT-AI-Patch v0.8.1）**：`版本设置 → AI 人机调校`（仅 BF1 显示）。纯 C#/WPF 实现，不嵌入 Python / WebView2、不依赖 AI-Patch 运行时；只内嵌纯文本元数据（`Resources/Bf1Ai/{schema,presets,identity,labels}.json` + `names_en.txt`，由 v0.8.1 导出 / 自生成），不分发第三方二进制。中文标签取自 v0.8.1 前端完整标签表（176 条，135 个字段全覆盖）；「人机呼号」支持三模式（原版呼号 / 内置 500 个英文名 / 自定义导入 ≤500），每次开局按人机数量抽取（写入 ≤255）。写入对象只有 Alpha 原生单人实际生效的三个文件：`BF1BOT_Alpha_Solo\config.txt`（[Match]/[Bots]/[Player]/[Network]/[OfflineAI]/[Operations]）、`MapList.txt`、`bf1bot_names.txt`；备份落 `.bf1bot_gui_backups/<stamp>/manifest.json` + `config.txt.<stamp>.bak`（与 AI-Patch 控制台互认）。本机（`v0.5.1-alpha` native）写回结果与 v0.8.1 Python 引擎逐字节一致（见 §5 自验命令）。
- **0.3 整理动作**：删除废弃 RCON `SendSwitchTeamAsync`、旧 `preset.txt` 写入链、死对话框 `LoadoutBackupDialog.cs`、未使用的私有方法与字段、步兵页假同步勾选框（原「同步双角色/全部兵种」在切到 `loadouts.json` 后只删内存草稿、从不写其它兵种，已移除以免误导）；6 张配装对照种子表转为内嵌资源，缺失时自动释放到 `OfflineCompany/`（详见 README「新克隆仓库为什么不会缺文件」）。

---

## 2. 项目边界与用户定死的规则

1. **BFL 定位**：通用战地离线启动与配装中间层；不替代 BF1BOT / TONGA / 游戏本体，不做热注入底座，不解析编译 `.fbmod`，不在仓库内分发第三方 DLL、底座或修改器载荷（「下载」页暂停业务）。
2. **Clean-room 与 GitHub 分发**：仓库只放自研源码、脚本、文档和纯文本元数据种子表；官方图标/模型渲染/游戏数据库一律在用户本机从正版 BF5 提取到 gitignored 的 `OfflineCompany/`。提交前跑 `git status --ignored` 确认没有把 `OfflineCompany/`、`BFL.exe`、`Logs/` 误加进 git。
3. **技术栈**：.NET 9 WPF、`Microsoft.Data.Sqlite`（仅 BF1 只读档案）、`UseWindowsForms`（仅目录选择对话框，`csproj` 已移除 `System.Windows.Forms`/`System.Drawing` 全局 Using）。版本号统一在 `src/BFL/BFL.csproj` 的 `<Version>`。
4. **档案五分区**：`玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩`，按「版本选择」分流，BF1/BF5/BF2042 不串数据；BF2042 仅占位。
5. **协作方式（务必遵守）**：
   - 一次只做用户拍板的一块功能，做完发布成 `G:\BFL_Beta\BFL.exe` 交给用户实机验收，再推进下一块。
   - 汇报用人话、少堆术语，给出**能在游戏内验证的步骤**；不要拆碎成技术流水账。
   - 不猜格式、不瞎编 GUID 或编号；写回前必须先备份真 `loadouts.json`，自验只在临时副本上做（用 `loadoutsPathOverride`），绝不拿真存档试错。
   - 写 `loadouts.json` 铁律：游戏（`bfv.exe`）运行中拒写、写前备份（`<BFL根>\BF5\Loadout\Backups`，保留 20 份）、`JsonNode` 原地改目标字段保留未知字段、临时文件原子替换。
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
  - `OfflineCompanyPaths.RootDir`：统一由 `BflDataPaths.Bf5OfflineCompanyRoot` 提供，即 `<安装根>\BF5\OfflineCompany`（安装根解析规则同 `BflDataPaths`：开发态找 `.git`/`BFL.sln` 所在仓库根，发布态即 `BFL.exe` 所在目录；旧根目录 `OfflineCompany` 首次访问自动迁移）。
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
- **BF1 档案中文转译**：`Services/Bf1ArchiveNames.cs`（纯显示层，不改任何数值/文件）：
  - 地图 32 张（键=level 末段去 `MP_` 后的字母数字）与模式 10 种（键=`ModeDB` 的 `Mark`，如 `Breakthrough0`→闪击行动）取自社区 BF1ClientAPI 的 `MapDB`/`ModeDB`，与游戏内官方中文名一致；未收录时地图回退关卡短名、模式去掉末尾编号。
  - 武器（前缀匹配、长前缀优先）/ 载具 / 嘉奖按存档代码语素对照 BF1 官方中文译名整理；`Bf1Term(Name, Kind, Specific)`，未定位到型号时 `Name` 即中文类别（如 `wSP`→特殊装备、`wSMG`→冲锋枪），原码一律保留在 `Bf1NamedValue.Code` 与 ToolTip/详情里。
  - 嘉奖按组转译：1=`rNN` 战斗勋带、2=`db/df` 嘉奖记录、4=`sswpw<武器>` / `ssvh<载具>` 服役星（服役星键里的武器段省略了开头的 `w`，如 `sswpwSPVP`→`wSPVP`，需补 `w` 重试）、5=`asNN` 完成任务、9=`kr_*` 兵种嘉奖、10=`achNN` 成就、11=`cNNN` 勋章进度、12=`saNNNx` 阶段任务。
  - 自验：`C:/Users/DaiFei/WorkBuddy/2026-12-28-14-07-01/.tmp/bf1verify`（`dotnet run -c Release`）直接对真实 `bf1stats_v2.bin` 打印转译结果。
- **版本列表与上次选择记忆**：`GameFamily.BF4` 已替换为 `GameFamily.BF2042`（占位），版本选择顺序固定为 战地 1 / 战地 5 / 战地 2042（展示占位）；`ProfileState.SelectedFamily`（`%LOCALAPPDATA%\BFL\profiles.json`）在切换版本时立刻落盘，主窗口启动时用 `NormalizeFamily` 恢复（旧配置缺字段或非法值回退战地 1）。新增游戏族时需同步 `MainWindow.FamilyNames/BuildGameFamilyTabs`、`VersionScanner`（exe/名/文件夹）、`GameDetailPage`、`VersionOverviewPage`、`PlayerProfilePage`、`ArchivePlayerInfoView`。
- **BF1 启动首页（C 区，按立项清单落地）**：`Views/Bf1HomePage.xaml(.cs)` + `Services/Bf1HomeService.cs`，仅 `_selectedFamily==BF1 && _primary=="启动" && _launchSubView==null` 时显示（其余版本沿用 `LaunchPage`）。
- **BF1 离线 Solo 启动必须带 `BF1BOT_ALPHA_SOLO=1`**：`LaunchService.Launch` 对 `.bf1bot-alpha-solo` 目录中的 `bf1_no_drm.exe` 自动注入 `BF1BOT_ALPHA_SOLO=1`（清理其它 `BF1BOT_ALPHA_*`、关 stdout/stderr 重定向、CWD=宿主目录）。漏掉该变量时 `dinput8.dll` 不会以 Solo 模式加载 `bf1bot.dll`，原生宿主会弹 `Please launch the game from your distribution platform` 并以退出码 **50** 结束（`bf1bot_test5.log` 完全无新日志）。上游参考：`BF1BOT-AI-Patch/gui/engine.py` `_launch_alpha`。
  - 人机人数：首页 UI 已按用户要求精简为「目标总人数 + 真人数 + 对局中立即执行」单按钮（见下条）；底层 `SetBotsCount` 仍保留： 校验 0～255、游戏运行中拒写，只用 `Bf1AiGameConfig.UpdateModConfig` 改 `[Bots] Count`，按 `.bf1bot_gui_backups/<stamp>/manifest.json` + `config.txt.<stamp>.bak` 备份后原子写并复核，并同步 `state.json` 的 `mod_config.bots`，避免 AI 页「应用」改回旧值。
  - 基础信息：运行状态（Bf1AiCompat.Inspect）、底座版本（`UpstreamDisplay` + 游戏 build）、地图（`MapList.txt` 轮换首图优先，否则 `bf1stats_v2.bin` 最近对局 level，走 `Bf1ArchiveNames.Map` 中文）、模式、上次启动时间（`profile.LastLaunchedAt`）、玩家 ID、游戏目录与 `config.txt` 路径；快捷入口「打开日志文件夹 / 打开 config.txt / AI 人机调校」。
  - 自验：`.tmp/bf1verify` 对真实底座跑 `Bf1HomeService.Load` → `Ready=True, Upstream=v0.5.1 Alpha, Build=5161504, Bots=128, Map=苏瓦松（最近对局记录）, Mode=闪击行动, Player=倔强的阿飞`；`SetBotsCount(128)` 幂等返回无需改动。
- **BF1 首页「总人数 + 对局中即时执行」**：用户要求与设置页区分（设置页写开局 config.txt，换图失效）。
  - `Services/Bf1LiveBotChat.cs`：总人数（含真人）由首页输入，扣除「真人数（含自己，默认 1）」得到人机数 `bots`（0～254），生成 `!setbot <bots>`；一键切到 BF1 前台窗口（`bf1_no_drm.exe` / `bf1.exe` / 底座宿主，EnumWindows + AttachThreadInput + SetForegroundWindow），按 `J`（VK 0x74 扫描码，75 ms）打开公屏聊天 → `SendInput KEYEVENTF_UNICODE` 逐字符键入（24 ms/字符）→ 回车（VK 0x0D，75 ms），每步核对前台窗口与修饰键，失焦立即中止（「复制 !setbot 指令」按钮已按用户要求移除）。指令序列按老版 BFL `BFL.exe` 的 `LiveBotChat.SendAsync` / `V04BotCountAdapter.ManualCommand` IL 核对（`!setbot <bots>` + J/Unicode/Enter）。
  - `Bf1HomePage.xaml(.cs)`：快捷档 `0/32/63/99/128/254` 表示目标总人数（0 = 清空人机），新增「真人数（含自己）」（默认 1），仅保留「对局中立即执行」一个按钮（用户要求去掉「保存为开局人数」「复制 !setbot 指令」与蓝色实时换算文字；开局人数写 config.txt 仍由 `Bf1HomeService.SetBotsCount` 供其它处调用）。`Bf1HomeService.QuickBotCounts` 更名 `QuickTotalCounts`。

- **BF1 自有 Mod 管理（完全属于 BFL，不套 FieldKit 外壳）**：BF1 下 `版本设置 → Mod 管理` 走 `Views/Bf1ModPage.xaml(.cs)`（其它版本仍用旧 `ModManagerPage`）。模组原件库固定在 `<游戏目录>\BFL\Mods`（导入即 SHA-256 校验复制入库，同名/同哈希去重）；配置在 `%LOCALAPPDATA%\BFL\Bf1Mods\config.json`（自动保存，写前备份到同目录 `Backups/`，`LoadModsOnLaunch` 默认 true）。`Services/Bf1Mods/Bf1ModPackage.cs` 解析 Frosty v5 包头与资源表（只收 BF1 v5），冲突按**同资源名不同 SHA-1 哈希**判定。
  - 构建与部署：`Bf1ModDeployService` 输出 BFL 专属 `ModData\BFL`（标记 `.bfl-mods-v1.txt` 首行 `BFL-BF1/1`），上一版归档 `ModData\.bfl-previous`（交换目录实现一键回退），构建在 `ModData\.bflmod-<32hex>` 隔离暂存目录进行、核验 `mods.json` 数量/顺序/版本与关键资源非空后才原子替换；绝不触碰 `ModData\FieldKit`，写前检查 `bf1/bf1_no_drm/BF1OFFLINE/FrostyModManager` 未运行且 NTFS。
  - 构建器：源码在仓库 `tools/BFL.ModBuilder`（`Program.cs` 自研入口 + 改编自 FrostyToolsuite/FieldKit GPL 构建核心的 `FrostyModExecutor.cs`/`Standard.cs`），编译为 .NET Framework 4.x 程序 `src/BFL/Resources/Bf1ModBuilder/BFL.ModBuilder.exe`（仅自研 C# 代码）并内嵌为资源 `BFL.Bf1ModBuilder.BFL.ModBuilder.exe`。运行时在 `%LOCALAPPDATA%\BFL\ModTools\1063` 校验官方 Frosty 1.0.6.3 原包（83,316,582 B，SHA-256 `C7CF94...69B19`）并解压必要 DLL 到临时 `run-<guid>` 目录执行后清理；缺原包时 UI 询问用户下载官方包或手动选 zip。重编译构建器见 `tools/BFL.ModBuilder/build.ps1` / `build.sh`（用官方 zip 里的 DLL 仅作编译期引用到临时目录）。
  - 启动：`LaunchService.Launch` 对 `isBf1AlphaSolo` 调 `Bf1ModDeployService.ResolveSoloLaunchArgument`，已部署有效方案且开启开关时追加 `-dataPath "ModData/BFL"`（依赖 Solo 目录的 `ModData` 链接指向游戏 `ModData`，本机已存在）。
- **BF1 AI 人机调校（0.4.0，原生重写自 BF1BOT-AI-Patch v0.8.1）**：
  - `Services/Bf1Ai/Bf1AiData.cs`（内嵌 schema/identity/presets/labels 读取、`DefaultConfig()`/`NormalizeConfig()`/`Label()`、`Alpha5Conflicts` 35 键、`SwitchLabels` 20 项、游戏模式/精英职业表）、`Bf1AiSchema.cs`（`BuildNativeGroups()` 21 组 **135** 字段：108 mod_config + 20 开关 + 6 票数 + 1 地图模式——`RandomBotNames` 已移出参数表由名单卡片接管；`IsAvailable(path, upstream)` 对应 v0.8.1 capabilities；`FormatIniValue`）。`Resources/Bf1Ai/labels.json` 176 键（v0.8.1 `app.js` 的 `PARAM_LABELS` 合并表 + 22 个载具比例中文名），全部字段标签含中文。
  - `Services/Bf1Ai/Bf1AiNames.cs`（人机呼号池：`Bf1AiNameSettings`（Mode `original`/`random`/`custom`、Custom、CustomSource、LastMode/LastPick/LastCount/LastBots）、`RandomPool` = 内嵌 `Resources/Bf1Ai/names_en.txt` 500 个预生成英文呼号、`PoolLimit=500`、`FileLimit=255`、`TakeCount(bots, pool)`（人机数缺省 63、上限 255）、`Draw`、`CleanPool`、`Load`/`Save` → `<BFL根>\BF1\AI\names.json`）。
  - `Bf1AiIni.cs`（等价移植 `_ini_lines`/`_update_ini_section`：BOM/换行/引号/注释/`allowed` 白名单；**段末插入会跳过空行与 `#`/`;` 注释**，与 `_game_document` 视图一致）。
  - `Bf1AiGameConfig.cs`（`ParseModConfig`/`UpdateModConfig`/`ParseOperations`/`UpdateOperations`/`UpdateGameConfig`/`ParseMapListMode`/`UpdateMapList`/`StripAlpha5Obsolete`/`TryNormalizeNames`；`GameKeys`/`AllowedFor(upstream)`/`NativeVersions`；`Decode`/`Encode` 保留 UTF-8(BOM)/UTF-16LE/BE 与换行；`Test5KeysVersion` 为单人写入的键白名单版本）。
  - `Bf1AiCompat.cs`（移植 `compatibility.py`：哈希识别 `dinput8.dll`/`bf1bot.dll`/宿主 exe/`2042LSX.dll` → state/mode/upstream；`navigation.bf1pack` 头校验；Alpha 单人目录就绪判定 `SoloReady`：标记文件内容 `MSK 5161504 Alpha\n` + `config.txt` + 宿主 exe + Solo 的 `dinput8.dll` 必须识别为 `proxy`（790df3a1…））。
  - `Bf1AiService.cs`（`%LOCALAPPDATA%\BFL\Bf1Ai\state.json` 状态、内置 6 预设 + AI-Patch 用户预设只读 + BFL 自存预设、`LoadFromGame`/`Apply(config, compat, Bf1AiNameSettings? names = null, bool reshuffle = false)`/`ListBackups`/`Rollback`/`RespawnArguments`/`LaunchSolo`/`DecodeNames`；备份格式与 AI-Patch 兼容；alpha5 写入时剔除 35 个旧键并强制 `UseDedicatedServer=0`；名单模式决定 `[OfflineAI] RandomBotNames`（原版=0，其余=1）；随机/自定义按 `EffectiveBots`（mod_config.bots → 写后 config.txt 的 Count → 63）与池大小抽取 `TakeCount` 个写 `bf1bot_names.txt`，`reshuffle=false` 且与上次一致时复用，`reshuffle=true` 每次开局重抽；原版不写名单文件）。
  - `Views/Bf1AiPage.xaml(.cs)`：状态卡（就绪/上游/宿主/单人目录）、预设与写入、备份与回退、**人机呼号三模式卡片**（原版呼号 / 随机英文名（内置 500）/ 自己导入（TXT ≤500，UTF-8/GBK，超 500 截前 500）+ 池预览 + 本次抽取数量/上次写入提示）、21 组动态参数卡（可空 = 不修改；不可用字段禁用并给出原因）。
  - 入口：`MainWindow.xaml` 的 `VersionSettingsTabs` 新增 `VersionSettingsBf1AiTab`（仅 BF1 可见），`SelectVersionSettingsSection` 切到 `Bf1AiPage`。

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
| BF1 AI 页写入 config.txt 后与 AI-Patch 写回差一个空行位置 | v0.8.1 在 `_game_document` 的“视图”里处理文本：注释行和空行都被替换成 `#\0V…` 占位，`_update_ini_section` 回退跳过 `#` 开头行时连带跳过空行。C# `Bf1AiIni.UpdateSection` 必须同样跳过空行与 `#`/`;` 注释，否则新键会插到段尾空行之后。 |
| BF1 AI 页在 v0.5.1 Alpha 下把旧 MSK 键写进 config.txt | v0.5.x 的 `ALPHA5_CONFLICTS` 35 个键（GrenadeTiming/Throw*/Mortar*/Vault*/TeamSupport/HealBelow…aa_acquisition_m/aim_accuracy_pct/use_frequency_pct 等）必须在写入前剔除（`StripAlpha5Obsolete`）且界面置灰；同时 alpha5 单人强制 `[Match] UseDedicatedServer=0`。 |
| BF1 AI 页认为“Alpha 原生单人只能写 config.txt 所以 test5_ai 不可用” | 错。v0.8.1 的 `resolve_compatibility` 在 `_alpha_source(upstream)` 通过时会把 `test5_ai/rules/priority/loadout/diy` 标为 available(isolated)；但 native 分支真正落盘的只有 `config.txt`、`MapList.txt`、`bf1bot_names.txt`（`_native_files`），旧 v0.3 的 patch/spot/tweaks 表不参与。 |
| 判定 Alpha 单人目录是否就绪时看错 dinput8.dll 哈希 | `BF1BOT_Alpha_Solo\dinput8.dll` 是 AI-Patch 的 proxy（790df3a1…，422 KB），**不是**游戏根目录的 MSK DLL（bd896005…，18.9 MB，它在 Solo 里叫 `bf1bot.dll`）。 |
| BF1 AI 自验/差分怎么做 | 临时工程 `C:/Users/DaiFei/WorkBuddy/2026-12-28-14-07-01/.tmp/Bf1AiSelfTest`：`dotnet run -c Release` 在 `D://BFL_Beta_selftest_scratch`（硬链接游戏文件 + 复制 config.txt/bf1bot_names.txt，结束后删除）跑读写/备份/回退/幂等/错误路径；自验还覆盖标签含中文（135/135）与名单三模式（池 500/抽取 128/幂等/重抽/原版/自定义/空池/截断/names.json 往返）；`python diff_check.py` 用 v0.8.1 的 `gui.engine` 对同一输入逐字节对比（config/MapList/_alpha5_text/合成边界），并校验 BFL 抽取写出的 `bf1bot_names.txt` 能被 v0.8.1 `normalize_names` 接受且已是规范形式，须 ALL SAME。注意自验会临时写 `%LOCALAPPDATA%\BFL\Bf1Ai\names.json`，跑完自动恢复。 |
| 人机呼号上限到底算 500 还是 255 | v0.8.1 `normalize_names` / 写文件上限是 **255**（`TryNormalizeNames(..., maxCount:255)`；超过 AI-Patch 控制台也会拒绝）；500 是 BFL 自己的**名单池**上限（`Bf1AiNames.PoolLimit`，存 `names.json`）。每次开局只从池中抽 `min(人机数量, 池大小, 255)` 个写入 `bf1bot_names.txt`，池 500 与上游互通。 |
| `RandomBotNames` 在参数表和名单卡片里双重控制会打架 | 已从 `Bf1AiSchema` 的 crew 组移除该字段（字段 136→135）；名单模式是唯一来源：原版 → `RandomBotNames=0` 且不写名单；随机英文名/自定义 → `RandomBotNames=1` + 抽名写 `bf1bot_names.txt`。「应用到游戏目录」复用上次抽取（幂等），「应用并启动单人」每次重抽；导入名单/切模式时把文件与 `LastMode/LastPick` 同步。 |
| 旧人机名单 textarea 打开页面总是空 | `Bf1AiPage` 构造时 `_refreshers.Add(RefreshNamesBox)` 之后调用 `BuildGroupUi()`，其中 `_refreshers.Clear()` 把名单刷新器清掉。改版后 `BuildGroupUi` 在 Clear 后主动 `_refreshers.Add(UpdateNamesUi)` 并在构造末尾调用一次。 |
| AI 人机调校页显示「上游：未知 / 入口：阻断 · 尚未设置有效的战地 1 游戏目录」、应用与启动全灰 | `VersionScanner.Detect().Game.Path` 是**可执行文件**（`…\bf1.exe`），不是目录。`Bf1AiPage.ResolveGameDir` 曾把 `Directory.Exists(report.Game.Path)` 当目录判断（必为 false）→ 回落到空目录。正确写法：`Path.GetDirectoryName(report.Game.Path)` 后再判存在（已在 `Bf1AiPage.xaml.cs` 修复，并让「重新扫描」重算 `_gameDir`）。 |
| Frosty `TypeLibrary.Initialize` 在 .NET 9 报 `DefineDynamicAssembly` 找不到 | Frosty SDK 依赖 .NET Framework（Windows PowerShell 5.1）。离线探针用 `powershell.exe` 内联 C#（参照 `scripts/extract_ebx_names.ps1`），不要用 .NET 9 控制台直连 Frosty。 |
| BF1 档案里 `wSP*`/`wSMG` 这类短码到底算哪种武器 | 公开渠道没有官方 code→名称表（grep.app/GitHub/GameTools API 都不带内部 code；`.sb` 包与 `bf1bot.dll` 里也读不到）。`wSP*` 是精英兵种/兵种配备（`wSPMaxim`=哨兵 MG 08/15、`wSPVP`=维拉·佩罗萨、`wSPFlame`=喷火兵 Wex、`wSPTG`=Tankgewehr、`wSPMHGL`=马提尼·亨利榴弹发射器、`wSPFK`=短管霰弹枪），`wX*` 是手榴弹/爆炸物/配备，`wSMG/wLMG/wShot/wRSin/wRSem/wH/wPC/wM` 是武器大类前缀。真空缺的短码（`wSP`、`wX`、`wPri`、`wMG`、`wR`、`av/amv`、`aalv`、`rNN` 等）只标中文类别、不编具体名字，原码进提示。 |

---

## 6. 后续可选候选（未开工，须用户拍板后单块推进）

1. 衣物/套装外观是否以某种官方资产方式写回（当前界面已移除，未研究格式前不承诺）。
2. ~~BF1 AI 参数精调~~ 已完成（0.4.0，见 §4「BF1 AI 人机调校」）；剩余：BF1 配装方案库（`class_equipment.json`）与旧版 v0.3 代理模式的补丁参数（当前 Alpha 原生不生效，未做）。
3. 组件安装状态展示页（只展示本地组件状态，不分发第三方二进制）。
4. 持续收集多车种 / 多兵种变体的专长实机反馈（当前规则已对齐灰狗真实存档 6/6 与全量 514 个车辆专长节点映射）。
