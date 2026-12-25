# BFL 任务交接文件（给下一段对话）

> 生成时间：2026-12-25 20:10（GMT+8）；更新于 2026-12-25 21:47（GMT+8）。新对话请**先完整读完本文件**再动手，可无缝续接，不必重新调研需求或重复排查已踩过的坑。
> 本文件只放「有持久价值的结论与状态」，不替代源码；需要细节时按文中路径直接读源码。

---

## 0. 30 秒速览：现在在哪、下一步做什么

- 项目：`G:\BFL_Beta`，clean-room 重写的 .NET 9 WPF 启动器，GPL-3.0-or-later，仅沿用旧 BFL 的 A/B/C 排版。
- **已提交最新：`b74c29c`**（文档），代码最新为 `8ce61a4`；随后做了**用户审核自纠修复**（工作区待提交，见第 2 节「审核修复」），`dotnet build -c Release` **0 警告 0 错误**。
- 本轮已完成 3 项交接待办 + 1 轮审核修复：
  1. `e8760fa` 验收并提交「BF5 离线底座启动」；
  2. `8ce61a4` 完成 **BF1 五分区档案只读接入**；
  3. `b74c29c` 按现状重写 `README.md` 并更新 `HANDOFF.md`；
  4. **审核自纠**：修复 GUI 底座窗口被隐藏、BF5 离线「启动游戏」不拉起游戏、BF1 双账户 `battlepacks` 串号、卡片点击重复追加整页、账户切换被 `last_account` 覆盖、停止底座误报无关进程失败等 9 处缺陷，实机逐项回归通过。
- 当前 BFL 窗口**未运行**（正常关闭）。如需查看界面：`cd G:/BFL_Beta && dotnet run --project src/BFL/BFL.csproj -c Release --no-build`。
- **当前准备开始的新任务：「遮盖任务栏」**（用户 2026-12-25 21:46 明确要求另开新对话处理，本对话只做交接，未动任何相关代码）。
  - 已检索 `G:\BFL_Beta` 全部文档、`G:\BFL重构需求与材料汇总.md` 及历史工作日志，**没有关于「遮盖任务栏」的既有需求说明或材料**；新对话第一件事应向用户确认具体语义与目标窗口（是 BFL 主窗口最大化/全屏时覆盖任务栏、底座/游戏窗口遮盖任务栏，还是需要 BFL 提供一个可开关的置顶全屏遮罩层）。
  - 可直接入手的源码入口：`src/BFL/MainWindow.xaml(.cs)`（窗口 `WindowStyle` / `ResizeMode` / `WindowStartupLocation` / `Topmost` / 尺寸与全屏态）、`src/BFL/Services/GlassService.cs`（DWM 圆角与边框）、`src/BFL/Views/EyedropperOverlay.xaml(.cs)`（既有全屏置顶覆盖层实现，注意 `AllowsTransparency=True` 时根 Canvas 需 `#01000000` 才接收命中）。
  - 注意与第 1 节既定 UI 规范（Win11 原生圆角 12px + 单层 XAML 描边、简洁不堆说明）及第 5 节已踩过的坑保持一致。
- **暂缓的候选下一步（按 `G:\BFL重构需求与材料汇总.md` 范围）**：
  1. BF1 AI 参数精调（吸收 BF1BOT-AI-Patch v0.8.1 的 ini/preset 工作流，BF1 独占，不碰热注入）；
  2. BF1 配装方案库（`BF1BOT_Alpha_Solo\config.txt` + `class_equipment.json`）；
  3. 「下载」页与傻瓜式安装状态展示、底座版本检查。
- 硬约束：**真实存档 `D:\Steam\steamapps\common\Battlefield V\plugins\Tonga-Loadout\data\preset.txt` 至今未被测试改动**（mtime 停在 Dec 24 19:13），后续任何测试都必须继续保护它。

---

## 1. 项目边界与用户已定死的规则（不可擅自突破）

