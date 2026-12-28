# CornerCalendar

[![.NET 8](https://img.shields.io/badge/.NET-8-blue)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-purple)](https://learn.microsoft.com/zh-cn/dotnet/desktop/wpf/)
[![Windows](https://img.shields.io/badge/Platform-Windows-0078d4)](https://www.microsoft.com/windows)
[![GitHub Release](https://img.shields.io/github/v/release/Chendaqian/CornerCalendar?label=Release)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![Build Status](https://img.shields.io/github/actions/workflow/status/Chendaqian/CornerCalendar/release.yml?label=Build)](https://github.com/Chendaqian/CornerCalendar/actions/workflows/release.yml)
[![License](https://img.shields.io/badge/license-MIT-blue)](LICENSE.txt)
[![GitHub Stars](https://img.shields.io/github/stars/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/stargazers)
[![GitHub Downloads](https://img.shields.io/github/downloads/Chendaqian/CornerCalendar/total?style=flat)](https://github.com/Chendaqian/CornerCalendar/releases/latest)
[![GitHub Last Commit](https://img.shields.io/github/last-commit/Chendaqian/CornerCalendar?style=flat)](https://github.com/Chendaqian/CornerCalendar/commits/master)

**[English](README.md) | 简体中文 | [使用手册](wiki/wiki.md)**

<div align="center">
  
  ![icon](https://raw.githubusercontent.com/Chendaqian/CornerCalendar/refs/heads/master/src/CornerCalendar/Resources/icon.png)
  
</div>

CornerCalendar 是一款 Windows 日历小工具，用紧凑的月历面板替换任务栏日历弹窗。程序常驻系统托盘，托盘图标是逐帧动画"跑者"，帧速随 CPU 负载动态变化，点击跑者即可打开日历主面板，不需要启动完整的桌面日历应用。

## 功能

- 月历视图，显示农历、传统节日、二十四节气、中国大陆法定节假日和调休补班信息。
- 内置 4 条来自 [YangH9/ChinaCalendar](https://github.com/YangH9/ChinaCalendar) 的 ICS：法定节假日和调休补班、节日纪念日、二十四节气、农历，并支持本地缓存。
- 每日宜忌使用 MIT 许可的开源库 [6tail/lunar-csharp](https://github.com/6tail/lunar-csharp) 按日期计算；ICS 订阅源提供宜忌时优先使用订阅源数据。
- 使用 [Ical.Net](https://github.com/ical-org/ical.net) 解析 ICS，支持多个订阅、订阅别名、刷新频率和事件颜色圆点。
- 支持 RSS 2.0、RSS 1.0 (RDF) 和 Atom。点击主面板的新闻按钮打开独立浮窗，再次点击关闭。收起主面板时新闻窗保持打开。每条新闻在标题下最多显示六行摘要（如有）。鼠标移入新闻行时整行高亮，悬停可查看完整标题、来源、发布时间和纯文本摘要，点击打开原文，已读标题变灰。每个来源保留最新 60 条，合并列表按发布时间显示最新 150 条。点击来源标签可单独查看该来源。
- 在“设置 → 新闻”添加最多 20 个 HTTP(S) 订阅，可设置别名。刷新间隔可选 5、10、15、30、60、120、240 分钟，默认 30 分钟，也可手动刷新。单个来源下载超过 15 秒或失败时保留上次缓存。没有订阅时停止定时刷新。
- 点击日期打开独立详情窗口，展示农历、节日、节气、休班状态和当天日程。
- 「设置 → 天气」中的「启用天气」默认开启。关闭并保存后，主面板隐藏天气和模拟时钟，同时停止天气预加载和定时刷新。开启时，主窗口顶部显示天气摘要，可在设置中选择 Open-Meteo 或和风天气数据源，支持公网 IP 自动定位或手动设置城市；鼠标移入天气卡片可在右上角刷新，设置多个城市后还可用两侧箭头切换。和风天气使用 Ed25519 JWT 接入，需要填写开发者 ID、项目 ID、凭据 ID 和私钥。天气会在后台预加载、本地缓存，并按设置的 30/60/120/240 分钟间隔刷新，默认 120 分钟。
- 托盘跑者动画参考 [RunCat365](https://github.com/runcat-dev/RunCat365)，内置 40 个来自 [RunnerGallery](https://runcat-dev.github.io/RunnerGallery/) 的跑者：帧速随 CPU 负载动态变化，深色主题自动反白，设置窗口可预览并选择跑者。
- 启动后自动检查 GitHub 最新版本，通过 Windows 通知中心提醒；点击通知打开对应 Release 页面，托盘菜单可跳过当前版本。关于页可开启或关闭自动检查（默认开启，启动 30 秒后检查一次），也支持手动检查更新。
- 支持托盘右键菜单、开机自启动、浅色/深色/跟随系统主题、字号设置、设置/关于/更新页面。
- 任务栏时间默认在全部显示器使用自定义格式；也可在“设置 → 常规”逐屏选择自定义、系统时间或隐藏。支持空格、换行、星期和农历。系统时间格式与秒数由 Windows 控制，退出后恢复原生时钟。
- 不创建任务栏覆盖窗口，也不修改系统文件。Windows 11 首次自定义时钟时，应用会在后台下载微软公开符号，供按秒刷新和逐屏设置使用。缓存后可离线使用，Windows 更新后可能需要重新下载。符号不可用时，全部自定义按系统格式化节奏刷新，逐屏混合设置暂不生效。
- 点击接管默认开启：开启后左键点击时钟会打开本应用日历，Windows 11 不再由时钟左键弹出系统日历/通知中心面板（仍可用 `Win+N` 或通知铃铛打开）。

## 运行要求

- Windows 10 1809 及以上或 Windows 11。
- 从源码构建需要 .NET 8 SDK。
- 自包含版本已包含 .NET 运行时，不需要额外安装运行时。
- 获取最新中国日历、用户 ICS、RSS/Atom 新闻、地理编码和天气数据需要网络；断网时可以使用已缓存的 ICS、新闻和天气数据。

## 下载

从 [GitHub Releases](https://github.com/Chendaqian/CornerCalendar/releases/latest) 下载最新版本。

每次发布会提供两个 Windows x64 制品：

- `self-contained`：包含 .NET 运行时，推荐大多数用户使用。
- `framework`：体积更小，但需要安装 .NET 8 Desktop Runtime。

## 从源码构建

```powershell
dotnet build src\CornerCalendar.sln
dotnet test src\CornerCalendar.sln
```

提交拉取请求时，[测试工作流](.github/workflows/test.yml) 会在 Windows 上构建原生时钟并运行托管测试。推送版本标签后，发布流程会先执行同一组检查。检查失败时停止发布。

运行调试版本：

```powershell
.\src\CornerCalendar\bin\Debug\net8.0-windows10.0.17763.0\win-x64\CornerCalendar.exe
```

生成两个发布版本：

```powershell
pwsh scripts\Publish-Artifacts.ps1
```

制品输出到 `release/`，该目录不会提交到仓库。

## 版本与发布

[`CornerCalendar.csproj`](src/CornerCalendar/CornerCalendar.csproj) 中的 `<Version>` 会生成程序集版本。发布工作流会先构建 `CornerCalendar.dll`，再从实际程序集的 `AssemblyName.Version` 读取版本，并用这个版本命名制品和 GitHub Release。tag 只用于触发工作流，必须与读取到的程序集版本一致，可以带或不带 `v` 前缀。

发布流程：

1. 修改 `src/CornerCalendar/CornerCalendar.csproj` 中的 `<Version>`。
2. 在根目录 `CHANGELOG.md` 填写对应版本的日志，标题格式为 `## 1.4.0 - 2026-12-12`，正文记录本版本的变更。
3. 执行 `pwsh scripts/Publish-Release.ps1`，脚本会构建程序集、读取当前程序集版本，提交并推送当前分支，创建匹配的 `v<Version>` tag 并推送到 GitHub。

同名 tag 已存在时，脚本会在推送分支成功后删除本地及远程 tag，再按当前提交重新创建并推送，重新触发发布。`-WhatIf` 只预览，不删除 tag；`-WaitForRelease` 等待本次重新触发的任务。

[`.github/workflows/release.yml`](.github/workflows/release.yml) 会校验 tag、构建两个制品、上传文件，并创建标题为 `v<Version>` 的 GitHub Release。Release 说明取自 CHANGELOG.md 的对应版本完整章节；文件或章节缺失、章节重复、日期无效或正文为空时，本地脚本与工作流均中止发布。可先使用 `-WhatIf` 预览版本、日志正文、待提交改动和 tag，不会执行提交或推送；增加 `-WaitForRelease` 可等待并校验 Release 创建完成（需要先执行 `gh auth login`）。

## 数据与隐私

CornerCalendar 将设置、日历缓存、RSS 新闻缓存、天气缓存和错误日志保存到 `%LOCALAPPDATA%\CornerCalendar\`：

- `settings.json`：应用设置。
- `cache/`：ICS 订阅缓存。
- `rss-cache.json`：RSS/Atom 订阅上次成功抓取的内容及已读链接。文章离开所有订阅缓存后清除对应的已读记录。
- `weather-cache.json`：天气缓存。
- `error.log`：程序错误日志。

天气自动定位会请求公网 IP 定位服务；手动设置城市时，Open-Meteo 使用其地理编码，和风天气使用 GeoAPI 城市查询。用户配置的日历 URL 和 RSS/Atom 订阅 URL 由应用直接请求。

## 设置说明

“设置 → 常规”支持开启或关闭主窗口开合动画，并分别输入打开和收起时长（0～2000 毫秒）。默认打开和收起均为 600 毫秒，0 表示直接完成。动画同时遵循 Windows 的动画效果设置。

设置窗口可以配置主题、字号、开机自启动、用户 ICS 订阅、ICS 刷新频率、RSS 新闻订阅与刷新频率、天气数据源、天气位置、天气服务地址、天气刷新频率、显示选项和托盘跑者。RSS 新闻订阅、别名、刷新频率和悬停预览开关位于“设置 → 新闻”，保存后立即应用；删除全部订阅并保存后会清除本地新闻缓存和已读记录。天气数据源可选 Open-Meteo 或和风天气；选择和风天气时需填写 API Host、开发者 ID、项目 ID、凭据 ID 和 PEM 私钥。天气刷新频率默认 120 分钟，也可以设置为 30、60 或 240 分钟。

## 项目结构

```text
src/
├── CornerCalendar.sln
├── CornerCalendar.Tests/
└── CornerCalendar/
    ├── App.xaml(.cs)                 # 组合根、托盘跑者动画和生命周期
    ├── Core/Models/                   # 日历、中国日历、RSS、天气和跑者模型
    ├── Core/Services/                 # 设置、ICS、中国日历、RSS 新闻和天气服务
    ├── Core/Helpers/                  # Win32、主题、农历、自启动、跑者动画和图标帮助类
    ├── ViewModels/                    # 月历和事件展示逻辑
    └── Views/                         # 弹出面板、设置、详情和控件
```

## 日历数据源

程序仅使用 ICS 订阅作为日程数据源。内置中国日历订阅包括：

- `中国日历-法定节假日`：法定节假日和调休补班，地址为 [`cal_holiday.ics`](https://yangh9.github.io/ChinaCalendar/cal_holiday.ics)。
- `中国日历-节日纪念日`：节日和纪念日，地址为 [`cal_festival.ics`](https://yangh9.github.io/ChinaCalendar/cal_festival.ics)。
- `中国日历-二十四节气`：二十四节气，地址为 [`cal_solarTerm.ics`](https://yangh9.github.io/ChinaCalendar/cal_solarTerm.ics)。
- `中国日历-农历`：农历日期和宜忌信息，地址为 [`cal_lunar.ics`](https://yangh9.github.io/ChinaCalendar/cal_lunar.ics)。

用户添加的日历也通过 ICS 加载；Windows 系统日历不属于程序的数据源。

RSS/Atom 新闻是独立的信息阅读功能，只在新闻浮窗中展示，不写入日历、日期详情或日程事件，也不属于普通日历订阅。

## 许可证

CornerCalendar 使用 [MIT License](LICENSE.txt) 开源。

## 天气图标

和风天气图标来自 [QWeather Icons](https://icons.qweather.com/)，版权归和风天气所有，按 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 许可使用。图标字体及许可证随程序一同分发，许可证文本见 `Resources/Fonts/qweather-icons-LICENSE.txt`。

## 共建者

<a href="https://github.com/Chendaqian/CornerCalendar/graphs/contributors">
  <img src="https://contrib.rocks/image?repo=Chendaqian/CornerCalendar" />
</a>

## 星标历史

<a href="https://www.star-history.com/?repos=Chendaqian%2FCornerCalendar&type=date&legend=top-left">
 <picture>
   <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&theme=dark&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
   <img alt="Star History Chart" src="https://api.star-history.com/chart?repos=Chendaqian/CornerCalendar&type=date&legend=top-left&sealed_token=GSQCZEqbIKA2ooC2Ro_m5B-BQOYdGGq1wjfaNu0yuioAu4cB8U4I4SZEkKp8fwhPgbCyRHmroRbKl3rs7RpAYNDVB-HHxiRzhy9KSm61wEvrJtelCgGK1U7DOeMQ5vP9q1Rg57rbJ1Ms6V_GKDx0zdoEw7_ru9hMswBpzHh_Bx6wLYeTSR4ReJW1C0fL" />
 </picture>
</a>
