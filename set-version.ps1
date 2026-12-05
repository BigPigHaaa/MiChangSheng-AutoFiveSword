<#
.SYNOPSIS
    一处修改，同步更新全项目的版本号。

.DESCRIPTION
    版本号散落在四处，手工改极易漏：
        1. src\AutoFiveSword.csproj   <Version>
        2. src\Plugin.cs             public const string Version
        3. 使用说明.txt               【自动五行剑】V...
        4. README.md                 - 版本：**...**

    本脚本统一改写这四处；任何一处匹配不到都会报错中止，避免"改了三个漏一个"。

.PARAMETER Version
    目标版本号，形如 1.2.4 / 1.2.4.1。

.PARAMETER DryRun
    只显示将要改什么，不写文件。

.EXAMPLE
    .\set-version.ps1 1.2.4
.EXAMPLE
    .\set-version.ps1 -Version 1.2.4 -DryRun
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true, Position = 0)]
    [string]$Version,

    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

# ---------- 校验版本号 ----------
if ($Version -notmatch '^\d+(\.\d+){1,3}$') {
    throw "版本号格式不对:「$Version」。应为 1.2.4 这种形式（2~4 段数字）。"
}

$root = $PSScriptRoot

# ---------- 四处目标：正则必须恰好有 3 个捕获组（前缀 / 版本 / 后缀）----------
$targets = @(
    @{
        File    = 'src\AutoFiveSword.csproj'
        Label   = 'csproj <Version>'
        Pattern = '(<Version>)([^<]+)(</Version>)'
    },
    @{
        File    = 'src\Plugin.cs'
        Label   = 'Plugin.cs Version 常量'
        Pattern = '(public\s+const\s+string\s+Version\s*=\s*")([^"]+)(")'
    },
    @{
        File    = '使用说明.txt'
        Label   = '使用说明标题'
        Pattern = '(【自动五行剑】V)([0-9.]+)()'
    },
    @{
        File    = 'README.md'
        Label   = 'README 版本行'
        Pattern = '(版本：\*\*)([^*\r\n]+)(\*\*)'
    }
)

Write-Host ""
Write-Host "== 设置版本号 → $Version ==" -ForegroundColor Cyan
if ($DryRun) { Write-Host "   （DryRun：不会写入任何文件）" -ForegroundColor Yellow }
Write-Host ""

# ---------- 第一遍：全部匹配检查，避免改一半失败 ----------
$pending = @()
foreach ($t in $targets) {
    $path = Join-Path $root $t.File
    if (-not (Test-Path $path)) {
        throw "找不到文件: $($t.File)"
    }
    $text = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    $m = [regex]::Match($text, $t.Pattern)
    if (-not $m.Success) {
        throw "在 $($t.File) 里没匹配到版本号（规则: $($t.Label)）。请检查文件是否被改动过。"
    }
    $pending += [pscustomobject]@{
        Path = $path
        Text = $text
        Old  = $m.Groups[2].Value
        New  = $Version
        File = $t.File
        Label = $t.Label
        Pattern = $t.Pattern
    }
}

# ---------- 第二遍：写入 ----------
foreach ($p in $pending) {
    $changed = $p.Old -ne $p.New
    $mark = if ($changed) { '改动' } else { '已经是' }
    Write-Host ("   [{0}] {1,-28} {2,-12} {3}" -f $mark, $p.Label, $(if($changed){"$($p.Old) → $($p.New)"}else{$p.New}), $p.File)

    if ($changed -and -not $DryRun) {
        # ${1} 前缀 + 新版本 + ${3} 后缀，其余内容原样保留
        $replacement = '${1}' + $p.New + '${3}'
        $newText = [regex]::Replace($p.Text, $p.Pattern, $replacement, 'None')
        # 统一按 UTF-8 无 BOM 写回（与仓库现有编码一致，避免 BOM 造成 diff 噪音）
        [System.IO.File]::WriteAllText($p.Path, $newText, (New-Object System.Text.UTF8Encoding($false)))
    }
}

Write-Host ""
if ($DryRun) {
    Write-Host "   DryRun 结束，未写入。" -ForegroundColor Yellow
} else {
    Write-Host "   全部写入完成。建议接着执行：" -ForegroundColor Green
    Write-Host "     .\build.ps1        # 重新编译打包" -ForegroundColor DarkGray
    Write-Host "     git diff           # 确认改动" -ForegroundColor DarkGray
}

# ---------- 收尾检查：是否还有旧版本号残留（DryRun 时跳过，否则会误报待改文件）----------
if (-not $DryRun) {
    $oldVersions = $pending | ForEach-Object { $_.Old } | Sort-Object -Unique
    $targetPaths = $pending | ForEach-Object { $_.Path }
    foreach ($old in $oldVersions) {
        if ($old -eq $Version) { continue }
        $leftover = Get-ChildItem $root -Recurse -File -Include *.cs, *.csproj, *.md, *.txt -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notmatch '\\bin\\|\\obj\\|\\\.git\\|\\dist\\' -and $targetPaths -notcontains $_.FullName } |
            Select-String -SimpleMatch $old -ErrorAction SilentlyContinue
        if ($leftover) {
            Write-Host ""
            Write-Host "   提示: 旧版本号 $old 仍出现在以下位置（更新日志等历史记录，按需处理）：" -ForegroundColor Yellow
            $leftover | ForEach-Object { Write-Host "     $($_.Path):$($_.LineNumber)" -ForegroundColor Yellow }
        }
    }
}
Write-Host ""
