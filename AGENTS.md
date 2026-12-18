# CornerCalendar 项目代理指南

本文件描述 CornerCalendar 仓库的实际结构、构建流程和修改边界。所有回复使用简体中文，并在每次回复开头先说“喵”。更高优先级的系统或用户指令优先于本文件。

## 项目概览

CornerCalendar 是 Windows 10/11 上的任务栏日历工具。应用常驻系统托盘，托盘跑者动画帧速随 CPU 负载变化；点击跑者展开月历面板。面板提供农历、法定节假日与调休、二十四节气、ICS 日程、SEN 排期、天气和日期详情。任务栏时间默认在全部显示器使用自定义格式，也可逐屏选择自定义、系统时间或隐藏。

## 技术栈

| 技术 | 用途 |
| --- | --- |
| C# 12 / .NET 8 / WPF | 桌面应用，目标框架为 `net8.0-windows10.0.17763.0` |
| C++17 / MSVC v143 / Windows SDK / C++/WinRT | 原生 x64 任务栏时钟 DLL，输出 `ClockTap.dll` |
| CommunityToolkit.Mvvm 8.3.0 | MVVM 基础设施 |
| Microsoft.Toolkit.Uwp.Notifications 7.1.3 | Windows 通知中心更新提醒 |
| Hardcodet.NotifyIcon.Wpf 2.0.1 | 系统托盘图标 |
| Ical.Net 4.3.1 | ICS 订阅解析 |
| Win32 / UI Automation / WPF interop | 显示器识别、原生时钟定位、点击接管和弹窗定位 |
| System.Text.Json | 设置、缓存等 JSON 序列化 |
| Open-Meteo / 和风天气 / 公网 IP 定位服务 | 天气与城市定位 |
| BouncyCastle.Cryptography 2.3.1 | 和风天气 JWT 的 Ed25519 签名 |
| lunar-csharp 1.6.8 | 黄历宜忌 |
| YamlDotNet 18.1.0 | SEN 在线排期清单 |
| RunCat365（Apache-2.0）/ RunnerGallery | 跑者动画参考实现与资源来源 |

依赖版本以 `CornerCalendar.csproj` 为准。应用日志使用 `ErrorLog` 等现有帮助类。

## 仓库结构

```text
scripts/
├── build-taskbar-clock-hook.ps1          # PowerShell 调用 MSBuild 构建原生 DLL
├── Publish-Artifacts.ps1                 # 生成本地两种发布制品
└── Publish-Release.ps1                   # 提交、推送和创建发布 tag
src/
├── CornerCalendar.sln
├── TaskbarClockHook/
│   ├── TaskbarClockHook.vcxproj          # VS2022 原生项目，已加入解决方案
│   ├── ClockTap.cpp                     # 注入、格式化钩子、Win10 绘制和卸载
│   ├── ClockXaml.h                      # Win11 按屏设置、符号解析与 XAML 恢复
│   └── ClockTextShared.h                # 原生共享内存协议
├── CornerCalendar.Tests/                # xUnit 回归测试
└── CornerCalendar/
    ├── App.xaml(.cs)                    # 组合根、托盘、后台刷新和生命周期
    ├── Core/
    │   ├── Models/                      # 日历、天气、排期和跑者模型
    │   ├── Services/                    # 设置、ICS、天气、排期和时钟服务
    │   └── Helpers/                     # Win32、显示器、主题、农历与日志
    ├── Resources/
    │   ├── default-settings.json        # 首次启动与恢复默认共用的配置
    │   └── Runners/                     # 每个文件夹一个跑者
    ├── ViewModels/
    └── Views/
        ├── PopupWindow.xaml(.cs)        # 主月历面板、天气与模拟时钟
        ├── SettingsWindow.xaml(.cs)     # 分类设置、时钟模板和逐屏设置
        ├── EventDetailWindow.xaml(.cs)  # 日期详情和日程
        ├── Controls/
        └── Themes/                      # Light、Dark、FontSizes
```

## Shell 与构建

