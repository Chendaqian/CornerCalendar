## 1. 基础设施

- [x] 1.1 新增 `Core/Helpers/ScreenRect.cs`：物理像素矩形 record struct，`FromBounds` 四舍五入、`Contains` 右下开区间、`Inflate`、`IntersectsWith`、`IsEmpty`；验证：`dotnet test` 中矩形用例全绿
- [x] 1.2 新增 `Core/Helpers/TaskbarClockHelper.cs`：UIA 定位链（`SystemTray.OmniButton`+`SystemTrayIcon` → `TrayClockWClass` → 任务栏几何）、15 秒寿命缓存（每 3 秒刷新）+ explorer 进程号键、`RefreshInBackground` 去重、`SetThreadDpiAwarenessContext` 物理像素读取、`LooksLikeClockText`；验证：构建通过，UIA 定位在本机返回 2711,1704,137,96
- [x] 1.3 新增 `Core/Helpers/TaskbarClockClickInterceptor.cs`：`WH_MOUSE_LL` 钩子，命中左键下落返回 1 并吞掉配对抬起，`ClockClicked` 异步派发；验证：构建通过，钩子 `IsHooked` 为真

## 2. 服务与设置

- [x] 2.1 新增 `Core/Services/TaskbarClockService.cs`：3 秒 `DispatcherTimer` 后台刷新定位缓存、按设置装卸钩子、钩子安装失败降级；验证：构建通过
- [x] 2.2 `AppSettings` 新增 `TaskbarClockTakeover`（默认 `true`），`default-settings.json` 同步；验证：默认值与序列化测试通过
- [x] 2.3 `App.xaml.cs` 启动接线（`StartTaskbarClockService`、`ClockClicked → TogglePopup`）、新增 `ApplyTaskbarClockSettings()`、`OnExit` 释放钩子；验证：构建 0 警告
- [x] 2.4 `SettingsWindow` 常规分类新增开关与说明，加载/保存/恢复默认同步，保存后热应用；验证：勾选/取消保存后立即生效（手工）

## 3. 测试与文档

- [x] 3.1 新增 `TaskbarClockHelperTests.cs`：矩形命中/内缩/相交/取整、时钟文案识别、设置默认值与序列化；验证：`dotnet test src\CornerCalendar.sln` 99 个测试全绿
- [x] 3.2 更新 `AGENTS.md`：交付检查、关键行为约定第 8 条、退出检查项；验证：`git diff AGENTS.md` 仅这三处相关改动

## 4. 任务栏时钟文字接管

- [x] 4.1 新增 `src/TaskbarClockHook/ClockTap.cpp` + `ClockTap.def` + `ClockTextShared.h`：遍历模块 IAT 挂钩 `GetTimeFormatEx`/`GetDateFormatEx`，`RtlCaptureStackBackTrace` 判定 `SystemTray.dll` 调用方，seqlock 读共享内存，5 秒心跳回退，宿主重启后重开映射；验证：`scripts\build-taskbar-clock-hook.ps1` 编译通过，产物 `ClockTap.dll` 141824 字节
- [x] 4.2 新增 `Core/Services/TaskbarClockTextComposer.cs`、`TaskbarClockTextBuffer.cs`、`Core/Helpers/ModuleInjector.cs`：组装“时间+星期 / 日期+农历”两行文本、写共享内存、`LoadLibraryW` 注入；验证：构建通过
- [x] 4.3 `TaskbarClockService` 增加注入、每秒发布、explorer 重启自愈；`AppSettings`/`default-settings.json`/`SettingsWindow` 增加文字接管设置；验证：构建 0 警告
- [x] 4.4 端到端：重启 explorer 后启动应用，任务栏显示 `14:09:28 周四` / `12月10日 冬月初二` 且秒在走动；强杀应用 5 秒内回退原生；重新启动应用后恢复接管；点击时钟打开日历面板

## 5. 交付验证

- [x] 4.1 `dotnet build src\CornerCalendar.sln` 0 错误 0 警告，`dotnet test src\CornerCalendar.sln` 全绿
- [x] 4.2 端到端验证（脚本注入真实鼠标输入，per-monitor aware）：主屏任务栏时钟（2631,1704–2848,1800）点击弹出日历面板、再点收起；副屏任务栏时钟（6578,2090–6689,2158）点击在副屏弹出、再点收起；点托盘图标不触发接管；系统日历未弹出。多显示器由 `TaskbarClockHelper` 逐个定位并携带 `MonitorHandle`，面板按物理像素定位到被点击显示器。真实鼠标手感与退出后钩子释放待用户现场确认
