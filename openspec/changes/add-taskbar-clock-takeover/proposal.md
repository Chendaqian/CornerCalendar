## Why

用户希望"点任务栏时钟就打开日历"，并且时钟文字本身显示成"14:09:28 周四 / 12月10日 冬月初二"这样的两行。仓库历史上两次尝试效果都不好：`TaskbarClockWindow` 在任务栏上覆盖绘制时间窗口，需要枚举原生窗口、隐藏系统时钟、屏幕取色、全屏检测，跨 Windows 版本极不稳定；`SystemCalendarInterceptor` 用 WinEvent 钩子把系统日历弹出层（ShellExperienceHost flyout）强制隐藏，既脆弱又打断通知中心。两者都已删除，且 `AGENTS.md` 明确规定不得创建任务栏时间覆盖窗口。

Win11（26300）的任务栏时钟由 explorer 进程内的 XAML 元素（`SystemTray.dll` 的 `TimeInnerTextBlock`/`DateInnerTextBlock`）绘制，不存在可子类化的 `TrayClockWClass` 窗口。本变更用两个小切口：①注入一个很小的原生 DLL（`ClockTap.dll`），挂钩任务栏取时间/日期字符串所用的 `GetTimeFormatEx`/`GetDateFormatEx`，只把"系统托盘请求短时间/短日期"的返回值换成共享内存里的两行文本，其余调用一律放行；②用 `WH_MOUSE_LL` 吞掉落在时钟区域内的左键点击并切换本应用日历面板。系统自己的 TextBlock 继续负责布局与绘制，因此文字风格、DPI、悬停提示、通知中心与其它显示器都不受影响。

## What Changes

- 新增 `TaskbarClockHelper`：用 UI Automation 定位各显示器任务栏时钟区域（Win11 认 `SystemTray.OmniButton` + AutomationId `SystemTrayIcon` 且可访问名包含时间，回退旧式 `TrayClockWClass` 子窗口，再回退任务栏几何估算），结果缓存 15 秒并按 explorer 进程号失效。
- 新增 `TaskbarClockClickInterceptor`：`WH_MOUSE_LL` 低层鼠标钩子，命中时钟区域的 `WM_LBUTTONDOWN` 时返回 1 吞掉并异步触发 `ClockClicked`，同时吞掉配对的 `WM_LBUTTONUP`/双击，避免系统日历弹出。
- 新增 `TaskbarClockService`：组合定位缓存刷新（3 秒 `DispatcherTimer` 刷新 UIA 缓存，寿命同 3 秒）、注入与文本发布、explorer 重启自愈、钩子开关与设置热应用。
- 新增设置项 `TaskbarClockTakeover`（默认 `true`）；设置窗口"常规"分类新增"点击任务栏时钟打开日历"开关与说明；设置保存后热应用，无需重启。
- `App` 启动时创建服务，`ClockClicked` 复用既有 `TogglePopup()`（面板已显示则收起）；`OnExit` 释放钩子。
- 新增原生插件 `src/TaskbarClockHook`（`ClockTap.cpp`，x64 / 静态 CRT）：注入 explorer 后遍历各模块 IAT 挂钩 `GetTimeFormatEx`/`GetDateFormatEx`，仅当调用方位于 `SystemTray.dll` 且请求短时间/短日期时返回共享内存文本；每 3 秒补打一次覆盖后加载模块，5 秒收不到宿主心跳即回退系统文本。
- 新增 `TaskbarClockTextComposer`/`TaskbarClockTextBuffer`（组装两行文本、写共享内存 `Local\CornerCalendar.ClockTap`）与 `ModuleInjector`（`LoadLibraryW` 远程线程注入）。
- 不创建覆盖窗口、不修改任何系统文件；系统日历弹出层不再出现，是因为时钟点击已被接管。
- 更新 `AGENTS.md` 关键行为约定与退出检查项。

## Capabilities

### New Capabilities

- `taskbar-clock-takeover`: 各显示器任务栏时钟左键点击接管（面板定位到被点击显示器）——时钟区域定位与缓存、低层鼠标钩子命中判定与点击吞噬、面板切换、设置开关与热应用、钩子释放；以及任务栏时钟文字接管——原生 DLL 注入、格式化 API 挂钩、两行文本与共享内存、宿主心跳回退。

### Modified Capabilities

无（仓库尚无基线 specs，本变更全部为新增能力）。

## Impact

- `Core/Helpers`：新增 `ScreenRect`（物理像素矩形与命中判断）、`TaskbarClockHelper`（P/Invoke + UIA 定位链）、`TaskbarClockClickInterceptor`（鼠标钩子）。
- `Core/Services`：新增 `TaskbarClockService`、`TaskbarClockTextComposer`、`TaskbarClockTextBuffer`；`AppSettings` 新增任务栏时钟相关设置，`Resources/default-settings.json` 同步默认值。
- `src/TaskbarClockHook`：新增 `ClockTap.cpp`/`ClockTap.def`/`ClockTextShared.h` 与 `scripts/build-taskbar-clock-hook.ps1`，产物 `ClockTap.dll` 随应用输出并被注入 explorer。
- `App.xaml.cs`：启动/退出接线，新增 `ApplyTaskbarClockSettings()` 静态热应用入口。
- `Views/SettingsWindow.xaml(.cs)`：常规分类新增开关与说明，加载/保存/恢复默认值同步。
- 测试：新增 `TaskbarClockHelperTests`（矩形命中与内缩、UIA 矩形取整、时钟文案识别、文本组装、设置默认值与序列化）。
- 文档：`AGENTS.md` 交付检查、关键行为约定第 8 条、退出检查项同步更新。

## 不在本次范围