所有命令使用 PowerShell 7；脚本设置 `$ErrorActionPreference = 'Stop'`，文件读写显式使用 UTF-8，源文件使用 CRLF。检查原生命令的 `$LASTEXITCODE`。构建脚本直接调用 MSBuild，不调用 cmd.exe、旧版 powershell.exe 或 vcvars 批处理。

本机需要 .NET 8 SDK，以及 Visual Studio 2022 / Build Tools 的“使用 C++ 的桌面开发”工作负载、MSVC v143 x64 工具链与 Windows SDK。

从仓库根目录执行开发构建：

```powershell
$ErrorActionPreference = 'Stop'
pwsh scripts\build-taskbar-clock-hook.ps1 -Configuration Debug
dotnet build src\CornerCalendar.sln -c Debug
dotnet test src\CornerCalendar.sln -c Debug --no-build
```

原生脚本默认构建 Release，可用 `-VsInstallPath` 指定 VS2022 / Build Tools 安装目录。`dotnet build` 默认的 Any CPU 配置只构建托管项目，不能代替原生构建；涉及原生修改时先生成 DLL，再构建托管项目，确保复制的是最新 DLL。

也可在已将 VS2022 MSBuild 加入 PATH 的 PowerShell 7 中一次构建完整 x64 解决方案：

```powershell
$ErrorActionPreference = 'Stop'
MSBuild.exe src\CornerCalendar.sln -restore -p:Configuration=Release -p:Platform=x64
dotnet test src\CornerCalendar.sln -c Release --no-build
```

解决方案的 x64 配置先构建 `TaskbarClockHook`；`CornerCalendar.csproj` 的 `IncludeClockTap` 目标把 DLL 复制到应用输出。不要用 `dotnet msbuild` 代替 VS MSBuild 构建 C++ 项目。

开发运行路径为 `src\CornerCalendar\bin\Debug\net8.0-windows10.0.17763.0\win-x64\CornerCalendar.exe`。构建需要覆盖正在运行的应用或已注入的 DLL 时，先通过 `--command=exit` 正常退出，并确认文件已释放。

## 验证范围

按改动范围选择检查，构建应保持 0 错误、0 警告。只报告实际完成的验证，实机未覆盖的系统或显示器需明确说明。

| 修改范围 | 必要验证 |
| --- | --- |
| 仅文档 | 核对路径、命令与代码一致，执行 `git diff --check` |
| 文案、布局或设置控件 | 托管构建；检查受影响的界面、加载、保存和恢复默认 |
| 业务逻辑、格式化或设置持久化 | 托管构建与相关回归测试；跨模块修改运行完整测试 |
| 构建或发布脚本 | PowerShell 语法检查、修改路径的实际执行及退出码；涉及产物时检查产物 |
| 原生时钟、共享内存或注入生命周期 | 原生与托管构建、完整测试，以及下面的任务栏实机检查 |

任务栏实机检查覆盖全部自定义、逐屏混合及全部系统时间；逐屏检查自定义、系统与隐藏之间的保存切换。自定义按模板显示一至两行；系统时间遵循 Windows 设置；隐藏屏幕不再触发本应用的时钟点击接管。对可见且开启点击接管的时钟，检查日历在同一屏幕展开和收起。关闭文字接管或退出后恢复原生文字、绑定、可见性及 Win10 原宽度，确认 DLL 卸载、文件可独占访问，且通知中心、控制中心不受影响。

涉及托盘或窗口行为时，检查跑者动画、主面板与受影响的窗口。小改动不默认重发两种制品；只有用户要求交付制品，或发布链路本身需要验证时才生成。修改后不再有新增风险时，不重复完整回归或同一组实机检查。

## 版本与发布

