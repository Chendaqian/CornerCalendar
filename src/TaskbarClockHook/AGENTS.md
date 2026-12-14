# TaskbarClockHook 项目代理指南

本文件适用于 `src/TaskbarClockHook/`，补充[仓库级指南](../../AGENTS.md)

## 项目职责与文件

本项目生成注入任务栏所属 explorer 的原生 x64 DLL `ClockTap.dll`，负责时钟文字接管、按屏显示及恢复。设置界面、模板格式化和鼠标点击接管由 C# 宿主负责。

| 文件 | 职责 |
| --- | --- |
| `TaskbarClockHook.vcxproj` | VS2022 C++ 项目，已纳入上级解决方案 |
| `ClockTap.cpp` | 共享内存读取、格式化钩子、Win10 子类化、转发入口与工作线程 |
| `ClockXaml.h` | Win11 原生时钟定位、符号缓存、逐屏文字与可见性控制 |
| `ClockTextShared.h` | 与 C# 宿主共用的结构、容量和模式编码 |
| `ClockTap.def` | 导出 `RequestClockTapUninstall`、`DllCanUnloadNow` |
| `build/` | 构建与临时验证产物，不提交 |

`ClockXaml.h` 当前在 `ClockTap.cpp` 的匿名命名空间内包含，依赖前面声明的共享状态和帮助函数，不是独立编译单元。

## 工具链与构建

使用 C++17、MSVC v143、Windows SDK 和 C++/WinRT，只提供 Debug/Release 的 x64 配置。沿用现有 Unicode、UTF-8、静态运行库 `/MT` 和 CFG 设置。普通系统库在项目中声明，`windowsapp.lib`、`dbghelp.lib` 由源码的 pragma 指定。

所有命令使用 PowerShell 7，检查 `$LASTEXITCODE`；文件读写显式指定 UTF-8，源文件使用 CRLF。不要通过 cmd.exe、vcvars 批处理或旧版 powershell.exe 构建。

从本项目目录执行：

```powershell
$ErrorActionPreference = 'Stop'
pwsh ..\..\scripts\build-taskbar-clock-hook.ps1 -Configuration Release
dotnet build ..\CornerCalendar.sln -c Release
dotnet test ..\CornerCalendar.sln -c Release --no-build
```

原生脚本支持 `-VsInstallPath`，内部直接调用 VS2022 MSBuild。`dotnet build` 默认只构建托管项目，不能代替第一步。完整解决方案也可按仓库级指南用 VS MSBuild 的 x64 配置构建。

DLL 输出为 `build/ClockTap.dll`；托管构建通过 `IncludeClockTap` 复制它。修改原生代码或协议后先构建 DLL，再构建宿主，避免验证旧 DLL。Debug 和 Release 共用 DLL 输出路径，检查实际复制的产物对应所需配置。覆盖已加载文件前先正常退出应用，确认 DLL 已释放。

## Windows 实现路径

- Windows 11 优先直写原生时钟并复用仍有效的元素。仅全部显示器自定义且符号不可用或连续三次未能更新所有任务栏时，回退到 `GetTimeFormatEx/GetDateFormatEx`，只替换 `SystemTray.dll` 发起的时钟格式化调用，保留其他调用和悬浮长日期等系统行为。
- `CreateRelay` 将原始调用地址作为额外参数转发，用模块归属识别调用方。维护 x64 ABI、栈对齐、栈参数和展开信息；不要改回通过动态跳板上的栈回溯识别调用方。
- Windows 11 混合显示时，由 `ClockXaml` 更新原生时钟的 TextBlock、绑定和可见性；全局格式化钩子始终返回系统文本。序列锁读冲突时保留现状，下一次调度再更新。XAML 访问、属性回调注册与撤销在任务栏所属 UI 线程执行。
- Windows 10 子类化 `TrayClockWClass`，接管绘制并按 DPI 调整宽度。定时器安装、窗口过程和宽度恢复由窗口所属线程处理；系统模式恢复原生绘制，隐藏模式隐藏时钟。
- 不创建覆盖窗口或额外 XAML 元素，不修改系统文件；保留通知中心与控制中心功能。
- 时间模板由宿主生成，DLL 只读取展示结果。不在原生侧新增另一套格式解析器，不修改 Windows 的时间格式或“显示秒”设置。

## 共享内存协议

相关宿主文件位于 `../CornerCalendar/Core/Services/`：

