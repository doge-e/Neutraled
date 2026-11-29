# Neutraled release rollback protection test (task 03)
# Verifies that tools\package.ps1 does not lose the live directory when "the old artifact has been moved away and staging cannot be moved in";
# and that a failed restore keeps the backup and staging and clearly reports all three paths.
# Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\package-swap-rollback-test.ps1 [-Base <existing Neutraled-x.y.z dir>] [-Work <work root>]
#   When -Base is omitted, package once normally into <Work>\base\release first, as the "existing live artifact"
# All output lands in -Work (default %TEMP%\ntl-rollback-<timestamp>); the repository, bin/, and the live release directory are never touched.
param(
    [string]$Base = '',
    [string]$Work = ''
)
$ErrorActionPreference = 'Stop'
$N = Split-Path $PSScriptRoot -Parent
$pkg = Join-Path $PSScriptRoot 'package.ps1'
if ([string]::IsNullOrWhiteSpace($Work)) { $Work = Join-Path $env:TEMP ('ntl-rollback-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
New-Item -ItemType Directory -Force -Path $Work | Out-Null

function Parse-Version([string]$proj) {
    $raw = [System.IO.File]::ReadAllText($proj)
    $m = [regex]::Match($raw, '<Version>\s*([0-9][^<]*?)\s*</Version>')
    if (-not $m.Success) { throw ('no <Version> in ' + $proj) }
    return $m.Groups[1].Value.Trim()
}
$ver = Parse-Version (Join-Path $N 'gui\Neutraled.Gui.csproj')
$leaf = 'Neutraled-' + $ver

function Fp([string]$dir) {
    $exe = Join-Path $dir 'install\ntl-gui.exe'
    $hasDir = Test-Path -LiteralPath $dir
    $files = @()
    if ($hasDir) { $files = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force -ErrorAction SilentlyContinue) }
    $exeLen = 0; $exeSha = ''
    if ($hasDir -and (Test-Path -LiteralPath $exe)) { $exeLen = (Get-Item -LiteralPath $exe).Length; $exeSha = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash }
    [pscustomobject]@{
        Exists = $hasDir
        Files  = $files.Count
        Bytes  = [long](($files | Measure-Object Length -Sum).Sum)
        ExeLen = $exeLen
        ExeSha = $exeSha
        Mtime  = $(if ($hasDir) { (Get-Item -LiteralPath $dir).LastWriteTime } else { $null })
    }
}

function Pkg([string]$out, [string[]]$extra) {
    # A non-zero child exit turns stderr into NativeCommandError; Stop must be disabled temporarily here or the test script itself aborts
    $a = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $pkg, '-Out', $out) + $extra
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $txt = (& powershell @a 2>&1 | Out-String)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    [pscustomobject]@{ Exit = $code; Text = $txt }
}

$script:results = @()
function Check([string]$name, [bool]$pass, [string]$detail) {
    $script:results += [pscustomobject]@{ Name = $name; Pass = $pass; Detail = $detail }
    $tag = if ($pass) { 'PASS' } else { 'FAIL' }
    Write-Host ('  [' + $tag + '] ' + $name + '  ' + $detail)
}

function Dirs([string]$out, [string]$pattern) {
    @(Get-ChildItem -LiteralPath $out -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -like $pattern })
}

Write-Host '===== 发布回滚保护测试 =====' -ForegroundColor Cyan
Write-Host ('  project : ' + $N)
Write-Host ('  version : ' + $ver)
Write-Host ('  work    : ' + $Work)

