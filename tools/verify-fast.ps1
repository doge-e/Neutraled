<#
非破坏性快速验证入口（缓存指纹回归 + 脚本语法）

本入口**刻意不做**以下事情（避免误伤开发环境与用户数据）：
  · 不部署（不调用 ntl-gui.exe --deploy）
  · 不启动游戏（不 Start-Process steam://rungameid/...）
  · 不覆盖 bin\ntl-gui.exe、不替换正式发布目录、不打 tag、不推送
  · 不修改存档 / dr.ini / mods / mods.off / index
  · 不修改仓库构建产物（两个缓存测试都在 %TEMP% 的副本布局上跑）

包含的检查：
  1) tools\*.ps1 语法检查（Parser::ParseFile，逐个文件报告）
  2) tools\cache-asset-root-test.ps1   发布/安装布局 api 指纹回归（T1–T5）
  3) tools\cache-build-fp-test.ps1     开发布局 build 指纹回归（S1/S2/S2b/S3）
  4) tools\selftest-identity-test.ps1  mapedit 自测程序集身份回归（旧 dll / 源码更新后必须拒绝运行，不得输出假 PASS）
  -IncludePackage 时额外跑：
  5) tools\package-swap-rollback-test.ps1  发布目录替换的回滚保护（全部输出在 %TEMP%，会真实跑一次 package.ps1，较慢）

完整部署验证请用 tools\verify-all.ps1（它会部署、启动游戏并按章跑剧情），
那属于破坏性/长流程验证，不在本入口范围。

用法：
  pwsh -File tools\verify-fast.ps1
  pwsh -File tools\verify-fast.ps1 -IncludePackage
  pwsh -File tools\verify-fast.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
退出码：0 全部通过；1 有失败；2 环境不满足。
#>
param(
    [switch]$IncludePackage,
    [string]$DotnetRoot = ""
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$script:fail = 0
$script:results = @()

function Report([string]$name, [int]$code, [string]$detail) {
    $ok = ($code -eq 0)
    if (-not $ok) { $script:fail++ }
    $script:results += [pscustomobject]@{ Name = $name; Pass = $ok; Exit = $code; Detail = $detail }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("[" + $tag + "] " + $name + "  exit=" + $code + "  " + $detail)
}

$total = if ($IncludePackage) { 5 } else { 4 }
Write-Host ("===== 非破坏性快速验证（" + $total + " 项，不部署/不启动游戏） =====")

# ---------- 1) 脚本语法检查 ----------
Write-Host ''
Write-Host "[1/$total] 脚本语法检查"
$scripts = @(Get-ChildItem -LiteralPath $toolsDir -Filter '*.ps1' -File | Sort-Object Name)
$synBad = @()
foreach ($s in $scripts) {
    $errs = $null
    $tokens = $null
    [System.Management.Automation.Language.Parser]::ParseFile($s.FullName, [ref]$tokens, [ref]$errs) | Out-Null
    if ($errs -and $errs.Count -gt 0) {
        $synBad += $s.Name
        $errs | Select-Object -First 3 | ForEach-Object {
            Write-Host ("      " + $s.Name + ":" + $_.Extent.StartLineNumber + "  " + $_.Message) -ForegroundColor Red
        }
    }
}
if ($synBad.Count -eq 0) { Report '语法检查' 0 ($scripts.Count.ToString() + ' 个 .ps1') }
else { Report '语法检查' 1 ('失败: ' + ($synBad -join ', ')) }

# ---------- 子脚本执行 ----------
function Invoke-ChildScript([string]$name, [string]$file, [string[]]$extra) {
    Write-Host ''
    Write-Host ("===== 运行 " + $name + " =====")
    if (-not (Test-Path -LiteralPath $file)) { Report $name 2 ('缺少脚本 ' + $file); return }
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file) + $extra
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & powershell.exe @a
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    Report $name $code ''
}

$dotnetArg = @()
if ($DotnetRoot) { $dotnetArg = @('-DotnetRoot', $DotnetRoot) }

Invoke-ChildScript '缓存 asset 根指纹回归' (Join-Path $toolsDir 'cache-asset-root-test.ps1') $dotnetArg
Invoke-ChildScript '缓存 build 指纹回归' (Join-Path $toolsDir 'cache-build-fp-test.ps1') $dotnetArg
Invoke-ChildScript '自测程序集身份回归' (Join-Path $toolsDir 'selftest-identity-test.ps1') $dotnetArg

if ($IncludePackage) {
    Invoke-ChildScript '发布目录替换回滚保护' (Join-Path $toolsDir 'package-swap-rollback-test.ps1') @()
}

Write-Host ''
$bad = @($script:results | Where-Object { -not $_.Pass })
if ($bad.Count -eq 0) {
    Write-Host ("结果: " + $script:results.Count + "/" + $script:results.Count + " PASS") -ForegroundColor Green
    Write-Host '（未部署、未启动游戏、未修改 bin/ 与正式发布目录）'
    exit 0
}
Write-Host ("结果: " + ($script:results.Count - $bad.Count) + "/" + $script:results.Count + " PASS，" + $bad.Count + " FAIL") -ForegroundColor Red
$bad | ForEach-Object { Write-Host ("  FAIL: " + $_.Name + "  exit=" + $_.Exit + "  " + $_.Detail) -ForegroundColor Red }
exit 1
