# 手机连接

用手机控制 OK-Manager：装 App，或者直接用浏览器打开电脑的网址。界面都来自另一个项目 [OK脚本手机助理（OK-Mobile）](https://github.com/HouV001/ok-mobile)，这里说明电脑端。两者之间的约定和安全措施见 [OK-Mobile 的 PROTOCOL.md](https://github.com/HouV001/ok-mobile/blob/main/docs/PROTOCOL.md)。

默认关闭。在「设置 → 手机连接」里打开后，只在这台电脑的 Tailscale 地址上监听。

和官方版相比，电脑上还有一处不同：队列和计划里的任务跑完会关闭游戏，接下来还是同一个游戏时不关。可以在电脑的「任务计划」页或手机上关掉。

另外有约 240 行代码和手机连接无关，是对 OK-Manager 项目适配的补充：

- OK 系列的任务失败时，会记下原因，不再当作完成。
- OK 系列的项目找不到游戏时，把 Windows 记录的游戏位置写进它的配置。
- 读取 OK-WW 和 ok-sp（Xicheng-Z）的任务清单，并识别 ok-sp 的失败提示。

## 安装

1. 打开[下载页面](https://github.com/HouV001/ok-manager/releases/latest)，下载 `-setup.exe` 结尾的安装包，运行它。
2. 它没有代码签名，Windows 可能会提示「Windows 已保护你的电脑」。确认是从上面的页面下载的，再点「更多信息」→「仍要运行」。开着「智能应用控制」的电脑会直接拦下它，用不了这个版本。
3. 在「设置」里打开「手机连接」。安卓手机可以安装 OK-Mobile，iPhone、平板和别的电脑用浏览器打开那里的网址，再填上配对码。手机和电脑都要先装好 [Tailscale](https://github.com/HouV001/ok-mobile#tailscale-怎么用)。

- 已经装了官方版的，会装到原来的文件夹，项目和设置都保留。想换回官方版，再运行一次官方的安装包。
- 以后在「关于」页里更新，更新只来自这个分支。那里也写着现在是哪一版：`v0.1.66-phone.3` 的前半是所基于的官方版本，后半是这个分支的第几版。
- 不想安装的，可以下载 `-full.zip`，解压后运行 `ScriptManager.App.exe`。
- 安装包由 GitHub 从这里的源代码编译，过程见 [Phone release](https://github.com/HouV001/ok-manager/actions/workflows/phone-release.yml)。校验值在 `SHA256SUMS.txt` 里。

## 自己编译

需要 64 位 Windows 10 或 Windows 11、Git 和 [.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
git clone https://github.com/HouV001/ok-manager
cd ok-manager
powershell -ExecutionPolicy Bypass -File tools\build-release.ps1 -Stage Publish -SkipTests
```

编译好的程序在 `dist\publish` 文件夹里。把整个文件夹移到想放的地方，再运行里面的 `ScriptManager.App.exe`，项目和设置都会存在那里。

手机上的 App 从 [OK-Mobile 的下载页面](https://github.com/HouV001/ok-mobile/releases/latest)下载。

## 代码在哪

| 文件 | 内容 |
|---|---|
| `ScriptManager.App/Services/Phone/PhoneServer.cs` | 网络入口：配对、状态、操作 |
| `ScriptManager.App/Services/Phone/PhoneWeb.cs`、`DownloadPage.cs` | 给浏览器用的网页，App 的下载页 |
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
| `ScriptManager.Core/Services/OkScriptFailure.cs`、`OkScriptGamePath.cs`、`OkScriptTaskRegistry.cs`，以及 `OkScriptTaskService.cs` 的改动 | 和手机连接无关的项目适配，见上面的说明 |

配对的手机存在 `state.json` 的 `PhoneAccess` 里，只有密钥的哈希值。

## 网页和 App 从哪里来

编译时，会把旁边 `ok-mobile` 文件夹里的 `web` 和 `dist/ok-mobile.apk` 一起放进 `phone` 文件夹：前一个给浏览器直接用，后一个供手机下载。放在别处时，用 `-p:OkMobileDir=<文件夹>` 指定。没有时照样能编译，电脑的网址就只会带人去 OK-Mobile 的下载页面。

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

## 发布

1. 合并官方版的新版本，跑一遍测试。
2. 在 `Directory.Build.props` 里改版本，格式是 `官方版本-phone.N`，例如 `0.1.66-phone.1`。在两份更新日志顶部写上这一版。
3. 推送以后，在 GitHub 上手动运行 [Phone release](https://github.com/HouV001/ok-manager/actions/workflows/phone-release.yml)，填上要带的 OK-Mobile 版本。它会测试、打包，再在干净的 Windows 上真的装一遍。
4. 下载它做好的安装包，核对校验值，用自己的帐号发布，标签是 `v官方版本-phone.N`，说明里写上带的是哪一版 OK-Mobile。不要勾选预发布，否则「关于」页里看不到更新。

官方版的发布流程（`build.yml`、签名、Mirror酱）只属于官方版，这里不使用。