- `TaskbarClockTextComposer.cs`：`ClockTapLayout` 定义偏移和容量。
- `TaskbarClockTextBuffer.cs`：写入文本、模式和序列锁版本。
- `TaskbarClockService.cs`：发布心跳、注入、切换与卸载等待。

映射名为 `Local\CornerCalendar.ClockTap`。宿主每 500 毫秒发布；原生侧超过 5 秒无心跳时停止接管并恢复。读写使用序列锁：奇数表示写入中，读取前后版本必须一致且为偶数。

当前协议使用 4 字节打包，`LONG` 为 4 字节，Windows `WCHAR` 为 2 字节。每行容量 128 个 WCHAR（含结束符），字体名容量 64；`monitorCount` 偏移为 664，显示器数组偏移为 668，每条记录 68 字节，最多 64 条，整分回退的两行文本偏移分别为 5020、5276，结构总长 5532 字节。以源码与 static_assert 为准，修改时同步更新宿主布局和本说明。

显示器记录用 `MONITORINFOEXW.szDevice` 匹配当前任务栏，模式编码为 0 系统、1 自定义、2 隐藏；未找到记录默认自定义。设置持久化的硬件标识由宿主转换，不把设备名当成稳定硬件标识。读取显示器数量时保留容量检查和默认路径，不访问数组之外的记录。

协议字段、类型、打包或容量变化时，同时修改两端并重新构建；不要只改头文件或只替换宿主。

## 微软符号与兼容性

Windows 11 直写及逐屏设置由宿主 TaskbarSymbolCache 按当前 `Taskbar.dll` 的 RSDS GUID 与 Age 获取微软公开 PDB，缓存于 `%LOCALAPPDATA%\CornerCalendar\symbols\<GUID和Age>\Taskbar.pdb`。已有匹配缓存时可离线使用，Windows 更新后可能需要重新下载。DLL 只读取匹配当前已加载模块的缓存。

- 保留下载超时、取消和临时文件清理，不把下载或符号解析放在 UI 线程或 DllMain。
- 只使用匹配系统版本的符号，不复用其他版本的硬编码偏移。符号不可用时明确说明逐屏路径未验证或未生效。
- 主屏与副屏分别使用 `CTaskBand`、`CSecondaryTaskBand`，不要假设它们的接口布局一致。
- `FindHostSite` 必须在匹配符号所限定的虚表边界内查找。相邻虚表可能没有间隔，跨表命中方法会传错 this，触发 Explorer 的 CFG 检查。
- 保留必要的指针读取保护和失败退出路径，不通过关闭 CFG 掩盖接口定位错误。

## 生命周期与安全卸载

`DllMain` 只做现有最小初始化并启动工作线程，重工作交给 `Worker`。卸载请求只发出停止信号，由工作线程执行恢复和释放。

退出顺序包括：停止逐屏更新，撤销 XAML 回调并恢复原有文本、绑定和可见性，还原格式化钩子或 Win10 窗口过程与宽度，等待活动回调退出，关闭共享映射和资源，最后调用 `FreeLibraryAndExitThread`。

`CallbackRelay` 的入口和状态位于 DLL 外的独立分配中；卸载时切换到安全的系统函数或退出入口，再等待活动调用结束。已读到旧入口的调用仍可能到达，不提前释放这些入口，不把保留的小型入口误认为 DLL 未卸载。

不固定加载整个 DLL，不在仍有回调执行时释放模块。正常关闭接管或退出不需要重启资源管理器；日常保存设置不自动重启 explorer。

## 验证与诊断

仅修改本文件时，核对引用、协议描述和命令，执行 `git diff --check`，无需重建、重启应用或重新发布。

修改原生实现时，按仓库级指南完成原生与托管构建、相关回归和实机检查。重点验证主副屏、自定义/系统/隐藏切换、隐藏后的点击行为、单行与双行模板、空格和秒数，以及退出恢复。涉及卸载时确认 Explorer 进程保持正常、DLL 模块已消失且文件可独占访问。对未覆盖的 Windows 版本、显示器或缩放组合明确说明。

临时回归宿主使用独立共享内存名称，不覆盖正在运行的应用映射。构建产物、符号、截图和转储保留在忽略目录，不提交，也不默认重发两种制品。

`Log` 在注入进程内读取 `CC_CLOCKTAP_DEBUG=1`，写入该进程临时目录的 `cc-clocktap.log`。仅在启动应用的终端设置变量，不会自动改变已运行 explorer 的环境；不要为启用日志自动重启资源管理器。诊断后不保留强制启用的逐秒日志。