- `CornerCalendar.csproj` 的 `<Version>` 控制版本；发布流程从实际构建的 `CornerCalendar.dll` 读取 `AssemblyName.Version`。
- 本地制品使用 `pwsh scripts\Publish-Artifacts.ps1`，生成 self-contained 和 framework 两种 win-x64 多文件目录，位于 `release/`；脚本会关闭正在运行的 CornerCalendar，先构建原生 DLL，再发布托管应用。Release 制品不含应用 PDB，必须包含最新 `ClockTap.dll`。
- `.github/workflows/release.yml` 是实际发布工作流。tag 可为 `v1.0.1` 或 `1.0.1`，去掉可选的 v 后必须匹配程序集版本。
- 用户明确要求对外发布时，修改 `<Version>` 后执行 `pwsh scripts\Publish-Release.ps1`。该脚本会提交工作区改动、推送当前分支并创建和推送匹配 tag；随后 CI 构建、压缩并创建 GitHub Release。支持 `-WhatIf` 与 `-WaitForRelease`。
- 普通修改或本地制品生成不代表授权提交、推送、打 tag 或创建远程 Release。
- 发布前在根目录 CHANGELOG.md 编写对应版本章节，标题使用 `## 版本 - YYYY-MM-DD`。本地发布脚本与 CI 共用 scripts/Get-ReleaseNotes.ps1 提取完整章节作为 Release 说明；文件或版本章节缺失、章节重复、日期无效或正文为空时中止发布。

## 应用与设置约定

- `App.xaml.cs` 是组合根，负责托盘跑者、天气后台刷新、窗口生命周期和异常记录。
- `AppSettings.Current` 是设置单例，`AppSettings.Load()` 返回同一实例。保存路径为 `%LOCALAPPDATA%\CornerCalendar\settings.json`，通过临时文件替换保存，不引入另一套设置实例或路径。
- 首次启动与恢复默认共用 `Resources/default-settings.json` 和 `AppSettings.CreateDefaults()`。新增设置同步处理默认配置、加载、保存与恢复默认；保留未连接显示器的已保存选择，恢复默认时清除旧的逐屏例外。
- `AutoCheckUpdates` 默认开启，在关于页设置；保存后立即应用，关闭时取消等待和进行中的自动请求，手动检查独立。自动检查在启动或重新开启 30 秒后执行一次。点击通过协议激活直接打开对应 Release 页面；不使用托盘气泡。固定通知标签避免堆积，跳过版本时清除对应提醒，正常退出保留通知。
- `SettingsWindow` 使用左侧分类导航。任务栏时间入口位于“常规”。
- 点击日期格由 `MonthCalendar.DateClicked` 通知主面板，`EventDetailWindow` 显示当天详情，不恢复悬浮自动打开详情的行为。
- 颜色与字号优先使用 `Themes/Light.xaml`、`Dark.xaml` 和 `FontSizes.xaml` 资源键。
- 跑者帧位于 `Resources/Runners`，帧速随 CPU 负载变化。不要把任务栏时间逻辑与跑者动画绑定。
- 天气通过 `WeatherProviderFactory` 选择 Open-Meteo 或和风天气，继续使用现有缓存和后台刷新；间隔可选 30、60、120、240 分钟，默认 120 分钟。和风天气的 API Host 与 JWT 凭据使用现有设置和认证服务，不输出私钥到日志或提交真实凭据。

## 任务栏时间

### 显示模式与模板

- `TaskbarClockReplaceText` 控制文字接管；`TaskbarClockDisplayMode` 支持 `AllCustom`、`SelectedDisplays`、`System`，默认 `AllCustom`。
- `TaskbarClockMonitorModes` 按显示器硬件标识保存 `Custom`、`System`、`Hidden`。默认和新增显示器使用自定义时间，全部自定义模式忽略已保存的逐屏例外，切回逐屏时保留这些选择。
- `DisplayMonitorHelper` 读取显示器、主屏标记及实际像素分辨率。列表编号只显示 1、2、3 等数字，名称后用括号显示分辨率；不把 DPI 缩放后的逻辑尺寸当成实际分辨率。
- `TaskbarClockFormat` 由 `TaskbarClockTextComposer` 同时用于预览和运行时。支持前后及连续空格、实际换行或字面量 `\n`，最多两行，第一行不能为空，每行展开后最多 127 个 UTF-16 字符。
- 格式符区分大小写：`yyyy/yy` 年、`mm/m` 月、`dd/d` 日、`HH/H` 时、`ff/f` 分、`ss/s` 秒、`ddd/dddd` 星期、`nn` 生肖年、`M` 农历月、`D` 农历日。变量以完整参考区展示，手动输入，不恢复插入变量下拉框或旧的显示秒、日期、星期等独立格式开关。
- 不恢复任务栏字号设置控件。系统时间的格式与秒数由 Windows 控制；自定义时间按秒刷新，不改写系统“显示秒”注册表设置。

