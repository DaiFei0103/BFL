# BF5 进入阵营 / 换队：Lua `SetTeam` 桥接机制

> 状态：0.3 已实机验收通过。核心代码 `Services/Bf5TeamService.cs`、`Views/LaunchPage.xaml.cs`、`Services/Bf5Session.cs` 与 `Resources/OfflineCompany/Tonga-Loadout/Server/init.lua`。

## 1. 为什么不用 TONGA 原生 RCON `switchteam`

- RCON `switchteam`（`{"command":"switchteam","m_Player":...}`）在 `Tonga.dll` 中只是把玩家名推入内存队列 `[obj+0x368]`，依赖 Frostbite 事件总线哈希 `0x44892c23` 触发消费函数 `0x180084d80`。
- 实测 BFL 通过长连接连续 8 次发送成功、RCON 通道正常，但 TONGA 日志零换队、零回执、零 `assigned to team #N` —— 该消费事件在离线环境不触发。
- 游戏原生特性是「同一张图第二次开局自动换边」，靠它凑效果既慢又蠢，用户明确不接受。
- 正解：`Tonga.dll` 的 Luau 绑定 **`ServerPlayer:SetTeam(teamId)`**（绑定函数 `0x180176360`）直接调用底层换队挂钩 `0x180095e80`：组包广播 `switchteam`、写日志 `Player "<名字>" assigned to team #<N>`、调用游戏底层换队函数指针 `[0x180748f58]`，且**可指定队伍 1 或 2**（不像 RCON 只能盲目翻转）。

因此 BFL **完全废弃** RCON `SendSwitchTeamAsync`（相关死方法已删除），改为「BFL 写文本桥接文件 → 服务器主线程 Lua 插件读取并调 `pl:SetTeam`」。`DispatchRconClient` 中保留的 `case "switchteam":` 仅用于接收服务器下发的换队广播通知（11790 推送 `m_Name` / `m_TeamId`），供 BFL 监控确认用。

## 2. 桥接文件协议

位置：游戏 `plugins\Tonga-Loadout\data\`（`OfflineCompanyPaths.ResolvePluginDataDir()`）。

| 文件 | 格式 | 生命周期与行为 |
|---|---|---|
| `bfl_team_pref.txt` | `1\|<队伍1或2>\|<玩家名>`（玩家名可为空，空则匹配真人） | **持久偏好**。只要玩家当前 `teamId` 为 1 或 2 且不等于目标队伍，就调 `pl:SetTeam(目标队伍)`，进图后被分到对面也会在约 0.4 秒内拉回。选「跟随地图默认（default）」时 BFL 删除此文件，恢复游戏原生分队/换边规则。 |
| `bfl_team_once.txt` | `<玩家名>\|<队伍1或2>` | **单次请求**。插件读到后先删除文件再执行一次换队，不锁死后续换队。供「对局中换到另一方」在未开启持久锁定的情况下使用。 |

插件执行侧（`init.lua`）：
- 入口在 `Events:Subscribe("UpdateManager:Update", ...)` 中过滤 `pass == UpdatePass.UpdatePass_PreSim` 后调用 `tickBflTeamControl(dt)`，内部计时 **0.4 秒**轮询一次。
- 玩家匹配 `bflMatchPlayer(pl, playerName)`：指定了名字则按 `name:lower() == playerName:lower()` 匹配，否则匹配任意真人（`isHuman`）。
- 每次实际调用 `pl:SetTeam` 用 `pcall` 保护，并向 `data\sync_log.txt` 写一行日志：`bflTeam pref: <名字> -> team <N>` 或 `bflTeam once: ...`。
- **Lua 变量上限注意**：`init.lua` 顶层 `local` 变量当前约 148 个，Luau/Lua 单函数（主 chunk）上限为 200。以后往 `init.lua` 顶层加新 `local` 时注意不要超限，新增的局部工具函数内的 `local` 不受此限。

## 3. BFL 侧调用流程

- **地图下拉变化**：只更新 `FactionBox` 下拉选项为 `进攻方 - <阵营>` / `防守方 - <阵营>`（来自 `Bf5TeamService.MapFactions` 30 张地图官方关卡 `VeniceGameplayLevelDescriptionComponent` 的 `DefaultTeam1/2Faction`；火风暴 HALVØY 为混战显示「队伍 1 / 队伍 2」），**绝不改地图**。
- **下拉框选中阵营（`FactionBox_SelectionChanged`）**：立即按当前 `FactionPreference` 写或删 `bfl_team_pref.txt`，实现「没进图就把阵营选好」。若玩家已在图内且阵营不符，约 0.4 秒内被插件拉回目标队伍。
- **点击「开局 / 换图」（`SendServer_Click`）**：在 `await Bf5Session.SendServerAsync(config)` **之前**先写入目标阵营偏好文件，随后可启动 `Bf5TeamService.StartAutoEnsureTeam(...)` 做最多 120 秒的后台监控确认并给用户状态提示。
- **对局中点「对局中换到另一方」（`SwitchLocalPlayerNowAsync`）**：
  - 若已有持久锁定 `bfl_team_pref.txt`（首段为 `1|`），直接翻转锁定目标队伍并更新玩家名；
  - 否则写单次 `bfl_team_once.txt`；
  - 随后轮询最多 10 秒，依据 `GetCurrentTeam`（11790 广播缓存 + TONGA 日志 `Player "..." assigned to team #N` 或 `[Tonga-Bots] human <name> joining/has loaded in (team N)`）确认结果。
- **插件就绪检查（`EnsureTeamPluginReady`）**：写入前确保游戏 `plugins\Tonga-Loadout\Server\init.lua` 包含标记 `BFL_TEAM_PREF_FILE`（不含则从程序集内嵌资源释放覆盖 `init.lua`），确保 `Catalog.lua` 存在且 `plugins\modlist.txt` 启用了 `Tonga-Loadout`。
  - 注意：若开发者后续修改了 `init.lua` 桥接逻辑但保留同一标记字符串，`EnsureTeamPluginReady` 不会因标记存在而覆盖游戏内旧脚本——交付时应在关游戏状态下把内嵌新版 `init.lua` 同步到游戏目录（或用 `OfflineCompanyPaths.InstallBundledPlugin` / `PrepareAsync` 更新，它会逐字节比对差异并覆盖）。

## 4. 排障与日志

- BFL 诊断日志：`<BFL根目录>\Logs\bf5-team-switch.log`（非仓库运行态在 `%LOCALAPPDATA%\BFL\Logs\`）——记录每次偏好文件写入内容、手动换队请求、收到的 11790 广播、监控结论。
- 插件执行日志：`<游戏目录>\plugins\Tonga-Loadout\data\sync_log.txt` —— 搜索 `bflTeam` 查看 `SetTeam` 是否被插件实际调用及是否报错。
- TONGA 服务器日志：`%LOCALAPPDATA%\Dispatch\TONGA\logs\*-TONGA.log` —— 搜索 `assigned to team #` 确认底层换队生效时间戳（注意区分 `Tonga-Bots` 进图自动分队写入的旧 `#1`/`#2` 与新发生的换队记录）。
- 常见假象：刚进图看到是默认队，0.4 秒后才被拉回目标队——若玩家秒进部署画面，在分配合适队伍后无需再动；若日志里完全无 `bflTeam`，先检查 `bfl_team_pref.txt` 是否写入成功、`modlist.txt` 是否启用插件、以及是否重开过地图让新 `init.lua` 加载（Lua 脚本在地图/服务器启动时加载，对局中替换文件不会热重载脚本本体，需重开一次图生效）。
