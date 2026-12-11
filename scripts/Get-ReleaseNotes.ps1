#requires -Version 7
<#
.SYNOPSIS
    从 CHANGELOG.md 提取指定版本的完整章节。
.DESCRIPTION
    版本标题格式为 ## 1.4.0 - 2026-12-12，也支持 v 前缀。
    文件、版本章节或正文缺失，以及版本重复时抛出错误。
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,
    [string]$ChangelogPath = (Join-Path $PSScriptRoot '..\CHANGELOG.md')
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $ChangelogPath -PathType Leaf)) {
    throw "找不到更新日志：$ChangelogPath。请先编写 $Version 的版本日志。"
}

[string]$content = Get-Content -LiteralPath $ChangelogPath -Raw -Encoding UTF8
$versionPattern = '(?m)^##[ \t]+v?' + [regex]::Escape($Version) + '(?=[ \t]|$)[^\r\n]*\r?$'
$headings = [regex]::Matches($content, $versionPattern)
if ($headings.Count -ne 1) {
    throw "CHANGELOG.md 必须包含且仅包含一个 $Version 版本章节，实际找到 $($headings.Count) 个。"
}

$heading = $headings[0]
if ($heading.Value.TrimEnd() -notmatch '^##[ \t]+v?\d+\.\d+\.\d+[ \t]+-[ \t]+(?<date>\d{4}-\d{2}-\d{2})$') {
    throw "版本 $Version 的标题格式应为：## $Version - YYYY-MM-DD。"
}
$date = [DateTime]::MinValue
if (-not [DateTime]::TryParseExact($Matches.date, 'yyyy-MM-dd',
    [System.Globalization.CultureInfo]::InvariantCulture,
    [System.Globalization.DateTimeStyles]::None, [ref]$date)) {
    throw "版本 $Version 的日期无效。"
}

$bodyStart = $heading.Index + $heading.Length
$nextHeading = [regex]::Match($content.Substring($bodyStart), '(?m)^#{1,2}[ \t]+')
$end = if ($nextHeading.Success) { $bodyStart + $nextHeading.Index } else { $content.Length }
$body = $content.Substring($bodyStart, $end - $bodyStart).Trim()
if ([string]::IsNullOrWhiteSpace(($body -replace '(?m)^#{1,6}[ \t]+[^\r\n]*', ''))) {
    throw "CHANGELOG.md 中 $Version 的版本正文为空，请先填写变更内容。"
}

return $content.Substring($heading.Index, $end - $heading.Index).Trim()
