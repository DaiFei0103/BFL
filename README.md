# BFL

面向《战地 1》《战地 5》的通用桌面启动器与离线配装工具，当前版本 **0.3**，clean-room 自研实现，GPL-3.0-or-later。

BFL 不替代 BF1BOT / TONGA / 游戏本体，不做热注入底座，不解析编译 `.fbmod`，不分发游戏本体或第三方组件二进制。
BF5 配装的唯一真相源是 TONGA 的 LocalLoadouts 存档 `%LOCALAPPDATA%\Dispatch\TONGA\loadouts.json`（**不再**使用 `preset.txt` 热注入）。

## 主要功能（0.3）

- **A/B/C 交互与主题**：B 区全宽顶栏（`启动 / 修改器 / 联机 / 下载 / 设置`），A 区联动一级页签或二级标签，C 区内容区；Win11 圆角毛玻璃、三套预设主题、自定义取色与滴管。
- **版本管理与 BF5 离线启动**：注册表 + 常见目录只读扫描游戏与离线底座，支持正版/离线切换、启动参数、独立日志；轮询 `bfv` 进程状态并自动连接 TONGA 控制通道（`127.0.0.1:11790`），支持 `server` 开局/换图、地图轮换与 BF5 规则下发。
- **BF5 进入阵营与对局中换队（0.3 实机验收通过）**：
  - 下拉框随当前地图显示精确的攻防阵营名称（如硫磺岛：进攻方 - 美军 / 防守方 - 日军，共 30 张地图）。
  - 没进图即可预选阵营，点「开局 / 换图」前自动把偏好写入插件桥接文件，进图后由 `Tonga-Loadout` Lua 插件调用 `ServerPlayer:SetTeam` 自动分队并锁定，选「默认」即恢复游戏原生换边规则。
  - 只负责换队，绝不擅自修改地图；对局中也可点「对局中换到另一方」立即换队。原理见 [docs/team-switch-bridge.md](docs/team-switch-bridge.md)。
- **BF5 步兵与载具档案（读写 `loadouts.json`）**：
  - 步兵：主武器换枪、整枪/分部位皮肤、瞄具与准星、副武器/配备 1/配备 2/手雷/近战、士兵角色与精英英雄写回 `loadouts.json` 并回读显示。
  - 步兵武器专长：4 层专长树真实回显游戏存档与保存写回（`talents` = `slot: Tier(0..3)` + `UnlockGuid` 的 bytes_le hex，已实机验证百式 4/4 生效）。
  - 载具：涂装 / 车体装饰 / 炮塔装饰（`appearance` slot 0/1/2）与 6 层载具专长（`slot: Tier(0..5)` + `U_VEH_*`/`MU_VEH_*` 实例 GUID bytes_le）读写；多子型号按各自 `*_Customization_Asset` 条目处理。
  - 安全保护：游戏运行中拒写、写前自动备份到 `<BFL根>\BF5\Loadout\Backups`、`JsonNode` 原地修改保留未知字段、临时文件原子替换。
  - 格式细节见 [docs/loadouts-json.md](docs/loadouts-json.md)。
- **用户信息五分区**：`玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩`，按「版本选择」分流，BF1 与 BF5 数据绝不混用。
  - BF1：以 `mode=ro` 只读打开 BF1BOT 的 `bf1stats_v2.bin`（SQLite）展示真实战绩，绝不写文件。
  - BF2042：仅占位展示，不做业务。
- **Mod 管理**：战地 1 为 BFL 自有模组管理（导入 `.fbmod` 到独立模组库 `<BFL目录>\BF1\Mods`（配置在 `<BFL目录>\BF1\config.json`，首次运行自动迁移旧位置）、解析 Frosty v5 资源表做哈希级冲突比对、BFL 独立构建器生成 `ModData\BFL`、原子替换与 `.bfl-previous` 上一版回退，单人启动自动带 `-dataPath "ModData/BFL"`；构建所需官方 Frosty 1.0.6.3 组件按 SHA-256 校验后解压到本机 `%LOCALAPPDATA%\BFL\ModTools` 临时目录使用，仓库与发布目录不含第三方 DLL）。战地 5 沿用原模组路径登记与备份。

## 环境要求

- Windows 10/11，.NET 9 SDK（含「.NET 桌面开发」工作负载），运行时依赖框架依赖（`Microsoft.WindowsDesktop.App 9`）。
- BF5 使用 TONGA 离线底座时：需要 Dispatch / TONGA **1.0.3+**（`loadouts.json` `version: 3`）。
- 「离线连队」官方资料与图标：首次由 BFL 内置脚本从玩家本机正版 BF5 只读提取，需 Frosty SDK（缺失时 BFL 自动下载官方开源 FrostyModManager 并建立 `bfv.cache`）与 Python 3.10+（缺失时自动下载官方嵌入式 Python 到本地 `BF5/OfflineCompany/runtime/`）。所有第三方组件均由 BFL 按官方 URL 下载到本地运行目录，仓库内不分发第三方二进制。

## 构建、运行与发布