### 原生实现与符号缓存

- 不创建任务栏覆盖窗口，不修改系统文件。可以按用户配置隐藏系统原生时钟；保留通知中心与控制中心功能。
- `ClockTap.dll` 注入任务栏所属 explorer。Windows 11 全部自定义时，符号可解析则优先直写原生时钟 TextBlock（秒级刷新、启动即生效）；仅全部自定义时允许回退整分格式化钩子。符号不可用时直接回退，连续三次未能更新所有任务栏时回退一分钟。切换到逐屏混合后立即取消冷却。定位 `GetTaskbarHost` 必须用完整符号名精确匹配，避免命中 `GetTaskbarHostWithFocus`、`GetTaskbarHostForMonitor` 等同名变体。格式化钩子只替换来自 `SystemTray.dll` 的时钟格式化调用。通过转发入口传入的原始调用地址识别调用模块，不依赖动态跳板上的栈回溯。
- Windows 11 逐屏混合时，由 `ClockXaml.h` 在任务栏所属 UI 线程更新原生时钟的 TextBlock 或可见性，保存并恢复原有文本、绑定和可见性，不创建额外 XAML 元素。
- Windows 11 首次需要符号时，从微软公开符号服务器获取与当前 `Taskbar.dll` 匹配的 PDB，缓存在 `%LOCALAPPDATA%\CornerCalendar\symbols\<GUID和Age>\Taskbar.pdb`。宿主 TaskbarSymbolCache 使用 HttpClient 默认代理在后台下载，关闭文字接管或退出时取消。DLL 只读取匹配的缓存，不在卸载线程联网。缓存后可离线使用，Windows 更新后可能需要重新获取。符号解析失败时不要假定直写或逐屏设置已生效。
- 不硬编码其他 Windows 版本的函数偏移。定位 `GetTaskbarHost` 所属接口时必须按匹配符号限制虚表边界，不跨相邻虚表查找，以免传错 this 并触发 Explorer 的 CFG 检查。
- Windows 10 子类化 `TrayClockWClass`，按共享内存自绘两行并根据 DPI 调整宽度，保持右侧锚定，限制扩展范围；系统模式恢复原生绘制，隐藏模式隐藏时钟，退出恢复原有可见性和宽度。
- 宿主每 500 毫秒向 `Local\CornerCalendar.ClockTap` 发布文本和心跳；直写和自绘使用当前时间，仅为格式化钩子在整分前约 0.6 秒另备下一分钟文本。原生侧超过 5 秒无心跳会停止接管。explorer 重启后服务自动重新注入。
- 旧版本残留的较小共享内存段无法扩容时，宿主每 10 秒重试一次并只记录一次带恢复步骤的错误；Explorer 重启释放旧段后自动重建，重建时会重新写入接管开关、字号、字体和逐屏模式，不需要手动改设置。
- `ClockTextShared.h` 与 `ClockTapLayout` 定义同一份序列锁协议，新增字段时同步修改结构、偏移和容量，重新构建两端，避免混用旧 DLL 与新宿主。

### 点击接管与退出恢复