1. **BFL 定位**：通用战地离线启动中间层；不替代 BF1BOT / Tonga / 游戏本体，**不做热注入底座**，不做 `.fbmod` 解析与 Frosty 编译，不下载分发第三方组件（「下载」页暂停）。
2. **Clean-room**：`G:\BFL_Beta` 只有自研源码与文档，不含任何游戏本体、bot 底座、第三方 DLL/语言包/修改器载荷或内嵌二进制。工作台/游戏数据一律**运行时只读探测**，不搬入仓库。旧版本源码留存在 `G:\BFL_Beta_baseline_src`（不进新仓库）。
3. **技术栈**：.NET 9 WPF、`Microsoft.Data.Sqlite`（BF1 只读档案已获用户批准）、`UseWindowsForms`（仅用于目录/文件选择对话框，且 `<Using Remove="System.Windows.Forms" />` / `<Using Remove="System.Drawing" />` 避免与 WPF 同名冲突）。版本号统一在 `src/BFL/BFL.csproj` `<Version>0.1.0</Version>`，关于页自动读取。
4. **BF4**：仅展示占位，不做业务。
5. **用户档案按「版本选择」当前版本分流**，BF1/BF4/BF5 绝不串用；活体玩家 ID 随存档文件实时变化；用户信息固定五分区：**玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩**。
6. **Tonga 机制最终选型**：**热重载 + 双向互通 + 冲突保护，不热注入**。
   - `preset.txt` 是唯一真相源；BFL 只原子写 `preset.txt`（载具出击另写 `veh_deploy.txt`），**严禁再写 `sync_trigger.txt`**。
   - Tonga 插件 1.25 秒轮询 `preset.txt` 自动生效（死亡/下次部署）；游戏内 `!gun` 改动由 BFL 1.2 秒 DispatcherTimer 反向读取。
   - 无草稿静默回读；有草稿弹冲突确认；保存前做基线校验防互盖。
   - 「每局回归默认」的根因是存档按「玩家名 + 具体 kit key」存，未覆盖变体无兜底；已提供可选「同步全部兵种/阵营（按可用武器自动匹配）」，默认关闭。
7. **UI 风格（经多轮截图纠偏定稿，务必遵守）**：
   - 简洁、不堆说明文字；说明与来源一律挂 **ToolTip**；不搜索框、不多余按钮、不虚线。
   - 五个分区顶部只有各自一个「保存」按钮（配装修改/载具修改），置顶；无「备份/回退/清空/出击/重置专长/本地备注/档案保护/当前地图检测/局内兵种检测」。
   - 枪械配装与士兵角色**上下排列铺满**；载具**上四列卡片选择、下全宽专长树**；步兵/载具专长树固定列位、层间 `Path + BezierSegment` S 曲线；未激活分支用 `TextSecondary` 38% 不透明度 1.4px 浅色实线，激活线 `Accent` 95% 2.0px，**浅线先画、蓝线后画**。
   - 圆形回顶按钮 `ToTopButton`（42×42）由 `ArchiveUi.AttachScrollToTop` 绑定。
   - 不虚构 BF5 离线存档中不存在的勋章/任务；功勋成绩只做真实字段派生统计。

---

## 2. 当前仓库与运行环境状态

```bash
git -C "G:/BFL_Beta" log -1 --oneline        # a0132da（审核自纠 + 交接）
git -C "G:/BFL_Beta" status --short          # 干净
cd "G:/BFL_Beta" && dotnet build src/BFL/BFL.csproj -c Release --nologo   # 0 警告 0 错误
```

本轮提交：

| 提交 | 内容 |
|---|---|
| `e8760fa` | BF5 离线底座启动：`BaseLaunchArguments` / `LaunchGameWithBot`、`ScanBaseLaunchers` + `ScanBaseLaunchersForFamily`、`ValidateBaseLauncher`、`LaunchOfflineBot` / `IsBaseRunning` / `StopBase`、C 区状态卡、概览页自动检测与候选列表。 |
| `8ce61a4` | BF1 五分区只读档案：`Models/Bf1Archive.cs`、`Services/Bf1ArchiveService.cs`、`Views/Bf1ArchiveView.xaml(.cs)`、`PlayerProfilePage` 分流、`PlayerIdentityService` 路径口径统一。 |
| `b74c29c` | 按现状重写 `README.md` 并更新 `HANDOFF.md`。 |
| **审核自纠** | 用户要求「把里面的问题全找出来解决了」后逐文件重审并修复 9 处缺陷，实机回归通过（清单见 2.1）。 |