仓库根目录提供解决方案文件 `BFL.sln`：

```bash
dotnet build BFL.sln -c Release
dotnet run --project src/BFL/BFL.csproj -c Release
```

发布给用户日常使用的单文件（**必须用框架依赖 `--self-contained false`，不要改成 `true`**）：

```bash
dotnet publish src/BFL/BFL.csproj -c Release -r win-x64 --self-contained false \
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o <输出目录>
```

产物约 19 MB（含内嵌的配装对照种子表；若得到约 174 MB 说明误用了 `--self-contained true`）。覆盖正在运行的 `BFL.exe` 前请先结束 `BFL.exe` 进程。

### Windows 安装向导包（Inno Setup）

普通用户可直接到 [Releases](https://github.com/DaiFei0103/BFL/releases) 下载 `BFL-Setup-0.4.0.exe` 安装：支持中文向导、自定义安装目录、自动创建 `BF1`/`BF5`/`BF2042`/`Logs` 子目录、开始菜单/桌面快捷方式、卸载程序入口，并在未检测到 .NET 9 桌面运行时的时候提供官方下载入口。

自行从源码构建安装包（需先安装 Inno Setup 6）：

```powershell
powershell -ExecutionPolicy Bypass -File installer\build.ps1
```

产物位于 `installer/Output/`（不入库）。

- 版本号统一维护在 `src/BFL/BFL.csproj` 的 `<Version>`（0.3 对应 `0.3.0`），「设置 → 关于」自动读取并显示 `主版本.次版本`。

## 目录结构与分发说明

| 路径 | 说明 | 是否入库 |
|---|---|---|
| `BFL.sln`、`src/BFL/BFL.csproj` | 解决方案与 WPF 项目文件 | 是 |
| `src/BFL/Services`、`Models`、`Views` | 全部自研 C# / XAML 源码 | 是 |
| `src/BFL/Resources/OfflineCompany/` | 内置 `Tonga-Loadout` 插件脚本（`plugin.json`、`init.lua`、`Catalog.lua`）、首次提取脚本（PowerShell / Python）与种子对照表 | 是（随程序集内嵌） |
| `BF5/OfflineCompany/`（BFL 根目录下） | 离线连队运行时目录：从玩家本机 BF5 提取的官方资料/图标、`state_cache.json`、`state/` 快照，以及对照表 | 否（`.gitignore`） |
| `BF1/`（BFL 根目录下） | BF1 模组原件库（`Mods/`）、模组方案（`config.json`、`Backups/`）与 AI 人机调校配置/名单/预设（`AI/`） | 否（`.gitignore`） |
| `BF5/Loadout/`（BFL 根目录下） | BF5 装备与外观资产：`weapon_appearance.json`、`game_loadout_map.json`、写前备份 `Backups/` | 否（`.gitignore`） |
| `Logs/` | 运行日志（`launch-*.log`、`bf5bot-*.log`、`bf5-team-switch.log` 等；非仓库运行态退回 `%LOCALAPPDATA%\BFL\Logs`） | 否 |
| `BFL.exe`（仓库根） | 本地发布出的单文件可执行程序 | 否 |
| `%LOCALAPPDATA%\BFL\` | 全局档案（`profiles.json`）、主题、头像等跨游戏设置与构建工具缓存（`ModTools/`） | 用户本机数据 |

### 新克隆仓库为什么不会缺文件

1. **配装对照表**：`loadout_guid_index.txt`、`loadout_map_final.json`、`loadout_sight_values.json`、`loadout_weapon_catalog.json`、`vehicle_appearance_catalog.json`、`weapon_sight_catalog.json` 这 6 张表是**纯资产路径 ↔ GUID/编号的文本元数据**（不含游戏代码、模型、贴图），明文保存在 `src/BFL/Resources/OfflineCompany/LoadoutTables/` 并内嵌进 BFL。运行时 `LoadoutTableResources.EnsureAvailable()` 检查 `BF5/OfflineCompany/`：**只在文件缺失时释放，绝不覆盖本地已有文件**。因此任何人从 GitHub 克隆源码或直接拿走发布的 `BFL.exe`，都能开箱获得完整的 GUID 读写能力。
2. **兵种/武器/载具目录与图标**：`state_cache.json`（含 `specTree` 专长树 `unlockGuid`）与 `official_db.json`、`assets/` 由内置提取脚本从本机正版游戏自动生成（`OfflineCompanySetupService`），或回退读取 `state_cache.lastgood.json` 缓存。
3. **载具专长 token → hex**：`vehicle_talent_guids.json`（470 条映射）与 `Tonga-Loadout` 插件三个文件均已内嵌进 BFL 程序集，不依赖外部目录。

## 开发与协作规范

- 一次完成一块明确的功能并做**游戏内实机验收**；不猜资产格式、不编造 GUID 或编号；任何写回逻辑在自验时一律用 `loadoutsPathOverride` 指向临时副本，绝不拿玩家真实 `loadouts.json` 试错。

## 许可

GPL-3.0-or-later，详见 [LICENSE](LICENSE)。
