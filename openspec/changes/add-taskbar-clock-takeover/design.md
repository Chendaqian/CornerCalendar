## Context

Win11（build 26300，本机 2880×1800 @200%）的任务栏由 explorer.exe 承载，时钟是 XAML 元素而非子窗口：`Shell_TrayWnd` 下的 `TrayNotifyWnd`/`ReBarWindow32` 都没有 `TrayClockWClass` 子窗口；UIA 树中时钟是 `SystemTray.OmniButton`，AutomationId `SystemTrayIcon`，可访问名形如 `时钟 11:14\n‎2026/‎12/‎10`，`BoundingRectangle` 为物理像素（如 2711,1704,137,96）。Win10 才存在 `TrayClockWClass` 子窗口。多显示器时每块任务栏各有一个时钟（副屏为 `Shell_SecondaryTrayWnd`），矩形按物理像素给出；本机双屏实测主屏时钟 `2631,1704–2848,1800`、副屏时钟 `6578,2090–6689,2158`、副屏任务栏 `2880,2088–6720,2160`（外接屏在右，主屏 2880×1800）。

目标：任务栏时钟显示应用自己的两行文本（时间+星期 / 公历日期+农历）；点击任一显示器时钟 → 在该显示器任务栏旁展开/收起本应用日历面板；其余行为（悬停提示、通知中心、控制中心）保持系统原生；不创建覆盖窗口（`AGENTS.md` 第 7 条），不修改任何系统文件。

## Decisions

### D0：文字接管走"格式化 API 挂钩"，不走 XAML 改写
先按最直白的思路做过一版 XAML 诊断（`InitializeXamlDiagnosticsEx` + TAP）：能拿到 `IVisualTreeService`、能枚举到 `TimeInnerTextBlock`，但在任务栏进程内创建或改写 XAML 元素会让 explorer 在注入后 10–20 秒内 AV 于 `Windows.UI.Xaml.dll+0x295d3f`；`IVisualTreeService::CreateInstance` 也不支持创建 `TextBlock`（返回 `E_UNEXPECTED`）。该路线已整段删除。

最终方案：任务栏时钟的字符串来自 `SystemTray.dll` 对 `GetTimeFormatEx`/`GetDateFormatEx` 的调用（短时间 `format == null, flags == 0x2/0x6`；短日期 `format == null, flags == DATE_SHORTDATE`）。挂钩这两个 API 并只替换这两种调用的返回值，系统自带的两个 TextBlock 就会显示任意两行文本 —— 不碰 XAML 树，实测稳定。要点：
- 调用方判定用 `RtlCaptureStackBackTrace` 逐帧比对 `SystemTray.dll` 基址，不依赖模块内偏移（`_ReturnAddress()` 在跳板里取不到）。
- 挂钩用 IAT 改写 + 自带跳板，启动时遍历所有模块，之后每 3 秒补打一次，覆盖后加载的模块；卸载时还原 IAT。
- 共享内存 `Local\CornerCalendar.ClockTap` 用 seqlock（奇偶版本号）传递两行文本；宿主每秒推进 `version`，DLL 侧超过 5 秒未见变化即视为宿主退出并回退系统文本；宿主重启后 DLL 重新打开同名映射。
- 注入用 `LoadLibraryW` 远程线程（`ModuleInjector`），不需要任何系统级注入驱动。

### D1：点击用低层钩子吞掉，而不是让系统日历弹出
时钟区域内的左键点击如果放行，会弹出系统日历浮窗（`ShellExperienceHost`），与应用的日历面板冲突。用 `WH_MOUSE_LL` 在命中时钟矩形时返回 1 吞掉点击，是唯一不改系统、失败最坏也只是"点了没反应"的做法；文字接管见 D0，两者互不依赖（任一项关闭另一项仍可用）。

代价：系统日历浮窗不再从任务栏时钟出现（应用自己的面板代替它）。这是本次接受的取舍。