# ---- 0) Prepare the baseline artifact ----
if ([string]::IsNullOrWhiteSpace($Base)) {
    Write-Host ''; Write-Host '[0] 首次正常打包，生成基准产物 ...'
    $bOut = Join-Path $Work 'base\release'
    $r0 = Pkg $bOut @()
    if ($r0.Exit -ne 0) { Write-Host $r0.Text; throw 'base package failed' }
    $Base = Join-Path $bOut $leaf
}
if (-not (Test-Path -LiteralPath $Base)) { throw ('base not found: ' + $Base) }
$baseFp = Fp $Base
Write-Host ('  base    : ' + $Base)
Write-Host ('            files=' + $baseFp.Files + ' bytes=' + $baseFp.Bytes + ' exe=' + $baseFp.ExeLen + ' sha=' + $baseFp.ExeSha.Substring(0, 16))

function Seed([string]$out) {
    New-Item -ItemType Directory -Force -Path $out | Out-Null
    Copy-Item -LiteralPath $Base -Destination (Join-Path $out $leaf) -Recurse -Force
    return (Join-Path $out $leaf)
}

# ---- A) Normal package: the old artifact becomes a backup, the new artifact takes its place ----
Write-Host ''; Write-Host '[A] 正常打包（旧产物 -> .bak，新产物就位）'
$aOut = Join-Path $Work 'A\release'
$aRel = Seed $aOut
$aBefore = Fp $aRel
$rA = Pkg $aOut @()
$aAfter = Fp $aRel
$aBak = Dirs $aOut ($leaf + '.bak-*')
$aStage = Dirs $aOut '.staging-*'
Check 'A 退出码 0' ($rA.Exit -eq 0) ('exit=' + $rA.Exit)
Check 'A 新产物就位（文件数 > 0）' ($aAfter.Exists -and $aAfter.Files -gt 0) ('files=' + $aAfter.Files)
Check 'A 旧产物已转备份' ($aBak.Count -eq 1) ('bak=' + $aBak.Count)
Check 'A 无 staging 残留' ($aStage.Count -eq 0) ('staging=' + $aStage.Count)

# ---- B) Build-phase failure: the existing live artifact stays unchanged ----
Write-Host ''; Write-Host '[B] 构建阶段失败（-NoPublish）：已有产物必须不变'
$bOut = Join-Path $Work 'B\release'
$bRel = Seed $bOut
$bBefore = Fp $bRel
$rB = Pkg $bOut @('-NoPublish')
$bAfter = Fp $bRel
$bBak = Dirs $bOut ($leaf + '.bak-*')
$bStage = Dirs $bOut '.staging-*'
Check 'B 退出码 1' ($rB.Exit -eq 1) ('exit=' + $rB.Exit)
Check 'B 正式目录仍在原位' $bAfter.Exists ('exists=' + $bAfter.Exists)
Check 'B 文件数不变' ($bAfter.Files -eq $bBefore.Files) ($bBefore.Files.ToString() + ' -> ' + $bAfter.Files)
Check 'B 总字节不变' ($bAfter.Bytes -eq $bBefore.Bytes) ($bBefore.Bytes.ToString() + ' -> ' + $bAfter.Bytes)
Check 'B exe SHA 不变' ($bAfter.ExeSha -eq $bBefore.ExeSha) ($bBefore.ExeSha.Substring(0, 16) + ' -> ' + $bAfter.ExeSha.Substring(0, 16))
Check 'B 目录时间戳不变（同一目录）' ($bAfter.Mtime -eq $bBefore.Mtime) ($bBefore.Mtime.ToString() + ' -> ' + $bAfter.Mtime)
Check 'B 未产生 .bak' ($bBak.Count -eq 0) ('bak=' + $bBak.Count)
Check 'B 无 staging 残留' ($bStage.Count -eq 0) ('staging=' + $bStage.Count)

