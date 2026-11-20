<#
自测程序集身份回归（任务 10）

验证 mapedit 自测在「实际加载的 ntl-mapedit.dll 与当前源码不一致」时**拒绝运行**，
而不是静默输出假 PASS（任务 09 实测：gui/bin 下躺着一份旧 dll 时，新加的 15 条 dpiplace
断言一条没跑，进程仍打印 MAPEDIT-TEST PASS 并返回 0）。

覆盖场景（全部在 %TEMP% 的隔离副本上跑；不碰仓库构建产物、不碰 bin\ntl-gui.exe、
不碰存档 / dr.ini / mods / index）：
  1) 仓库内正常放行：GUARD ok + freshness=fresh + MAPEDIT-TEST PASS
  2) 隔离 harness 造「源码比 dll 新」→ 退出码 3，且不得出现 MAPEDIT-TEST PASS
  3) 同一 harness 加 --allow-stale → 退出码 0，日志带 STALE-OVERRIDE
  4) 删掉 harness 里的源码树 → 退出码 0，freshness=no-source-tree（发布版/仓库外不误报）
  5) --expect-assembly 指向不存在的路径 → 退出码 3
  6) 旧程序集（-OldAssembly，可选）→ 退出码 3，GUARD problem 指出缺 SelfTestIdentity

用法：
  pwsh -File tools\selftest-identity-test.ps1
  pwsh -File tools\selftest-identity-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
  pwsh -File tools\selftest-identity-test.ps1 -OldAssembly 'C:\tmp\old\ntl-mapedit.dll'

生成一份旧程序集（用于场景 6）：
  git archive --format=tar -o old.tar 127d9b9
  tar -xf old.tar -C <dir>
  $env:NTL_UTMT_DIR='<gameRoot>\UTMT'
  dotnet build <dir>\mapedit\src\ntl-mapedit\ntl-mapedit.csproj -c Release
退出码：0 全部通过；1 有失败；2 环境不满足。
#>
param(
    [string]$DotnetRoot = '',
    [string]$OldAssembly = ''
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repoRoot = Split-Path -Parent $toolsDir
$gameRoot = Split-Path -Parent $repoRoot
$bin = Join-Path $repoRoot 'gui\bin\Release\net9.0-windows'
$exe = Join-Path $bin 'ntl-gui.exe'
$dll = Join-Path $bin 'ntl-mapedit.dll'
$src = Join-Path $gameRoot 'chapter1_windows\data.win'

if (-not (Test-Path -LiteralPath $exe)) { Write-Host ('[FAIL] 缺少 ' + $exe + '（先构建 gui/Neutraled.Gui.csproj）') -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $dll)) { Write-Host ('[FAIL] 缺少 ' + $dll + '（先构建 gui/Neutraled.Gui.csproj）') -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $src)) { Write-Host ('[FAIL] 缺少 ' + $src) -ForegroundColor Red; exit 2 }

if ($DotnetRoot) { $env:DOTNET_ROOT = $DotnetRoot }
elseif (-not $env:DOTNET_ROOT) {
    $guess = Join-Path $env:USERPROFILE '.dotnet'
    if (Test-Path -LiteralPath $guess) { $env:DOTNET_ROOT = $guess }
}

$script:fail = 0
$script:total = 0
$script:work = Join-Path $env:TEMP ('ntl-selftest-identity-' + $PID)
New-Item -ItemType Directory -Force -Path $script:work | Out-Null

function Report([string]$name, [bool]$ok, [string]$detail) {
    $script:total++
    if (-not $ok) { $script:fail++ }
    $tag = if ($ok) { 'PASS' } else { 'FAIL' }
    $color = if ($ok) { 'Green' } else { 'Red' }
    Write-Host ('[' + $tag + '] ' + $name + '  ' + $detail) -ForegroundColor $color
}

function Run-Case([string]$exePath, [string[]]$arguments, [string]$logName) {
    $log = Join-Path $script:work $logName
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try { & $exePath @arguments *> $log; $code = $LASTEXITCODE }
    finally { $ErrorActionPreference = $prev }
    $text = ''
    if (Test-Path -LiteralPath $log) { $text = Get-Content -LiteralPath $log -Raw }
    return [pscustomobject]@{ Code = $code; Text = $text; Log = $log }
}

$workDir = Join-Path $script:work 'fixture'
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

Write-Host ('===== 自测程序集身份回归（工作目录 ' + $script:work + '） =====')
Write-Host ''

