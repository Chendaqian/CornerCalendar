#requires -Version 7
<#
.SYNOPSIS
    构建任务栏时钟接管插件（原生 x64 DLL）。

.DESCRIPTION
    用 vswhere 定位含 MSVC x64 工具链的 Visual Studio 2022 / Build Tools，
    在 PowerShell 中直接调用 MSBuild 构建 TaskbarClockHook.vcxproj。
    产物为 src/TaskbarClockHook/build/ClockTap.dll，由应用注入任务栏所属 explorer。
    Windows 11 支持统一自定义及按屏设置，Windows 10 子类化原生时钟窗口。

.PARAMETER Configuration
    编译配置：Release（默认）或 Debug。

.PARAMETER VsInstallPath
    显式指定 Visual Studio 2022 / Build Tools 安装目录；省略时用 vswhere 自动探测。
#>
[CmdletBinding()]
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$VsInstallPath
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$projectPath = Join-Path $repoRoot 'src\TaskbarClockHook\TaskbarClockHook.vcxproj'
$dllPath = Join-Path $repoRoot 'src\TaskbarClockHook\build\ClockTap.dll'

function Resolve-MSBuildPath {
    param([string]$ExplicitPath)

    if (-not $ExplicitPath) {
        $vswhereCandidates = @()
        if (${env:ProgramFiles(x86)}) {
            $vswhereCandidates += Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
        }
        if ($env:ProgramFiles) {
            $vswhereCandidates += Join-Path $env:ProgramFiles 'Microsoft Visual Studio\Installer\vswhere.exe'
        }
        $vswhere = $vswhereCandidates |
            Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } |
            Select-Object -First 1
        if (-not $vswhere) {
            throw '未找到 vswhere.exe。请安装 Visual Studio 2022 / Build Tools 的“使用 C++ 的桌面开发”工作负载，或用 -VsInstallPath 指定安装目录。'
        }

        $installationPath = & $vswhere -latest -products '*' -version '[17.0,18.0)' `
            -requires Microsoft.Component.MSBuild Microsoft.VisualStudio.Component.VC.Tools.x86.x64 `
            -property installationPath
        if ($LASTEXITCODE -ne 0) {
            throw "查找 Visual Studio 失败，退出码 $LASTEXITCODE"
        }
        $ExplicitPath = ($installationPath | Select-Object -First 1)
        if (-not $ExplicitPath) {
            throw '未找到含 MSBuild 与 MSVC x64 工具链的 Visual Studio 2022 / Build Tools。请安装“使用 C++ 的桌面开发”工作负载、v143 工具集与 Windows SDK。'
        }
        $ExplicitPath = $ExplicitPath.Trim()
    }

    $candidate = Join-Path $ExplicitPath 'MSBuild\Current\Bin\MSBuild.exe'
    if (-not (Test-Path -LiteralPath $candidate -PathType Leaf)) {
        throw "指定的 Visual Studio 目录下缺少 MSBuild.exe：$candidate"
    }

    return $candidate
}

if (-not (Test-Path -LiteralPath $projectPath -PathType Leaf)) {
    throw "找不到原生项目：$projectPath"
}

$msbuildPath = Resolve-MSBuildPath -ExplicitPath $VsInstallPath
& $msbuildPath $projectPath -nologo -verbosity:minimal `
    "-property:Configuration=$Configuration" '-property:Platform=x64'
if ($LASTEXITCODE -ne 0) {
    throw "原生项目构建失败，退出码 $LASTEXITCODE"
}
if (-not (Test-Path -LiteralPath $dllPath -PathType Leaf)) {
    throw "构建后找不到 ClockTap.dll：$dllPath"
}

Get-Item -LiteralPath $dllPath | Select-Object Name, Length, LastWriteTime