### 2.1 审核自纠缺陷清单（全部已修复、实机回归）

**BF5 离线底座启动（4 处）**
1. **GUI 底座窗口被静默隐藏**：`BuildBaseStartInfo` 用 `UseShellExecute=false + CreateNoWindow=true + RedirectStandardOutput`，导致 GUI 型 `TongaLauncher.exe` 启动后无任何可见窗口。改为按 PE 子系统 / 扩展名判断：GUI exe 用 `UseShellExecute=true` 直接显示窗口；bat/cmd 才走 `cmd.exe /c` 并保留日志重定向。
2. **BF5 离线「启动游戏」不拉起游戏**：`MainWindow.LaunchGame_Click` 中 `offline && BF5` 分支只调 `LaunchOfflineBot`（且 `LaunchGameWithBot` 未生效），实际未启动游戏本体。已改为走 `LaunchOfflineBot` 后按 `LaunchGameWithBot` 联动拉起游戏，或统一由 `LaunchService` 处理，避免「启动」按钮无游戏进程。
3. **启动程序解析口径不一致**：`LaunchPage` / `VersionOverviewPage` / `LaunchService` 三处对 `BaseExecutable` 的校验与候选回退不同（一处可能选到无 exe 的 `plugins` 目录或 Frosty）。统一委派给 `VersionScanner.ScanBaseLaunchersForFamily`，并排除 `frosty` 误候选；「浏览…」过滤器同时允许 `*.exe;*.bat;*.cmd`。
4. **停止底座误报无关进程失败**：`StopBase` 遍历 `Process.GetProcesses()` 时对无权读取 `MainModule` 的系统进程计数 `failed++`，界面弹出「无法结束 23 个进程」的误导提示。改为只统计路径与目标 exe 精确匹配的进程，权限异常单独处理。

**BF1 五分区档案（5 处）**
5. **双账户 `battlepacks` 串号**：`settings` 中每个账户各有 `battlepacks:<identity>`，原逻辑只取第一份套给所有账户。改为按 `SelectedIdentity` 精确读取对应键（无则为空，不借用其他账户）。实机核对 `倔强的阿飞` 与 `Misaka_Mikoto_01` 资源/军衔/装备各自独立。
6. **点击卡片重复追加整页**：卡片点击回调里直接调 `RenderInfantry/RenderVehicle/RenderHonours` 导致 `Root.Children` 重复整页渲染。改为统一 `RenderCurrent(snap)`，仅重绘当前分区内容。
7. **账户切换被 `last_account` 覆盖**：选择账户后若再触发 `Reload()`，`Bf1ArchiveService.Load` 会用 `last_account` 覆盖传入的偏好身份。改为明确传入 `_bf1SelectedIdentity`（且按 Identity 或 Name 双重匹配），并在 `PlayerProfilePage` 中按 `_profile.Id` 隔离会话内所选账户，切换五分区不会跳回活体 ID，也不跨版本配置串用。
8. **成就阈值与 ToolTip 口径不符**：`ach*_00` 的 `bits` 是 float32，原 `bits != 0` 会把极小非零值误判为解锁；统一按 `float > 0.5f` 判定；修正玩家信息/最近对局/功勋成绩中几处 ToolTip 与真实字段来源不一致的表述（如累计经验来自 `battlepacks`、地图名来自 `rounds.level`、`FormatMap` 去前缀一致性）。
9. **底座卡显示条件过窄**：`LaunchPage` 原先要求 `ResolveBaseDirectory()` 非空才显示状态卡，导致已识别目录无 exe 时整张卡消失。改为按版本判断并提示可从其他已识别底座目录探测。

