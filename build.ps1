<#
.SYNOPSIS
    编译并打包《自动五行剑》为可直接放进 BepInEx\plugins\ 的压缩包。

.DESCRIPTION
    1. dotnet build -c Release
    2. 生成 dist\<名称>_v<版本>.zip，内含：
           plugins/MCS_AutoFiveSword.dll
           logo.jpg
    版本号取自 src\AutoFiveSword.csproj。

.PARAMETER GameDir
    觅长生游戏根目录。不给则用 csproj 里的默认值。

.PARAMETER BepInExDir
    BepInEx 目录。不给则用 csproj 里的默认值。

.PARAMETER OutputDir
    输出目录，默认脚本同级 dist\。

.EXAMPLE
    .\build.ps1
.EXAMPLE
    .\build.ps1 -GameDir "D:\Steam\steamapps\common\觅长生"
#>
[CmdletBinding()]
param(
    [string]$GameDir,
    [string]$BepInExDir,
    [string]$OutputDir = (Join-Path $PSScriptRoot 'dist')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$root    = $PSScriptRoot
$proj    = Join-Path $root 'src\AutoFiveSword.csproj'
$dllName = 'MCS_AutoFiveSword.dll'
$modName = '自动五行剑'

if (-not (Test-Path $proj)) { throw "找不到项目文件: $proj" }

# 版本号从 csproj 读
$projText = [System.IO.File]::ReadAllText($proj, [System.Text.Encoding]::UTF8)
$m = [regex]::Match($projText, '<Version>([^<]+)</Version>')
$version = if ($m.Success) { $m.Groups[1].Value } else { '0.0.0' }

Write-Host ""
Write-Host "== 编译 $modName v$version ==" -ForegroundColor Cyan

# ---------- 1. 编译 ----------
$dotnetArgs = @('build', $proj, '-c', 'Release', '--nologo')
if ($GameDir)    { $dotnetArgs += "-p:GameDir=$GameDir" }
if ($BepInExDir) { $dotnetArgs += "-p:BepInExDir=$BepInExDir" }

$out = & dotnet @dotnetArgs 2>&1
$out | Where-Object { $_ -match 'error|错误|-> ' } | ForEach-Object { Write-Host "   $_" }

if ($LASTEXITCODE -ne 0) {
    Write-Host "   编译失败，中止" -ForegroundColor Red
    $out | Select-Object -Last 15 | ForEach-Object { Write-Host "   $_" -ForegroundColor Red }
    exit 1
}

$dll = Join-Path $root "src\bin\Release\$dllName"
if (-not (Test-Path $dll)) { throw "编译产物缺失: $dll" }
Write-Host ("   产物: {0} ({1:N1} KB)" -f $dllName, ((Get-Item $dll).Length / 1KB))

# ---------- 2. 暂存 ----------
$stage  = Join-Path ([System.IO.Path]::GetTempPath()) ("fivesword_" + [guid]::NewGuid().ToString('N').Substring(0, 8))
$plugDir = Join-Path $stage 'plugins'
New-Item -ItemType Directory -Path $plugDir -Force | Out-Null
Copy-Item $dll -Destination $plugDir -Force

$logo = Join-Path $root 'assets\logo.jpg'
if (Test-Path $logo) { Copy-Item $logo -Destination (Join-Path $stage 'logo.jpg') -Force }

# ---------- 3. 压缩（正斜杠，符合 zip 规范）----------
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }
$zip = Join-Path $OutputDir ("{0}_v{1}.zip" -f $modName, $version)
if (Test-Path $zip) { Remove-Item $zip -Force }

$fs   = [System.IO.File]::Open($zip, [System.IO.FileMode]::Create)
$arch = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
try {
    Get-ChildItem $stage -Recurse -File | ForEach-Object {
        $rel   = ($_.FullName.Substring($stage.Length + 1)) -replace '\\', '/'
        $entry = $arch.CreateEntry($rel, [System.IO.Compression.CompressionLevel]::Optimal)
        $entry.LastWriteTime = $_.LastWriteTime
        $es  = $entry.Open()
        $src = [System.IO.File]::OpenRead($_.FullName)
        try { $src.CopyTo($es) } finally { $src.Dispose(); $es.Dispose() }
    }
} finally {
    $arch.Dispose()
    $fs.Dispose()
}

# ---------- 4. 校验并清理 ----------
$archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
$entries = @($archive.Entries | Where-Object { $_.Length -gt 0 })
$badPath = @($entries | Where-Object { $_.FullName -match '\\' })
$archive.Dispose()
Remove-Item $stage -Recurse -Force -ErrorAction SilentlyContinue

Write-Host ""
Write-Host "   输出: $zip" -ForegroundColor Green
Write-Host ("   体积: {0:N1} KB | 文件数: {1}" -f ((Get-Item $zip).Length / 1KB), $entries.Count)
if ($badPath) {
    Write-Host ("   警告: {0} 个条目仍含反斜杠" -f $badPath.Count) -ForegroundColor Yellow
} else {
    Write-Host "   路径检查: 全部使用正斜杠" -ForegroundColor DarkGray
}
Write-Host "   用法: 解压到游戏根目录（plugins 会并入 BepInEx\plugins）" -ForegroundColor DarkGray
Write-Host ""