- `TaskbarClockTakeover` 控制左键点击接管，出厂默认开启，与文字模式独立。开启后，可见的任务栏时钟在同一显示器切换本应用日历；隐藏屏幕不接管时钟点击。
- `TaskbarClockHelper` 优先用 UI Automation 定位系统时钟，再回退 `TrayClockWClass`；定位失败时放弃接管，不用几何估算误吞周围区域。自定义模板可能不含标准时间字符串，不能只靠时间正则识别时钟。
- 点击区域每 15 秒在后台刷新一次，缓存最长有效 30 秒；显示器或用户偏好设置变化时立即失效并重新定位，Explorer 重启由 PID 变化识别。服务检查 explorer 的间隔为 5 秒，不要混淆这些间隔。同一 explorer 进程仅在首次注入、设置应用、PID 变化或宿主心跳中断超过原生 5 秒容忍时间时枚举模块确认 `ClockTap.dll`，常规 5 秒检查不得改回全量模块枚举或定时审计。鼠标钩子回调只做快速判断，避免注入、UI Automation 或等待阻塞回调。
- 正常退出或关闭文字接管时，撤销 XAML 属性回调、恢复文字和绑定及可见性，或恢复 Win10 窗口过程与原宽度；还原 IAT 钩子，等待活动回调退出后卸载 DLL。禁止固定加载整个 DLL，导致退出后文件仍被占用。
- 卸载后保留的小型转发入口用于安全转交已读到旧入口的调用，不能把它误认为 DLL 仍被加载。正常退出不需要重启资源管理器，不为日常保存设置自动重启 explorer。
- `App.OnExit` 还须卸载鼠标钩子、停止跑者动画与 CPU 采样、释放帧图标缓存、停止后台计时器并移除托盘图标。

## 数据源边界

- 普通日历订阅和内置中国日历继续使用 ICS；`ChinaCalendarService` 读取现有 4 条远程 ICS。不要重新引入 Windows 系统日历数据源，也不要把系统数据伪装成模拟日程。
- SEN 排期是已有的独立功能，使用 `SenScheduleService`、`SenScheduleParser` 和 `SenScheduleOnlineService`，支持本地排期及 YAML 清单引用的 Markdown 数据。它不属于普通 ICS 订阅，不因上述边界删除或强制改成 ICS。
- SEN 功能的显示开关由 `SenScheduleFeatureGate` 管理，默认隐藏；设置窗口标题点击 5 次可切换并持久化。修改时保留现有显示门和开关逻辑。
- 天气使用现有远程提供者与缓存；日期详情历史资料使用现有 `WikimediaHistoryTodayService`。不要为了展示结果新增伪造的节假日、日程或天气数据。

## 编码与异常约定

- 使用项目默认的 C# 12、nullable 和 implicit usings；不把通用 .NET Framework 4.5 / C# 7.3 规范套到本项目。
- 新代码显式声明类型，不使用 `var`；沿用相邻代码风格，避免无关格式化或重构。单句 if 的语句另起一行。
- 异步方法返回 `Task` 或 `Task<T>`；新增 WPF 事件处理器应委托给返回 Task 的方法，避免新增 `async void`。
- 重新抛出异常使用 `throw`，不使用 `throw ex`；`IDisposable` 对象用 using 或 try/finally 释放。
- 远程请求批量或并发受控执行，不在循环中逐条进行网络 IO。
- 托管 Win32 P/Invoke 集中在 `Core/Helpers`，不散落到视图。原生 Win32 与 XAML 逻辑保留在 `TaskbarClockHook`。
- 修改保持精确，不覆盖或回退用户已有未提交改动。

## 已知注意事项

- `bin/`、`obj/`、`release/`、`src/TaskbarClockHook/build/` 和 `src/CornerCalendar/build-verify/` 是生成或临时验证目录，不提交产物、转储、截图或符号缓存。
- `*.ics` 被 gitignore，测试不提交真实订阅样例。
- 设置、日历缓存、天气缓存和日志位于 `%LOCALAPPDATA%\CornerCalendar\`；天气缓存为 `weather-cache.json`，微软符号缓存位于其 `symbols/` 子目录。
- 发布清理前确认 DLL 已释放，删除目标必须位于解析后的指定输出根目录内；不要用重启资源管理器替代正常卸载。
- 许可证为 `LICENSE.txt`，用户文档为 `README.md` 和 `README_zh.md`；功能或外部依赖变化时同步维护相关说明。