> 回归结论：`dotnet build -c Release` 0 警告 0 错误；实机核对 BF1 双账户独立、卡片点击不重复追加、账户选择跨分区保持；BF5 底座窗口可见、启动/停止日志与提示正确、BF5 档案无回归。

> 底座探测补充结论：自动识别的 BF5 底座常是 `...\Battlefield V\plugins`（含 Tonga 指纹但无 exe），
> 真实启动程序在 `G:\zhandiwuBOT\Tonga\TongaLauncher.exe`；`ScanBaseLaunchersForFamily` 会补扫
> `ScanBaseCandidates` 中同版本其他底座目录，并排除含 `frosty` 的误候选。

**持久化配置位置**（`%LOCALAPPDATA%\BFL\`）：
`theme.json`、`profiles.json`、`mods.json`、`avatar.json`、`base-identity.json`、`background.png`、`LoadoutBackups\`（preset 备份，最多 20 份）、`SkinIcons\`（134 个原生涂装 PNG）、`Logs\launch-*.log` 与 `bf5bot-*.log`。

**后台通知说明**：BFL 窗口被 `taskkill` 重启时，旧 `dotnet run` 后台任务会报失败（stdout/stderr 全空）；正常关闭则报 exit 0。这类通知不是用户指令，也不是崩溃，核对 `tasklist //FI "IMAGENAME eq BFL.exe"` 即可。

---

## 3. 已完成模块地图（源码索引）

### 3.1 骨架 / 主题 / 窗口
- `App.xaml(.cs)`、`ThemeService.cs`、`GlassService.cs`、`MainWindow.xaml(.cs)`：A 左侧栏 / B 全宽顶栏 52px / C 右下内容区；B 只有「启动」时 A 为默认主界面，其余一级页签时 A 切二级标签。Win11 原生圆角 12px + 单层 XAML 圆角描边（关闭 DWM 描边避免多重圆弧）。
- 换肤：`App.xaml` 中 `Color` 资源 + `SolidColorBrush` 用 `DynamicResource`；`ThemeService.Apply()` **原地改 `SolidColorBrush.Color`**，不替换资源实例。预设默认蓝 / 黑白金 / 暗夜；`Views/AppearancePage.xaml(.cs)`、`ColorPickerDialog.xaml(.cs)`、`EyedropperOverlay.xaml(.cs)`（滴管全屏层根 Canvas 需 `#01000000` 才能收到命中）。
- `Views/AboutPage.xaml(.cs)` 显示版本号与 GPL-3.0-or-later。

### 3.2 版本管理 / Mod / 启动
- `Models/GameProfile.cs`、`Services/ProfileStore.cs`（`profiles.json` 原子写）、`Services/VersionScanner.cs`（注册表+常见目录只读扫描、PE MZ 校验、底座指纹、Frosty、存档探测）、`Services/LaunchService.cs`。
- `MainWindow`：B 区左侧 252px 块含徽标+名称+子视图标题块；返回按钮为「← 返回」强调色圆角长方形，位于 B 区中部最左（A/C 分界线右侧 12px）。A 区「版本选择 / 版本设置 / 用户信息」点开后各自单独显示名称，不并列。
- `Views/GameDetailPage.xaml(.cs)`：自动查找/浏览/导入底座与 Frosty（仅登记路径，不复制）。
- 「版本设置」A 区只有「概览 / Mod 管理」；`Views/VersionOverviewPage.xaml(.cs)` 合并了启动参数、工作目录、底座启动程序与存档路径；`Services/ModPaths.cs`、`Models/ModPackage.cs`、`Services/ModStore.cs`、`Services/ModDeploymentService.cs`、`Views/ModManagerPage.xaml(.cs)`、`ModEditorDialog`、`TextInputDialog`、`BackupRestoreDialog`（方案/筛选/排序/冲突预览/备份回滚/诊断菜单；不解析编译 `.fbmod`）。

