<#
回归测试：开发布局（dotnet gui\bin\Release\net9.0-windows\ntl-gui.dll）下，
部署签名的 build= 项必须反映 **ntl-gui.dll / ntl-builder.dll 自身** 的重建，
而不是 dotnet 宿主 exe，也不能只算入口程序集。

现象（修复前）：
  · Cache.BuilderFingerprint() 用 Environment.ProcessPath；开发布局下它指向 dotnet.exe
    （长度+mtime 固定）⇒ 改 builder 源码、重建 dll 后签名不变
  · 只算入口程序集（ntl-gui.dll，约 179 KB、很少重建）时，部署/注入逻辑真正所在的
    ntl-builder.dll 变了签名也不变（实测确认过）
  ⇒ --launch / --deploy 命中旧缓存、静默用旧注入补丁（唯一绕法 --force）

隔离设计（本版重点）：
  先把整套「开发布局」复制到 %TEMP%\ntl-build-fp-<时间>-<PID>\Neutraled\
    bin   ← gui\bin\Release\net9.0-windows\ 全量副本（约 190 MB）
    api   ← 真实 api/ 副本
    fonts ← 真实 fonts/ 副本（约 1.3 MB）
  之后只在**临时副本**上改 mtime 复现缺陷；仓库里的构建产物只读不写，
  所以测试失败、抛异常或被中断都不会在仓库留下修改。

断言：
  S1 临时布局 --cache-check 能拿到 16 位状态签名（基线）
  S2 只改 ntl-gui.dll 的 mtime（内容不动）后，状态签名必须变化
  S2b 只改 ntl-builder.dll 的 mtime 后，状态签名必须变化
  S3 恢复 mtime 后，状态签名必须回到基线

用法：
  pwsh -File tools\cache-build-fp-test.ps1
  pwsh -File tools\cache-build-fp-test.ps1 -Keep        # 保留临时布局便于排查
  pwsh -File tools\cache-build-fp-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
退出码：0 通过；1 失败；2 环境不满足（缺构建产物 / 缺 dotnet / 复制布局失败）。
#>
param(
    [switch]$Keep,
    [string]$DotnetRoot = ""
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$repo = Split-Path -Parent $PSScriptRoot
$devOut = Join-Path $repo 'gui\bin\Release\net9.0-windows'
$devDll = Join-Path $devOut 'ntl-gui.dll'
$fontsDir = Join-Path $repo 'fonts'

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
    # 原生命令写 stderr 时 Stop 会抛 NativeCommandError，这里局部降级以便拿到退出码
    $prev = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $out = & $script:dotnet $dllPath --cache-check 2>&1 | Out-String
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $prev }
    return @{ Text = $out; Code = $code }
}

function New-TempLayout([string]$root) {
    $ntl = Join-Path $root 'Neutraled'
    $bin = Join-Path $ntl 'bin'
    New-Item -ItemType Directory -Force -Path $bin | Out-Null
    Copy-Item -Path (Join-Path $devOut '*') -Destination $bin -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repo 'api') -Destination (Join-Path $ntl 'api') -Recurse -Force
    if (Test-Path -LiteralPath $fontsDir) {
        Copy-Item -LiteralPath $fontsDir -Destination (Join-Path $ntl 'fonts') -Recurse -Force
    }
    return $ntl
}

function Set-MtimeUtc([string]$path, [datetime]$utc) {
    $item = Get-Item -LiteralPath $path
    $item.LastWriteTimeUtc = $utc
}

