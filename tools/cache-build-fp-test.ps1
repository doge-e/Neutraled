<#
回归测试：开发布局（dotnet gui\bin\Release\net9.0-windows\ntl-gui.dll）下，
部署签名的 build= 项必须反映 **ntl-gui.dll 自身** 的重建，而不是 dotnet 宿主 exe。

现象：Cache.BuilderFingerprint() 用 Environment.ProcessPath，
  · 开发布局 → 指向 dotnet.exe（长度+mtime 固定）⇒ 改 builder 源码、重建 dll 后签名不变
    ⇒ --launch / --deploy 命中旧缓存、静默用旧注入补丁（唯一绕法 --force）
  · 单文件发布 → 指向发布 exe 本身（正确）

断言：
  S1 开发布局 --cache-check 能拿到 16 位状态签名（基线）
  S2 只改 ntl-gui.dll 的修改时间（内容不动）后，状态签名必须变化
      （修复前：签名不变 → FAIL；它说明 build= 没算 dll）
  S2b 只改 ntl-builder.dll 的修改时间后，状态签名必须变化
      （部署/注入逻辑真正在 ntl-builder.dll 里；只算入口程序集时这里不变 —— 实测确认过）
  S3 恢复 mtime 后，状态签名必须回到基线（证明变化来自 dll 指纹，不是随机/缓存）

用法：
  pwsh -File tools\cache-build-fp-test.ps1
  pwsh -File tools\cache-build-fp-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
退出码：0 通过；1 失败；2 环境不满足。
#>
param([string]$DotnetRoot = "")
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$repo = Split-Path -Parent $PSScriptRoot
$devDll = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.dll'
$builderDll = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-builder.dll'

function Resolve-Dotnet {
    $candidates = @()
    if ($DotnetRoot) { $candidates += (Join-Path $DotnetRoot 'dotnet.exe') }
    if ($env:DOTNET_ROOT) { $candidates += (Join-Path $env:DOTNET_ROOT 'dotnet.exe') }
    $candidates += (Join-Path $env:USERPROFILE '.dotnet\dotnet.exe')
    foreach ($p in $candidates) { if ($p -and (Test-Path -LiteralPath $p)) { return $p } }
    $cmd = Get-Command dotnet.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

function Get-StatusSig([string]$text) {
    $m = [regex]::Match($text, '(?m)^\s*(?:状态签名|state signature)\s*:\s*([0-9a-fA-F]{16})')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Invoke-CacheCheck([string]$dllPath) {
    $out = & $script:dotnet $dllPath --cache-check 2>&1 | Out-String
    return @{ Text = $out; Code = $LASTEXITCODE }
}

$fail = 0
function Assert([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { Write-Host ("PASS  " + $name + "  " + $detail) }
    else { Write-Host ("FAIL  " + $name + "  " + $detail); $script:fail++ }
}

Write-Host "===== 缓存 build 指纹回归测试（开发布局） ====="
if (-not (Test-Path -LiteralPath $devDll)) {
    Write-Host "缺少开发构建产物: $devDll"
    Write-Host "先运行: dotnet build gui\Neutraled.Gui.csproj -c Release"
    exit 2
}
$script:dotnet = Resolve-Dotnet
if (-not $script:dotnet) { Write-Host '找不到 dotnet.exe'; exit 2 }
$env:DOTNET_ROOT = Split-Path -Parent $script:dotnet
Write-Host ("dotnet : " + $script:dotnet)
Write-Host ("dev dll: " + $devDll)

$file = Get-Item -LiteralPath $devDll
$orig = $file.LastWriteTimeUtc
try {
    $base = Invoke-CacheCheck $devDll
    $baseSig = Get-StatusSig $base.Text
    Assert 'S1 开发布局状态签名可读' ($base.Code -eq 0 -and $baseSig -ne '') ("sig=" + $baseSig)

    # S2：只动 ntl-gui.dll 的 mtime（内容不变）
    $file.LastWriteTimeUtc = $orig.AddHours(3)
    try {
        $touched = Invoke-CacheCheck $devDll
        $touchedSig = Get-StatusSig $touched.Text
    }
    finally {
        $file.LastWriteTimeUtc = $orig
    }
    Assert 'S2 改 ntl-gui.dll mtime 后状态签名变化（修复前不变）' ($touchedSig -ne '' -and $touchedSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $touchedSig)

    # S2b：只动 ntl-builder.dll 的 mtime（部署/注入逻辑真正所在）
    if (Test-Path -LiteralPath $builderDll) {
        $bFile = Get-Item -LiteralPath $builderDll
        $bOrig = $bFile.LastWriteTimeUtc
        try {
            $bFile.LastWriteTimeUtc = $bOrig.AddHours(3)
            try {
                $bTouched = Invoke-CacheCheck $devDll
                $bTouchedSig = Get-StatusSig $bTouched.Text
            }
            finally {
                $bFile.LastWriteTimeUtc = $bOrig
            }
            Assert 'S2b 改 ntl-builder.dll mtime 后状态签名变化（修复前不变）' ($bTouchedSig -ne '' -and $bTouchedSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $bTouchedSig)
        }
        finally { $bFile.LastWriteTimeUtc = $bOrig }
    }
    else { Write-Host ("SKIP  S2b 缺 " + $builderDll) }

    $restored = Invoke-CacheCheck $devDll
    $restoredSig = Get-StatusSig $restored.Text
    Assert 'S3 恢复 mtime 后签名回到基线' ($restoredSig -eq $baseSig) ("restored=" + $restoredSig + " base=" + $baseSig)
}
finally {
    $file.LastWriteTimeUtc = $orig
}

Write-Host ''
if ($fail -eq 0) { Write-Host '结果: 全部通过'; exit 0 }
Write-Host ("结果: " + $fail + " 项失败")
exit 1