### 3.3 BF5 档案（主体已完成）
数据源（全部只读）：
- Tonga 存档：`D:\Steam\steamapps\common\Battlefield V\plugins\Tonga-Loadout\data\`（`preset.txt`、`mastery.txt`、`status.txt`、`company_catalog.json`、`veh_deploy.txt`）。
- 离线连队工作台：`G:\zhandiwuBOT\BFV-Offline-Company-main\app\`（`names_zh.py`、`official_db.json`、`catalog_merged.json`、`vehicle_structure.json`、`assets/`），API `http://127.0.0.1:18555/api/state`（端口见 config.json）。
- 原生涂装图标缓存：`%LOCALAPPDATA%\BFL\SkinIcons\`（Frosty SDK net48 只读导出器在 `C:\Users\DaiFei\AppData\Local\Temp\bfl_skin_probe\`，**不在仓库内**；运行需 `Profiles/BFVSDK.dll`、cwd=`G:\zhandiwuBOT\FrostyModManager`）。

核心文件：
- `Models/PlayerIdentity.cs`、`Services/PlayerIdentityService.cs`：活体 ID（BF5 从 status→mastery→preset；BF1 从 `bf1stats_v2.bin` 的 `settings.last_account` / `accounts.name`）。
- `Models/AvatarConfig.cs`、`Services/AvatarStore.cs`：按「版本+活体 ID」保存头像/首字/背景色。
- `Models/Bf5Archive.cs`、`Services/Bf5ArchiveService.cs`、`Models/Bf5ArchiveExtras.cs`、`Models/Bf5OfficialCatalog.cs`、`Services/Bf5OfficialCatalogService.cs`。
- `Models/OfflineCompanyState.cs`、`Services/OfflineCompanyStateService.cs`（`/api/state` 解析、素材只读路径、`LoadSkinIcon`）、`Services/SvgIconService.cs`（工作台纯 `<path>` SVG → WPF DrawingImage）、`Services/LoadoutPresetService.cs`（`Read/SaveKit/SaveVehicle/DeployVehicle/SerializePreset/AdaptKit/RestoreBackup/ListBackups`）。
- `Views/PlayerProfilePage.xaml(.cs)`（版本分流容器）、`Views/ArchiveUi.cs`（SectionHeader/AddTitleTip/StatBar/CardGrid/AttachScrollToTop 等共用构件）、`Views/LoadoutUi.cs`（Tile/ActionButton/SpecTierRow/SpecConnectors/Icon）、`Views/LoadoutBackupDialog.cs`，以及五个分区：
  - `ArchivePlayerInfoView.xaml.cs`：头卡仅此页显示；统计条真实口径（总击杀对比档案最高玩家、武器/载具/特殊击杀占比、爆头率、满级精通占比）。实机 609 击杀 / 194 爆头（31.9%）/ 武器 372 · 载具 234 · 特殊 3 / 精通 1/24。
  - `ArchiveInfantryView.xaml.cs`：「配装修改」，完整配装编辑 + 4 层专长树 + 原生涂装图标 + 双向热重载（1.2s 监测、冲突保护）。
  - `ArchiveVehicleView.xaml.cs`：「载具修改」，四列载具选择 + 三路线专长树 + 贝塞尔 S 曲线。
  - `ArchiveWeaponMasteryView.xaml.cs`：真实战绩 + 官方六维（无重复专精树/搜索框）。
  - `ArchiveHonoursView.xaml.cs`：6 项真实维度（`Bf5HonourItem` 带 `Ratio`，各条独立口径）：总击杀与爆头 / 武器击杀 / 载具击杀 / 特殊击杀 / 满级精通 / 兵种配装覆盖。
- 涂装图标：catalog 74 键中 **70/74 显示真实原生图标**；`tier0`→`default.png`，别名 `nightoperation→nightops`、`twotonebluing→twotonedblue`；`camo01/camo08/jungle/nomuzzle` 经 Frosty 全量枚举确认游戏档案中无独立贴图，保留文字占位并在 ToolTip 说明，**不要拿别的图标冒充**。

### 3.4 BF1 档案（已完成，`8ce61a4`）
- **真实数据源**：`D:\Steam\steamapps\common\Battlefield 1\BF1BOT_Alpha_Solo\bf1stats_v2.bin`（14.3 MB，SQLite），而不是游戏根目录那份只有 1 场的旧库。`Bf1ArchiveService.ResolveSavePath` 优先显式 `SavePath`，否则在游戏目录及一层子目录中按文件大小（再按 mtime）选最完整的库；`PlayerIdentityService.ResolveBf1StatsPath` 已统一委派到它。
- **实机数据口径**（`倔强的阿飞`，33 场）：6606 击杀 / 102 死亡 / K/D 64.76 / 1,323,205 分 / 13.6 小时 / 军衔 Lv.46 / 累计经验 1,823,341 / 武器击杀 2040 / 爆头 280（13.7%）/ 成就 6/34 / 嘉奖 1183 次 766,000 分 / 装备 989 件。
- **已解读的原生字段**（全部只读，不臆造名称）：
  - `rounds`：level / mode / kills / deaths / score / seconds / initial_xp / final_xp / winner。
  - `awards`：code / group_id / count / score / native_total；界面直接显示原生代码，不翻译。
  - `native_stats.bits`：按 IEEE754 float32 解读（`BitConverter.Int32BitsToSingle`）；`sc_*` 为兵种/武器/载具得分（如 `sc_assault`、`sc_tanks`、`sc_smgs`），`c_*__kw_g` 武器击杀、`c___hsh_g` 爆头、`c_*__ki_g` 载具击杀、`c_*__di_g` 摧毁载具、`ach*_00` 成就解锁、`skill` 技能评分、`lm_week` 每周积分；`_01/_02` 是约 4375 的时间戳（天）。
  - `settings.battlepacks:<identity>`：rankClaimed / cash / scraps / vouchers / equipment；`native_files.meta.xml` 的 `<level>` 数用于战役章节。
- 核心文件：`Models/Bf1Archive.cs`、`Services/Bf1ArchiveService.cs`、`Views/Bf1ArchiveView.xaml(.cs)`；在 `PlayerProfilePage.RenderBf1` 按五分区分流，与 BF5 写入链路零耦合。

---

## 4. 下一步候选详情

### A. BF1 AI 参数精调（后续大块）
- 参考 `G:\zhandiyiBOT\BF1BOT-AI-Patch-v0.8.1-win-x64-development\gui\data\class_equipment.json`、`gui\presets\*.json`、`files\bf1bot_tweaks.ini` / `bf1bot_spot.ini`；BF1 独占，不碰热注入与 bf1bot.dll 二进制补丁（属搁置范围）。

### B. BF1 配装方案库
- `BF1BOT_Alpha_Solo\config.txt` 与 AI Patch 的装备目录可支持方案浏览/启动应用，但它无 Tonga 局内热同步通道，不应模拟 BF5 的「配装修改」写回。

### C. 「下载」页与安装状态展示
- 按 `G:\BFL重构需求与材料汇总.md` 第 2 节：组件作者入口 + 底座版本检查 + 已安装/可更新状态；不实际下载分发第三方组件。

### D. 「遮盖任务栏」（新对话首要任务，尚无既有材料）
- 用户 21:46 指定另开新对话处理；本对话**未实现任何相关代码**，也无历史方案可继承。
- 开工前先确认：要遮盖的是哪个窗口、遮盖范围（仅任务栏还是全屏）、是否需要随启动/退出自动切换、是否允许常驻置顶。
- 相关技术点：WPF 窗口 `WindowStyle="None"` + `ResizeMode="NoResize"`（或 `Maximize`/`WindowState`）与 `SHAppBarMessage`/`ABM_SETSTATE` 等系统任务栏 API 的区别；`GlassService` 的 DWM 设置；`EyedropperOverlay` 已验证的全屏透明层写法（`#01000000`）。
- 严禁破坏既有 A/B/C 排版、Win11 圆角与主题换肤机制；任何测试继续保护 `D:\Steam\steamapps\common\Battlefield V\plugins\Tonga-Loadout\data\preset.txt`。