$script:fail = 0
function Assert([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { Write-Host ("PASS  " + $name + "  " + $detail) }
    else { Write-Host ("FAIL  " + $name + "  " + $detail); $script:fail++ }
}

Write-Host "===== 缓存 build 指纹回归测试（临时副本布局） ====="
if (-not (Test-Path -LiteralPath $devDll)) {
    Write-Host "缺少开发构建产物: $devDll"
    Write-Host "先运行: dotnet build gui\Neutraled.Gui.csproj -c Release"
    exit 2
}
$script:dotnet = Resolve-Dotnet
if (-not $script:dotnet) { Write-Host '找不到 dotnet.exe（用 -DotnetRoot 指定）'; exit 2 }
$env:DOTNET_ROOT = Split-Path -Parent $script:dotnet
Write-Host ("dotnet : " + $script:dotnet)
Write-Host ("dev 源 : " + $devOut)

$tmpRoot = Join-Path $env:TEMP ('ntl-build-fp-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$code = 0
$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    Write-Host ("临时布局: " + $tmpRoot)
    $ntl = New-TempLayout $tmpRoot
    $pubDll = Join-Path $ntl 'bin\ntl-gui.dll'
    $builderDll = Join-Path $ntl 'bin\ntl-builder.dll'
    if (-not (Test-Path -LiteralPath $pubDll)) { throw ('临时布局缺少 ' + $pubDll) }

    $guiOrig = (Get-Item -LiteralPath $pubDll).LastWriteTimeUtc
    $bOrig = $null
    $guiTouched = $false
    $bTouched = $false
    try {
        $base = Invoke-CacheCheck $pubDll
        $baseSig = Get-StatusSig $base.Text
        Assert 'S1 临时布局状态签名可读' ($base.Code -eq 0 -and $baseSig -ne '') ("sig=" + $baseSig)

        # S2：只动 ntl-gui.dll 的 mtime（内容不变）
        Set-MtimeUtc $pubDll $guiOrig.AddHours(3)
        $guiTouched = $true
        $t = Invoke-CacheCheck $pubDll
        $tSig = Get-StatusSig $t.Text
        Set-MtimeUtc $pubDll $guiOrig
        $guiTouched = $false
        Assert 'S2 改 ntl-gui.dll mtime 后签名变化（修复前不变）' ($tSig -ne '' -and $tSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $tSig)

        # S2b：只动 ntl-builder.dll 的 mtime（部署/注入逻辑真正所在）
        if (Test-Path -LiteralPath $builderDll) {
            $bOrig = (Get-Item -LiteralPath $builderDll).LastWriteTimeUtc
        }
        if ($bOrig) {
            Set-MtimeUtc $builderDll $bOrig.AddHours(3)
            $bTouched = $true
            $bt = Invoke-CacheCheck $pubDll
            $btSig = Get-StatusSig $bt.Text
            Set-MtimeUtc $builderDll $bOrig
            $bTouched = $false
            Assert 'S2b 改 ntl-builder.dll mtime 后签名变化（修复前不变）' ($btSig -ne '' -and $btSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $btSig)
        }
        else { Write-Host ("SKIP  S2b 缺 " + $builderDll) }

        $r = Invoke-CacheCheck $pubDll
        $rSig = Get-StatusSig $r.Text
        Assert 'S3 恢复 mtime 后签名回到基线' ($rSig -eq $baseSig) ("restored=" + $rSig + " base=" + $baseSig)
    }
    finally {
        # 双保险：无论断言失败还是异常，都先恢复临时副本的 mtime
        if ($guiTouched -and (Test-Path -LiteralPath $pubDll)) { Set-MtimeUtc $pubDll $guiOrig }
        if ($bTouched -and $bOrig -and (Test-Path -LiteralPath $builderDll)) { Set-MtimeUtc $builderDll $bOrig }
    }
}
catch {
    Write-Host ("[错误] " + $_.Exception.Message) -ForegroundColor Red
    $code = 2
}
finally {
    $sw.Stop()
    Write-Host ("耗时: " + [int]$sw.Elapsed.TotalMilliseconds + " ms")
    if ($Keep) { Write-Host ("临时布局保留: " + $tmpRoot) }
    elseif (Test-Path -LiteralPath $tmpRoot) {
        try { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction Stop }
        catch { Write-Host ("[警告] 临时目录清理失败，请手动删除: " + $tmpRoot + "  " + $_.Exception.Message) -ForegroundColor Yellow }
    }
}

if ($code -ne 0) { exit $code }
Write-Host ''
if ($script:fail -eq 0) { Write-Host '结果: 全部通过'; exit 0 }
Write-Host ("结果: " + $script:fail + " 项失败")
exit 1