### D2：钩子用 WH_MOUSE_LL，而不是 WH_MOUSE 或 UIA 事件
`WH_MOUSE` 需要目标线程在自身进程；UIA 焦点/调用事件无法拦截默认行为。低层钩子在全局生效但只在命中时钟矩形时返回 1，其余事件原样放行。钩子回调必须极快：只做矩形判断，命中后 `Dispatcher.BeginInvoke` 异步切换面板，避免拖慢全局输入。

### D3：定位优先 UIA，几何兜底
UIA 一次枚举整棵任务栏子树约 28ms（本机实测），但钩子回调里绝不能跑 UIA。因此定位结果缓存（寿命 15 秒，每 3 秒刷新一次）：钩子只读缓存；缓存过期时放行本次点击并后台刷新（`TaskbarClockHelper.RefreshInBackground`），最多牺牲第一次点击。缓存键包含 explorer 进程号，explorer 重启后自动失效。

UIA 失败时回退：`TrayClockWClass` 子窗口（Win10）→ 任务栏几何估算（时钟贴通知中心左侧，宽约高度的 1.6 倍）→ 放弃接管（不误吞其它点击）。

### D4：接管所有显示器
每块任务栏各有一个时钟：主显示器是 `Shell_TrayWnd`，其余显示器是 `Shell_SecondaryTrayWnd`。`TaskbarClockHelper` 用 UIA 逐个定位（按任务栏窗口所在显示器配对），命中后把该时钟所属显示器传给面板；`WindowPositionHelper` 用物理像素 `SetWindowPos` 把面板放到该显示器任务栏上方，因此副屏点击也在副屏展开。

### D5：设置默认开启 + 热应用
默认开启符合"点时钟看日历"的直觉；设置窗口保存后调用 `App.ApplyTaskbarClockSettings()` 立即装卸钩子。钩子安装失败（例如被安全软件拦截）时置 `Enabled=false` 并记录调试日志，不崩溃、不影响托盘与面板。

### D6：DPI 与坐标
钩子回调里的坐标是物理像素；`GetWindowRect`/`GetMonitorInfo` 在本进程 DPI 感知下可能返回逻辑值。定位时用 `SetThreadDpiAwarenessContext(-4)`（PER_MONITOR_AWARE_V2）包住读取，保证与 UIA 的物理像素一致；命中判定不做额外缩放。

### D7：Windows 10 子类化 TrayClockWClass 自绘
Windows 10（build < 22000）没有 `SystemTray.dll`，它的时钟是 explorer 自己绘制的 `TrayClockWClass` 子窗口（父窗口 `TrayNotifyWnd`），系统给它的列宽固定。因此 Win10 分支不走格式化 API 挂钩，而是定位主任务栏与 `Shell_SecondaryTrayWnd` 下的 `TrayClockWClass`，用 `SetWindowLongPtrW(GWLP_WNDPROC)` 子类化：`WM_PAINT` 先调用原窗口过程（保留原生背景、深浅色、强调色），再从画好的客户区空白处取一个像素作为背景色，整块重绘并 `DrawTextW` 两行共享内存文本；`WM_TIMER` 每秒重绘并重新测量宽度；宽度按 DPI 与文本宽度做右侧锚定调整（以原宽为下限、原宽 + 120 DIP 为上限），避免农历行被裁剪，又不无限遮挡托盘图标。关闭接管、宿主失联时恢复原生绘制与原宽度，explorer 重启或显式卸载时子类化随进程消失。Win11 的格式化挂钩路径保持不变。

## Risks / Trade-offs

- 钩子被第三方安全软件拦截 → 点击走系统默认，功能静默失效（已 try/catch + 日志）。
- UIA 在 explorer 卡顿时超时 → 15 秒寿命缓存（每 3 秒刷新）+ 后台刷新 + 几何兜底，最坏漏一次点击。
- 多显示器、任务栏在顶部/侧边 → 几何兜底按各任务栏实际矩形推算，命中判定与面板定位都用物理像素，不误吞。
- 吞掉点击后系统日历不再弹出 → 属于预期行为，设置里可关闭。

## Migration

无数据迁移。旧 `settings.json` 没有 `TaskbarClockTakeover` 字段时反序列化保持默认 `true`。