# ---- C) Simulate a staging move-in failure: the original live directory must be restored automatically ----
Write-Host ''; Write-Host '[C] 模拟 staging 移入失败（-FailAt swap）：必须自动恢复原正式目录'
$cOut = Join-Path $Work 'C\release'
$cRel = Seed $cOut
$cBefore = Fp $cRel
$rC = Pkg $cOut @('-FailAt', 'swap')
$cAfter = Fp $cRel
$cBak = Dirs $cOut ($leaf + '.bak-*')
$cStage = Dirs $cOut '.staging-*'
Check 'C 退出码 1' ($rC.Exit -eq 1) ('exit=' + $rC.Exit)
Check 'C 消息声明已恢复' ($rC.Text -match '已恢复原正式目录') ('msg=' + (($rC.Text -split [char]10 | Where-Object { $_ -match '\[package\]' } | Select-Object -First 1).Trim()))
Check 'C 正式目录存在' $cAfter.Exists ('exists=' + $cAfter.Exists)
Check 'C 文件数一致' ($cAfter.Files -eq $cBefore.Files) ($cBefore.Files.ToString() + ' -> ' + $cAfter.Files)
Check 'C 总字节一致' ($cAfter.Bytes -eq $cBefore.Bytes) ($cBefore.Bytes.ToString() + ' -> ' + $cAfter.Bytes)
Check 'C exe SHA 一致（与替换前）' ($cAfter.ExeSha -eq $cBefore.ExeSha) ($cBefore.ExeSha.Substring(0, 16) + ' -> ' + $cAfter.ExeSha.Substring(0, 16))
Check 'C 目录时间戳一致（同一目录被移回）' ($cAfter.Mtime -eq $cBefore.Mtime) ($cBefore.Mtime.ToString() + ' -> ' + $cAfter.Mtime)
Check 'C 备份已移回（无 .bak 残留）' ($cBak.Count -eq 0) ('bak=' + $cBak.Count)
Check 'C staging 已清理' ($cStage.Count -eq 0) ('staging=' + $cStage.Count)

# ---- D) Restore fails too: keep the backup and staging, report clearly, delete nothing ----
Write-Host ''; Write-Host '[D] 恢复也失败（-FailAt restore）：保留证据并报告三处路径'
$dOut = Join-Path $Work 'D\release'
$dRel = Seed $dOut
$dBefore = Fp $dRel
$rD = Pkg $dOut @('-FailAt', 'restore')
$dAfter = Fp $dRel
$dBak = Dirs $dOut ($leaf + '.bak-*')
$dStage = Dirs $dOut '.staging-*'
Check 'D 退出码 1' ($rD.Exit -eq 1) ('exit=' + $rD.Exit)
Check 'D 消息声明自动恢复失败' ($rD.Text -match '自动恢复失败') 'msg ok'
Check 'D 正式目录不存在' (-not $dAfter.Exists) ('exists=' + $dAfter.Exists)
Check 'D 备份被保留' ($dBak.Count -eq 1) ('bak=' + $dBak.Count)
Check 'D 备份内容完整（指纹 = 替换前）' ($dBak.Count -eq 1 -and (Fp $dBak[0].FullName).Files -eq $dBefore.Files -and (Fp $dBak[0].FullName).ExeSha -eq $dBefore.ExeSha) 'verified'
Check 'D staging 被保留' ($dStage.Count -eq 1) ('staging=' + $dStage.Count)
Check 'D 消息含三处路径' (($rD.Text -match [regex]::Escape($dRel)) -and ($rD.Text -match '备份=') -and ($rD.Text -match 'staging=')) 'paths in msg'

# ---- Summary ----
Write-Host ''
$fail = @($script:results | Where-Object { -not $_.Pass })
Write-Host ('===== ' + ($script:results.Count - $fail.Count) + '/' + $script:results.Count + ' PASS，' + $fail.Count + ' FAIL =====') -ForegroundColor $(if ($fail.Count -eq 0) { 'Green' } else { 'Red' })
if ($fail.Count -gt 0) { $fail | ForEach-Object { Write-Host ('  FAIL: ' + $_.Name + ' | ' + $_.Detail) -ForegroundColor Red } }
Write-Host ('  work: ' + $Work)
exit $(if ($fail.Count -eq 0) { 0 } else { 1 })