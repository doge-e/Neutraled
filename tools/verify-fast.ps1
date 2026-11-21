<#
非破坏性快速验证入口（缓存指纹回归 + 脚本语法 + 自测证据门禁）

本入口**刻意不做**以下事情（避免误伤开发环境与用户数据）：
  · 不部署（不调用 ntl-gui.exe --deploy）
  · 不启动游戏（不 Start-Process steam://rungameid/...）
  · 不覆盖 bin\ntl-gui.exe、不替换正式发布目录、不打 tag、不推送
  · 不修改存档 / dr.ini / mods / mods.off / index
  · 不修改仓库构建产物（两个缓存测试在 %TEMP% 的副本布局上跑，自测只读 data.win）

包含的检查：
  1) tools\*.ps1 语法检查（Parser::ParseFile，逐个文件报告）
  2) tools\cache-asset-root-test.ps1   发布/安装布局 api 指纹回归（T1–T5）
  3) tools\cache-build-fp-test.ps1     开发布局 build 指纹回归（S1/S2/S2b/S3）
  4) tools\selftest-identity-test.ps1  mapedit 自测程序集身份回归（旧 dll / 源码更新后必须拒绝运行，不得输出假 PASS）
  5) tools\selftest-gate.ps1           mapedit 全量自测证据门禁（fail-closed：退出码 + 21 组契约下限 + 零断言失败 + 无 STALE-OVERRIDE + 身份 GUARD ok）
  -IncludePackage 时额外跑：
  6) tools\package-swap-rollback-test.ps1  发布目录替换的回滚保护（全部输出在 %TEMP%，会真实跑一次 package.ps1，较慢）

门禁语义（fail-closed）：
  · 每个子脚本的输出落独立日志（$LogDir\NN-*.log），互不覆盖，身份回归的结论不会被后续步骤覆盖
  · 除退出码外还断言结论行：身份回归必须出现 SELFTEST-CONTENT-IDENTITY: N/N PASS，
    证据门禁必须出现 SELFTEST-GATE PASS；缺失/结论行不足即判该项失败
  · 子脚本退出码 0 但结论行不满足时同样判失败（不信任退出码单一口径）
  · 门禁脚本自身已核对：组数/每组 MinChecks/断言总数/零 FAIL/无 --allow-stale 强跑

完整部署验证请用 tools\verify-all.ps1（它会部署、启动游戏并按章跑剧情），
那属于破坏性/长流程验证，不在本入口范围。

用法：
  pwsh -File tools\verify-fast.ps1
  pwsh -File tools\verify-fast.ps1 -IncludePackage
  pwsh -File tools\verify-fast.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\verify-fast.ps1 -LogDir 'D:\tmp\vf'
退出码：0 全部通过；1 有失败；2 环境不满足。
#>
param(
    [switch]$IncludePackage,
    [string]$DotnetRoot = "",
    [string]$LogDir = ""
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$script:fail = 0
$script:results = @()
$script:logDir = if ($LogDir) { $LogDir } else { Join-Path $env:TEMP ('ntl-verify-fast-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
if (-not (Test-Path -LiteralPath $script:logDir)) { New-Item -ItemType Directory -Force -Path $script:logDir | Out-Null }

function Report([string]$name, [int]$code, [string]$detail) {
    $ok = ($code -eq 0)
    if (-not $ok) { $script:fail++ }
    $script:results += [pscustomobject]@{ Name = $name; Pass = $ok; Exit = $code; Detail = $detail }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    Write-Host ("[" + $tag + "] " + $name + "  exit=" + $code + "  " + $detail)
}

$total = if ($IncludePackage) { 6 } else { 5 }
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

# ---------- 子脚本执行（落日志 + 结论行断言） ----------
function Invoke-ChildScript([string]$name, [string]$file, [string[]]$extra, [string]$logName, [string[]]$require) {
    Write-Host ''
    Write-Host ("===== 运行 " + $name + " =====")
    if (-not (Test-Path -LiteralPath $file)) { Report $name 2 ('缺少脚本 ' + $file); return }
    $logPath = $null
    if ($logName) { $logPath = Join-Path $script:logDir ($logName + '.log') }
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $file) + $extra
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    $code = 2
    try {
        if ($logPath) {
            if (Test-Path -LiteralPath $logPath) { Remove-Item -LiteralPath $logPath -Force }
            & powershell.exe @a 2>&1 | ForEach-Object { $_.ToString() } | Tee-Object -FilePath $logPath | Out-Host
            $code = $LASTEXITCODE
        }
        else {
            & powershell.exe @a
            $code = $LASTEXITCODE
        }
    }
    finally { $ErrorActionPreference = $prev }

    $problems = @()
    if ($logPath) {
        if (-not (Test-Path -LiteralPath $logPath)) {
            $problems += '日志文件未生成'
        }
        else {
            $text = [System.IO.File]::ReadAllText($logPath)
            if (-not $text.Trim()) { $problems += '日志为空' }
            foreach ($rx in $require) {
                if (-not [regex]::IsMatch($text, $rx)) { $problems += ('未匹配结论行 /' + $rx + '/') }
            }
        }
    }
    if ($problems.Count -gt 0) {
        $reportCode = if ($code -eq 0) { 1 } else { $code }
        Report $name $reportCode ('子脚本 exit=' + $code + '，但证据不足: ' + ($problems -join '；') + '  log=' + $logPath)
        return
    }
    $detail = ''
    if ($logPath) { $detail = ('log=' + $logPath) }
    Report $name $code $detail
}

$dotnetArg = @()
if ($DotnetRoot) { $dotnetArg = @('-DotnetRoot', $DotnetRoot) }

Invoke-ChildScript '缓存 asset 根指纹回归' (Join-Path $toolsDir 'cache-asset-root-test.ps1') $dotnetArg '02-cache-asset-root' @()
Invoke-ChildScript '缓存 build 指纹回归' (Join-Path $toolsDir 'cache-build-fp-test.ps1') $dotnetArg '03-cache-build-fp' @()
Invoke-ChildScript '自测程序集身份回归' (Join-Path $toolsDir 'selftest-identity-test.ps1') $dotnetArg '04-selftest-identity' @('(?m)^SELFTEST-CONTENT-IDENTITY: (\d+)/\1 PASS\r?$')
Invoke-ChildScript '自测证据门禁（fail-closed）' (Join-Path $toolsDir 'selftest-gate.ps1') $dotnetArg '05-selftest-gate' @('(?m)^SELFTEST-GATE PASS\r?$')

if ($IncludePackage) {
    Invoke-ChildScript '发布目录替换回滚保护' (Join-Path $toolsDir 'package-swap-rollback-test.ps1') @() '06-package-swap-rollback' @()
}

Write-Host ''
$bad = @($script:results | Where-Object { -not $_.Pass })
if ($bad.Count -eq 0) {
    Write-Host ("结果: " + $script:results.Count + "/" + $script:results.Count + " PASS") -ForegroundColor Green
    Write-Host ("日志目录: " + $script:logDir)
    Write-Host '（未部署、未启动游戏、未修改 bin/ 与正式发布目录）'
    exit 0
}
Write-Host ("结果: " + ($script:results.Count - $bad.Count) + "/" + $script:results.Count + " PASS，" + $bad.Count + " FAIL") -ForegroundColor Red
$bad | ForEach-Object { Write-Host ("  FAIL: " + $_.Name + "  exit=" + $_.Exit + "  " + $_.Detail) -ForegroundColor Red }
Write-Host ("日志目录: " + $script:logDir)
exit 1