---

## 5. 已踩过的坑与解法（避免重复调试）

| 现象 | 根因 / 解法 |
|---|---|
| 启动 XAML 初始化崩溃 | `IsChecked="True"` 在 `InitializeComponent()` 期提前触发 Checked 事件；加 `_initialized` / `_suppress*` 守卫，构造函数末尾再 `Refresh()`。 |
| 换肤崩溃 / 不生效 | 不要替换静态冻结画刷资源；`App.xaml` 用 `Color` + `DynamicResource`，`ThemeService.Apply()` 原地改 `SolidColorBrush.Color`。XAML 全部用 `DynamicResource`。 |
| 点开「载具档案」崩溃 `ArgumentOutOfRangeException` | 专长树表头用 `header.Children[1]` 索引；改补「层级」标签并用 `Children.OfType<Grid>().First()` 按类型查找。 |
| 点击卡片详情不刷新 | 详情 StackPanel 不在 `_host` 直接子级；各视图保存 `_detailHost`，拆 `RenderCardsOnly` / `RenderDetail`。 |
| 选中路线后其他分支浅线消失 | 浅色太淡；`TextSecondary` 38% 1.4px、未激活线先画、激活线后画。 |
| 涂装无图标 | 工作台 `/api/state` 的 `imageUrl` 多为空、`assets/` 仅 `inactive.png`；用 `SkinIcons` 原生缓存 + `official_db.json.skinSets.imagePath`。 |
| 滴管全屏层收不到鼠标 | `AllowsTransparency=True` 时 `Background="Transparent"` 会穿透命中；根 Canvas 用 `#01000000`。 |
| 版本设置/返回栏被用户反复纠正 | 见第 1 节定稿；返回按钮在 B 区中部最左，不是 252px 左块内；A 区版本设置不列游戏系列。 |
| 编译/重启出现后台失败通知 | `taskkill` 结束旧 `dotnet run` 属预期收尾，stdout/stderr 为空；核对当前 PID 即可。 |
| BF1 档案默认落到 `Misaka_Mikoto_01` | 活体 ID 传的是玩家名 `倔强的阿飞`，而 `accounts.identity` 是 `username:倔强的阿飞`；须按 Identity **或 Name** 双重匹配。 |
| BF5 底座自动检测到 `plugins` 目录却找不到启动程序 | 该目录含 Tonga 指纹但没有 exe；用 `ScanBaseLaunchersForFamily` 补扫同版本其他已识别底座目录，并排除 Frosty 误候选。 |
| `ViewImage` 提示「Same image as earlier」 | 工具按内容哈希去重；不代表截图失败，可先 `md5sum` 或用 `bfl_ui.py shot` 刷新后再读。 |

