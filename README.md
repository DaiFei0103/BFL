# BFL

面向《战地 1》《战地 5》的通用桌面启动器，当前版本 **0.1**，clean-room 从零重构，GPL-3.0-or-later。
只沿用旧 BFL 的 A/B/C 排版，不替代 BF1BOT / Tonga / 游戏本体，不热注入，不做 `.fbmod` 解析与 Frosty 编译，不下载分发第三方组件。

## 功能现状

- **A/B/C 交互与主题**：B 区全宽顶栏 52px（`启动 / 修改器 / 联机 / 下载 / 设置`），A 区按一级页签联动切换默认主界面或二级标签，C 区承载页面内容；Win11 原生圆角、毛玻璃与三套预设主题（默认蓝 / 黑白金 / 暗夜），支持自定义取色与滴管。
- **版本管理与启动**：注册表 + 常见目录只读扫描游戏与底座、PE MZ 校验、底座指纹识别；支持正版 / 离线切换、启动参数与工作目录、独立日志 `launch-*.log`。
  - **BF5 离线底座**：只读探测底座与候选启动程序（含自动检测、候选列表、启动参数、联动启动游戏），C 区首页状态卡支持启动 / 停止 / 打开日志 `bf5bot-*.log`；按路径防重复启动，`.bat/.cmd` 无法按路径追踪运行态时会提示登记 exe。
- **Mod 管理**：Frosty v5 模组方案、筛选排序、冲突预览、备份回滚与诊断；仅登记路径，不解析编译 `.fbmod`。
- **用户信息（固定五分区：玩家信息 / 步兵档案 / 载具档案 / 武器精通 / 功勋成绩）**，按「版本选择」当前版本分流，绝不串用数据：
  - **BF5**：只读解析 Tonga-Loadout 的 `preset.txt` / `mastery.txt` / `status.txt` 与离线连队工作台数据；步兵配装编辑 + 原生涂装图标 + 4 层专长树、载具四列选择 + 三路线贝塞尔专长树、武器官方六维、基于真实字段的功勋派生统计。
    - Tonga 机制：**热重载 + 双向互通 + 冲突保护，不热注入**。`preset.txt` 为唯一真相源（载具出击另写 `veh_deploy.txt`），BFL 只原子写该文件，不写 `sync_trigger.txt`；Tonga 1.25s 轮询生效，BFL 1.2s 反向读取游戏内 `!gun` 改动；有草稿弹冲突确认，保存前做基线校验。
  - **BF1**：以 `mode=ro` 只读打开 BF1BOT 的 `bf1stats_v2.bin`（SQLite），优先选取游戏目录及一层子目录中数据最完整的库（如 `BF1BOT_Alpha_Solo`）；五分区分别呈现真实账户与回合汇总、四兵种与武器类别得分、载具得分 / 击杀 / 摧毁、原生武器代码击杀与爆头榜、8 项真实维度成绩与 `awards` 嘉奖记录。原生代码不做臆造翻译，说明与来源统一挂 ToolTip。
  - **头像**：按「版本 + 活体玩家 ID」分别保存，仅记录图片路径，不复制游戏文件。
- **BF4**：仅展示占位，不做业务。

## 存档边界

- 仓库只含自研源码与文档，不含任何游戏本体、bot 底座、第三方 DLL / 语言包 / 修改器载荷或内嵌二进制；工作台、游戏与存档数据一律运行时只读探测（BF5 配装保存与 BF1 统计读取除外，BF1 严格只读）。
- 持久化配置位于 `%LOCALAPPDATA%\BFL\`：`theme.json`、`profiles.json`、`mods.json`、`avatar.json`、`base-identity.json`、`background.png`、`LoadoutBackups\`、`SkinIcons\`、`Logs\launch-*.log`、`Logs\bf5bot-*.log`。

## 构建与运行

需要 .NET 9 SDK 与 Windows 桌面工作负载：

```bash
dotnet build src/BFL/BFL.csproj -c Release
dotnet run --project src/BFL/BFL.csproj -c Release --no-build
```

版本号在 `src/BFL/BFL.csproj` 的 `<Version>` 中统一维护，「设置 → 关于」自动读取。

## 许可

GPL-3.0-or-later，详见 [LICENSE](LICENSE)。
