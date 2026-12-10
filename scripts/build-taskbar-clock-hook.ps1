<#
.SYNOPSIS
    构建任务栏时钟文本接管插件（原生 x64 DLL）。

.DESCRIPTION
    用 vswhere 定位本机 Visual Studio / Build Tools（需含 MSVC x64 工具链），调用其
    vcvars64.bat 后编译 src/TaskbarClockHook/ClockTap.cpp，产物输出到
    src/TaskbarClockHook/build/ClockTap.dll，由 CornerCalendar 在启动时注入 explorer.exe。
    该 DLL 挂钩 GetTimeFormatEx/GetDateFormatEx，只替换系统任务栏时钟请求的短时间/短日期，
    使任务栏显示应用自己的两行文本。该实现依赖 SystemTray.dll，仅适用于 Windows 11。

.PARAMETER Configuration
    编译配置：Release（默认）或 Debug。

.PARAMETER VsInstallPath
    显式指定 Visual Studio / Build Tools 安装目录；省略时用 vswhere 自动探测。
#>
[CmdletBinding()]
param(
    [string]$Configuration = 'Release',
    [string]$VsInstallPath
)

$ErrorActionPreference = 'Stop'

$root = Split-Path -Parent $PSScriptRoot
$sourceDir = Join-Path $root 'src\TaskbarClockHook'
$outputDir = Join-Path $sourceDir 'build'

function Resolve-VcVarsPath {
    param([string]$ExplicitPath)

    if ($ExplicitPath) {
        $candidate = Join-Path $ExplicitPath 'VC\Auxiliary\Build\vcvars64.bat'
        if (Test-Path -LiteralPath $candidate) {
            return $candidate
        }

        throw "指定的 Visual Studio 目录下缺少 vcvars64.bat：$candidate"
    }

    $vswhereCandidates = @()
    if (${env:ProgramFiles(x86)}) {
        $vswhereCandidates += Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    }
    if ($env:ProgramFiles) {
        $vswhereCandidates += Join-Path $env:ProgramFiles 'Microsoft Visual Studio\Installer\vswhere.exe'
    }

    $vswhere = $vswhereCandidates | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $vswhere) {
        throw @'
未找到 vswhere.exe。请安装 Visual Studio（2017 及以上）或 Build Tools，
并在安装器中勾选“使用 C++ 的桌面开发”工作负载；也可以用 -VsInstallPath 显式指定安装目录。
'@
    }

    # 优先选择确实装了 MSVC x64 工具链的实例（Build Tools 也能被 -products * 匹配到）。
    $installationPath = & $vswhere -latest -products * `
        -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
        -property installationPath | Select-Object -First 1
    if (-not $installationPath) {
        $installationPath = & $vswhere -latest -products * -property installationPath | Select-Object -First 1
    }
    if (-not $installationPath) {
        throw 'vswhere 未找到任何 Visual Studio 安装，请先安装“使用 C++ 的桌面开发”工作负载。'
    }

    $candidate = Join-Path $installationPath.Trim() 'VC\Auxiliary\Build\vcvars64.bat'
    if (-not (Test-Path -LiteralPath $candidate)) {
        throw "Visual Studio 安装缺少 x64 生成环境：$candidate"
    }

    return $candidate
}

$vcvars = Resolve-VcVarsPath -ExplicitPath $VsInstallPath

if (-not (Test-Path $outputDir)) {
    New-Item -ItemType Directory -Path $outputDir | Out-Null
}

$defines = '/DUNICODE /D_UNICODE /DWIN32_LEAN_AND_MEAN'
$optimize = if ($Configuration -eq 'Debug') { '/Od /Zi' } else { '/O2' }
$command = @(
    "call `"$vcvars`" >nul",
    "cd /d `"$outputDir`"",
    "cl /nologo /LD /MT /EHsc /W4 /std:c++17 /utf-8 /guard:cf $optimize $defines `"$sourceDir\ClockTap.cpp`" /link /DEF:`"$sourceDir\ClockTap.def`" user32.lib gdi32.lib advapi32.lib psapi.lib /OUT:`"$outputDir\ClockTap.dll`""
) -join ' && '

cmd /c $command
if ($LASTEXITCODE -ne 0) {
    throw "编译失败，退出码 $LASTEXITCODE"
}

Get-Item (Join-Path $outputDir 'ClockTap.dll') | Select-Object Name, Length, LastWriteTime