---

## 6. 常用命令

```bash
# 编译（应始终 0 警告 0 错误）
cd "G:/BFL_Beta" && dotnet build src/BFL/BFL.csproj -c Release --nologo

# 启动窗口（长任务后台运行）
cd "G:/BFL_Beta" && dotnet run --project src/BFL/BFL.csproj -c Release --no-build

# 检查进程与仓库
tasklist //FI "IMAGENAME eq BFL.exe"
git -C "G:/BFL_Beta" status --short

# 界面截图辅助脚本（若需要按坐标点击验证）
python "C:/Users/DaiFei/AppData/Local/Temp/bfl_ui.py" shot
python "C:/Users/DaiFei/AppData/Local/Temp/bfl_ui.py" click X Y

# BF1 真实统计库只读检查（绝不写入；注意是 BF1BOT_Alpha_Solo 下的 14MB 库）
python -c "import sqlite3; c=sqlite3.connect('file:D:/Steam/steamapps/common/Battlefield 1/BF1BOT_Alpha_Solo/bf1stats_v2.bin?mode=ro',uri=True); print(c.execute('select count(*),sum(kills) from rounds').fetchone())"
```

**工作日志**：更细的逐次提交与截图纠偏记录见
`C:\Users\DaiFei\WorkBuddy\2026-12-24-23-46-50\.workbuddy\memory\2026-12-25.md`（136 行，按时间线）。
