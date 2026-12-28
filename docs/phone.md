# 手机连接

用手机控制 OK-Manager。App 是另一个项目 [OK脚本手机助理（OK-Mobile）](https://github.com/HouV001/ok-mobile)，这里说明电脑端。两者之间的约定和安全措施见 [OK-Mobile 的 PROTOCOL.md](https://github.com/HouV001/ok-mobile/blob/main/docs/PROTOCOL.md)。

默认关闭。在「设置 → 手机连接」里打开后，只在这台电脑的 Tailscale 地址上监听。

和官方版相比，电脑上也有两处不同：

- 队列和计划里的任务跑完会关闭游戏，接下来还是同一个游戏时不关。可以在电脑的「任务计划」页或手机上关掉。
- OK 系列的任务失败时，会记下原因，不再当作完成。

## 自己编译

需要 64 位 Windows 10 或 Windows 11、Git 和 [.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
git clone https://github.com/HouV001/ok-manager
cd ok-manager
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Stage Publish -SkipTests
```

编译好的程序在 `dist\publish` 文件夹里。把整个文件夹移到想放的地方，再运行里面的 `ScriptManager.App.exe`，项目和设置都会存在那里。

- 编译出来的程序没有代码签名，Windows 可能会提示风险；开着「智能应用控制」时打不开。官方版的签名只用于官方版。
- 不要在「关于」页里更新，那会换成没有手机连接的官方版。要更新时，运行 `git pull`，再编译一次。
- 手机上的 App 从 [OK-Mobile 的下载页面](https://github.com/HouV001/ok-mobile/releases/latest)下载。

## 代码在哪

| 文件 | 内容 |
|---|---|
| `ScriptManager.App/Services/Phone/PhoneServer.cs` | 网络入口，以及手机浏览器看到的下载页 |
| `ScriptManager.App/Services/Phone/PhoneBridge.cs` | 有手机在等时反复读取状态，变了就发出去 |
| `ScriptManager.App/Services/Phone/PhoneAccessService.cs` | 跟着 Tailscale 的地址开关服务 |
| `ScriptManager.App/ViewModels/MainViewModel.Phone.cs`、`…PhoneProjects.cs`、`…PhonePlans.cs` | 手机能看到什么、能做什么，都走界面按钮用的入口 |
| `ScriptManager.App/Views/PhoneAccessView.axaml` | 设置页里的「手机连接」卡片 |
| `ScriptManager.Core/Services/Phone/` | 配对码、密钥，判断 Tailscale 地址 |
| `ScriptManager.App/ViewModels/MainViewModel.Games.cs` | 哪些游戏开着，关闭游戏，队列里每个项目跑完后关闭 |
| `ScriptManager.Core/Services/GameHandover.cs` | 接下来的任务还玩同一个游戏吗，决定中间关不关 |
| `ScriptManager.Core/Services/GameCatalog.cs` | 游戏的名字和进程，哪些游戏在手机上一直显示在最上面（`Featured`） |
| `ScriptManager.Win32/GameProcesses.cs` | 找到并结束游戏进程 |
| `ScriptManager.Core/Services/RunnerAbstractions.cs` 的 `TerminateScriptAsync` | 只结束脚本的进程，留下游戏；主桌面和子会话都用它 |
| `ScriptManager.Core/Services/OkScriptSettingsService.cs`、`Resources/okscript_settings.py` | OK 系列的任务设置 |
| `ScriptManager.Core/Services/BetterGiSettings.cs` | BetterGI 一条龙的设置 |

配对的手机存在 `state.json` 的 `PhoneAccess` 里，只有密钥的哈希值。

## 让手机从电脑下载 App

编译时，把旁边 `ok-mobile` 文件夹里的 `dist/ok-mobile.apk` 一起放进 `phone` 文件夹，手机就能从电脑下载。放在别处时，用 `-p:OkMobileDir=<文件夹>` 指定；没有时照样能编译，只是不提供下载。

## 状态从哪里取

| 字段 | 来源 |
|---|---|
| `queue.state` / `canStart` / `canStop` / `text` | `QueueViewModel` 的 `IsStopping`、`IsQueueRunning` / `CanStartQueue` / `CanStopQueue` / `QueueStatusText` |
| `queue.label` / `batch` | `ScheduledRunLabel` / 本次运行包含的项目，来自 `RunQueueAsync` 的 `scheduledIds` 或队列 |
| `queue.plans` / `items` | 正在跑的计划 / 本次运行的每个任务和它的状态，来自 `_activeFlows` 和还没存盘的记录 |
| `projects` 的顺序 | `ScriptsViewModel.Scripts` |
| `title` / `subtitle` | `ScriptItemViewModel.CardTitle` / 名称中括号里的部分 |
| `inQueue` / `runState` / `queueStatus` | `IsInQueue` / `RunState` / `QueueStatus` |
| `message` | `StatusMessage`，内容是「就绪」时发 `null` |
| `target` / `task` / `taskKey` / `canPickTask` | `TargetSummaryText` / 所选任务的名称 / `RunTaskStateValue` / `ShowTaskPicker` |
| `canEdit` / `canStop` | `CanEditRunSettings` / `CanStop` |
| `canRun` | 和卡片上「运行任务」按钮的启用条件相同（`ScriptsView.axaml`） |
| `blocked` | 未安装、未选择模拟器等需要在电脑上处理的原因，没有则为 `null` |
| `hasScreen` / `screenAt` | 项目配置了 `gameWindow` 且开启了运行报告 / 最近一张截图的时间 |
| `tasks` | 项目被选用或今天跑过的任务：名称和今天的结果（`DailyResetSchedule.GetLatestItemPerTaskForDay`） |
| `game` / `runningTask` / `place` / `version` / `update` | 属于哪个游戏 / 这次跑的任务 / 主桌面还是子会话 / 已安装的版本 / 可以更新到的版本 |
| `keepsGame` | `GameHandover.CanKeepGame`：能不能在跑完后留着游戏 |
| `games` | `GameCatalog.Build` 按进程把项目归到游戏；`state` / `since` 来自正在运行的进程 |
| `installs` | 手机要求安装或更新的项目：进度、失败原因 |
| `schedule` | `SchedulingViewModel` 的 `DailyRunEnabled`、`Groups`，以及 `ScheduledRunPlanner.NextRun` |
| `options` | `SchedulingViewModel` 里关于自动开始、唤醒、跑完后的设置 |
| `power` | `PowerActions`、`SelectedPowerAction`、`PowerCountdownViewModel`；`note` 按 `GroupSchedulePlanner.AllowPower` 说明什么时候不会执行 |
| `today` / `runsRev` | `DailyResetSchedule.GetLogicalDate` / 记录有变化时加一 |

## 操作走哪里

| 操作 | 入口 |
|---|---|
| `startQueue` / `stopQueue` | `QueueVm.StartQueueCommand` / `StopQueueCommand` |
| `runProject` / `stopProject` | `RunQueueAsync` 的单独运行 / `StopScriptAsync`。手机上的停止先调用 `KeepGame`，只结束脚本。`closeGame` 说明跑完要不要关游戏 |
| `getScreen` | 运行报告的最新一张截图 |
| `setInQueue` / `moveProject` | `IsQueueEnabled` / `MoveProject`、`SaveProjectOrderAsync` |
| `getTasks` / `setTask` | `QueueTaskOptions`（三月七要先 `RefreshMarch7thTasksAsync`）/ `SelectedQueueTaskOption` |
| `setSchedule` / `setPlan` / `setTime` / `runPlan` | `SelectedAutoRunOption` / `ScheduleGroupViewModel.Enabled` / `PlanRowViewModel.Time`、`Enabled` / `RunPlanAsync` |
| `savePlan` / `removePlan` | `SchedulingViewModel.SavePlan`，整个计划一次保存 / `RemovePlan` |
| `setOption` | `SchedulingViewModel` 的对应属性 |
| `closeGame` / `closeGames` | 先停止正在跑它的项目（或队列），再 `GameProcesses.CloseAsync` |
| `getSettings` / `setSetting` | `OkScriptSettingsService` / `BetterGiSettings` |
| `setPlace` | `SelectedSessionModeOption` |
| `getCatalog` / `addProject` / `cancelInstall` | `AvailableProjects` / `ScriptsViewModel.AddFromCatalogAsync`，不弹窗口 / 取消下载 |
| `checkUpdate` / `updateProject` | `CheckUpdateAsync` / `InstallOrUpdateAsync` |
| `getLog` | 每个项目最近 400 行日志 |
| `setPower` / `cancelPower` | `SelectedPowerAction` / `PowerCountdownVm.CancelIfActive` |
| `getRuns` / `getRunPicture` | `RunHistoryStoreService.Load` / 该次报告里最后一张截图 |