# ---------- 1) 仓库内正常放行 ----------
$r1 = Run-Case $exe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case1-repo.log'
$ok1 = ($r1.Code -eq 0) -and ($r1.Text -match 'GUARD ok') -and ($r1.Text -match 'freshness=fresh') -and ($r1.Text -match 'MAPEDIT-TEST PASS')
$d1 = 'exit=' + $r1.Code
if (-not $ok1) {
    if ($r1.Text -match 'freshness=stale') { $d1 += '（gui/bin 下的 ntl-mapedit.dll 比源码旧：dotnet build gui/Neutraled.Gui.csproj -c Release）' }
    elseif ($r1.Text -notmatch 'MAPEDIT-TEST PASS') { $d1 += '（没有 MAPEDIT-TEST PASS）' }
}
Report '仓库内正常放行（fresh + PASS）' $ok1 $d1

# ---------- 准备隔离 harness ----------
$harness = Join-Path $script:work 'harness'
Copy-Item -LiteralPath $bin -Destination $harness -Recurse -Force
$hExe = Join-Path $harness 'ntl-gui.exe'
$hDll = Join-Path $harness 'ntl-mapedit.dll'
$dllTime = (Get-Item -LiteralPath $hDll).LastWriteTimeUtc
$fakeProj = Join-Path $harness 'mapedit\src\ntl-mapedit'
New-Item -ItemType Directory -Force -Path $fakeProj | Out-Null
$fakeFile = Join-Path $fakeProj 'MapeditSelfTest.cs'
Copy-Item -LiteralPath (Join-Path $repoRoot 'mapedit\src\ntl-mapedit\MapeditSelfTest.cs') -Destination $fakeFile -Force
(Get-Item -LiteralPath $fakeFile).LastWriteTimeUtc = $dllTime.AddMinutes(5)
Write-Host ('  harness: ' + $harness + '（dll ' + $dllTime.ToString('o') + '，伪装源码 +5 分钟）')

# ---------- 2) 源码比 dll 新 → 拒绝 ----------
$r2 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case2-stale.log'
$ok2 = ($r2.Code -eq 3) -and ($r2.Text -match 'freshness=stale') -and ($r2.Text -notmatch 'MAPEDIT-TEST PASS')
Report '源码比 dll 新 → 退出码 3 且不出现 PASS' $ok2 ('exit=' + $r2.Code)

# ---------- 3) --allow-stale 显式覆盖 ----------
$r3 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity', '--allow-stale') 'case3-override.log'
$ok3 = ($r3.Code -eq 0) -and ($r3.Text -match 'STALE-OVERRIDE')
Report '--allow-stale 放行并留 STALE-OVERRIDE 记号' $ok3 ('exit=' + $r3.Code)

# ---------- 4) 找不到源码树 → 降级放行（不误报） ----------
Remove-Item -LiteralPath (Join-Path $harness 'mapedit') -Recurse -Force
$r4 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity') 'case4-nosource.log'
$ok4 = ($r4.Code -eq 0) -and ($r4.Text -match 'freshness=no-source-tree') -and ($r4.Text -match 'MAPEDIT-TEST PASS')
Report '无源码树 → 降级放行（发布版/仓库外不误报）' $ok4 ('exit=' + $r4.Code)

# ---------- 5) --expect-assembly 指向错误路径 ----------
$missing = Join-Path $script:work 'missing\ntl-mapedit.dll'
$r5 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'identity', '--expect-assembly', $missing) 'case5-expect.log'
$ok5 = ($r5.Code -eq 3) -and ($r5.Text -match '--expect-assembly 不一致')
Report '--expect-assembly 路径不符 → 退出码 3' $ok5 ('exit=' + $r5.Code)

# ---------- 6) 旧程序集（可选） ----------
if ($OldAssembly -and (Test-Path -LiteralPath $OldAssembly)) {
    Copy-Item -LiteralPath $OldAssembly -Destination $hDll -Force
    $r6 = Run-Case $hExe @('mapedit', 'mapedit-test', $src, $workDir, '--filter', 'ui-feedback') 'case6-olddll.log'
    $ok6 = ($r6.Code -eq 3) -and ($r6.Text -match 'GUARD problem') -and ($r6.Text -notmatch 'MAPEDIT-TEST PASS')
    Report '旧程序集（缺 SelfTestIdentity）→ 退出码 3' $ok6 ('exit=' + $r6.Code)
} else {
    Write-Host '[SKIP] 旧程序集场景（未提供 -OldAssembly；生成方法见脚本头注释）' -ForegroundColor Yellow
}

Write-Host ''
$passed = $script:total - $script:fail
if ($script:fail -eq 0) {
    Write-Host ('SELFTEST-IDENTITY: ' + $passed + '/' + $script:total + ' PASS') -ForegroundColor Green
    Write-Host ('日志: ' + $script:work)
    exit 0
}
Write-Host ('SELFTEST-IDENTITY: ' + $passed + '/' + $script:total + ' PASS，' + $script:fail + ' FAIL') -ForegroundColor Red
Write-Host ('日志: ' + $script:work)
exit 1
