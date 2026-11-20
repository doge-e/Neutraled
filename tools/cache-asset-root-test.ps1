<#
回归测试：部署缓存把「api/」「fonts/」目录内容计入部署签名，但指纹的目录定位
原先只对开发布局（<Neutraled>\gui\bin\Release\net9.0-windows\）成立：
  Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "api")
发布/安装布局是 <Neutraled>\bin\ntl-gui.exe，上溯 4 级会落到 <game 根>-..\api（不存在）
⇒ 指纹恒为 "noapi" / "nofonts" ⇒ 改 api/*.gml 或字体包后签名不变
⇒ --launch / --deploy 命中旧缓存、静默跑旧 API（唯一绕法是 --force）。

本脚本用「模拟发布布局」复现并回归：
  <tmp>\Neutraled\bin\ntl-gui.dll          ← 复制开发构建产物
  <tmp>\Neutraled\api\...                  ← 复制真实 api/
  <tmp>\Neutraled\fonts\...                ← 复制真实 fonts/
然后断言：模拟发布布局下的 api 指纹与开发布局**完全一致**（修复前一边是 noapi）。

用法：
  pwsh -File tools\cache-asset-root-test.ps1           # 跑完自动清理临时目录
  pwsh -File tools\cache-asset-root-test.ps1 -Keep     # 保留临时目录便于排查
  pwsh -File tools\cache-asset-root-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
退出码：0 全部通过；1 有断言失败；2 环境不满足（缺构建产物 / 缺 dotnet）。
#>
param(
    [switch]$Keep,
    [string]$DotnetRoot = ""
)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$repo = Split-Path -Parent $PSScriptRoot
$devDll = Join-Path $repo 'gui\bin\Release\net9.0-windows\ntl-gui.dll'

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

function Get-ApiFingerprint([string]$text) {
    # 兼容中文/英文输出（L() 会按语言切换标签）
    $m = [regex]::Match($text, '(?m)^\s*(?:api 指纹|api fingerprint)\s*:\s*(\S+)')
    if ($m.Success) { return $m.Groups[1].Value }
    $m = [regex]::Match($text, '(?m)^.*\bapi\b[^\r\n:]*:\s*(\S+)\s*$')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Invoke-CacheCheck([string]$dllPath) {
    $out = & $script:dotnet $dllPath --cache-check 2>&1 | Out-String
    $code = $LASTEXITCODE
    return @{ Text = $out; Code = $code }
}

function New-PublishLayout([string]$root) {
    $ntl = Join-Path $root 'Neutraled'
    New-Item -ItemType Directory -Force -Path (Join-Path $ntl 'bin') | Out-Null
    Copy-Item -Path (Join-Path (Split-Path $devDll) '*') -Destination (Join-Path $ntl 'bin') -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repo 'api') -Destination (Join-Path $ntl 'api') -Recurse -Force
    $fonts = Join-Path $repo 'fonts'
    if (Test-Path -LiteralPath $fonts) {
        Copy-Item -LiteralPath $fonts -Destination (Join-Path $ntl 'fonts') -Recurse -Force
    }
    return $ntl
}

$fail = 0
function Assert([string]$name, [bool]$ok, [string]$detail) {
    if ($ok) { Write-Host ("PASS  " + $name + "  " + $detail) }
    else { Write-Host ("FAIL  " + $name + "  " + $detail); $script:fail++ }
}

Write-Host "===== 部署缓存资产指纹回归测试 ====="
if (-not (Test-Path -LiteralPath $devDll)) {
    Write-Host "缺少开发构建产物: $devDll"
    Write-Host "先运行: dotnet build gui\Neutraled.Gui.csproj -c Release"
    exit 2
}
$script:dotnet = Resolve-Dotnet
if (-not $script:dotnet) {
    Write-Host '找不到 dotnet.exe（用 -DotnetRoot 指定）'
    exit 2
}
$env:DOTNET_ROOT = Split-Path -Parent $script:dotnet
Write-Host ("dotnet : " + $script:dotnet)
Write-Host ("dev dll: " + $devDll)

# --- T1/T2/T3：开发布局基线 + 模拟发布布局一致性
$dev = Invoke-CacheCheck $devDll
$devFp = Get-ApiFingerprint $dev.Text
Assert 'T1 开发布局 api 指纹有效' ($dev.Code -eq 0 -and $devFp -match '^[0-9a-f]{16}$') ("api=" + $devFp)

$tmpRoot = Join-Path $env:TEMP ('ntl-cache-fp-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
$ntl = New-PublishLayout $tmpRoot
try {
    $pubDll = Join-Path $ntl 'bin\ntl-gui.dll'
    $pub = Invoke-CacheCheck $pubDll
    $pubFp = Get-ApiFingerprint $pub.Text
    Assert 'T2 模拟发布布局 api 指纹可解析（修复前为 noapi）' ($pub.Code -eq 0 -and $pubFp -match '^[0-9a-f]{16}$') ("api=" + $pubFp)
    Assert 'T3 发布布局与开发布局 api 指纹一致' ($pubFp -ne '' -and $pubFp -eq $devFp) ("dev=" + $devFp + " pub=" + $pubFp)

    # T4：指纹确实读取 api 文件内容（改一个文件的 mtime，指纹必须变）
    $probe = Get-ChildItem -LiteralPath (Join-Path $ntl 'api') -Recurse -File -Filter '*.gml' | Select-Object -First 1
    if ($probe) {
        $probe.LastWriteTimeUtc = $probe.LastWriteTimeUtc.AddMinutes(5)
        $pub2 = Invoke-CacheCheck $pubDll
        $pubFp2 = Get-ApiFingerprint $pub2.Text
        Assert 'T4 改动 api 文件后指纹变化（证明不是常量）' ($pubFp2 -match '^[0-9a-f]{16}$' -and $pubFp2 -ne $pubFp) ("before=" + $pubFp + " after=" + $pubFp2)
    } else {
        Assert 'T4 改动 api 文件后指纹变化（证明不是常量）' $false '找不到可改的 api/*.gml'
    }

    # T5：api 目录缺失时降级为 noapi 且不崩溃
    $apiDir = Join-Path $ntl 'api'
    Rename-Item -LiteralPath $apiDir -NewName 'api-away'
    $pub3 = Invoke-CacheCheck $pubDll
    $pubFp3 = Get-ApiFingerprint $pub3.Text
    Assert 'T5 api 目录缺失时降级为 noapi 且正常退出' ($pub3.Code -eq 0 -and $pubFp3 -eq 'noapi') ("api=" + $pubFp3)
    Rename-Item -LiteralPath (Join-Path $ntl 'api-away') -NewName 'api'
}
finally {
    if ($Keep) { Write-Host ("临时布局保留: " + $tmpRoot) }
    else { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Host ''
if ($fail -eq 0) { Write-Host '结果: 全部通过'; exit 0 }
Write-Host ("结果: " + $fail + " 项失败")
exit 1
