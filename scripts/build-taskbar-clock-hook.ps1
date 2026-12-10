<#
.SYNOPSIS
    构建任务栏时钟 任务栏时钟文本接管插件（原生 x64 DLL）。

.DESCRIPTION
    使用本机 MSVC 工具链编译 src/TaskbarClockHook/ClockTap.cpp，产物输出到
    src/TaskbarClockHook/build/ClockTap.dll，并由 CornerCalendar 在启动时注入 explorer.exe。
    该 DLL 遍历各模块 IAT 挂钩 GetTimeFormatEx/GetDateFormatEx，只替换 SystemTray.dll 请求的
    短时间/短日期返回值，从而让任务栏时钟显示应用自己的两行文本。
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$sourceDir = Join-Path $root 'src\TaskbarClockHook'
$outputDir = Join-Path $sourceDir 'build'

$vcvars = 'D:\Program Files\vs2026\VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vcvars)) {
    throw "未找到 MSVC 环境脚本：$vcvars"
}

if (-not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir | Out-Null
}

$defines = '/DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN'
$optimize = if ($Configuration -eq 'Debug') { '/Od /Zi' } else { '/O2' }
$command = @(
    "call `"$vcvars`" >nul",
    "cd /d `"$outputDir`"",
    "cl /nologo /LD /MT /EHsc /W4 /std:c++17 /utf-8 /guard:cf $optimize $defines `"$sourceDir\ClockTap.cpp`" /link /DEF:`"$sourceDir\ClockTap.def`" user32.lib advapi32.lib psapi.lib /OUT:`"$outputDir\ClockTap.dll`""
) -join ' && '

cmd /c $command
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码 $LASTEXITCODE"
}

Get-Item (Join-Path $outputDir 'ClockTap.dll') | Select-Object Name, Length, LastWriteTime


