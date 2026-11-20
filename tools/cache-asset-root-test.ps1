<#
回归测试：部署缓存把「api/」「fonts/」目录内容计入部署签名，但指纹的目录定位
原先写成 Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "api")，
只对开发布局（<Neutraled>\gui\bin\Release\net9.0-windows\）成立。

发布/安装布局是 <Neutraled>\bin\ntl-gui.exe，上溯 4 级落在 <game 根>\..\api（不存在）
⇒ 指纹恒为 "noapi" / "nofonts" ⇒ 改 api/*.gml 或字体包后签名不变
⇒ --launch / --deploy 命中旧缓存、静默跑旧 API（唯一绕法是 --force）。

修复后的定位判据（Cache.AssetRoot()）：从 AppContext.BaseDirectory 向上至多 8 级，
找「含 api 子目录、且同一层还有 builder\、fonts\、lang\ 三者之一」的目录。
所以本脚本构造的模拟发布布局只要满足这两条即可：
  <tmp>\Neutraled\bin\ntl-gui.dll     ← 复制开发构建产物（bin 与 api 同层）
  <tmp>\Neutraled\api\...             ← 复制真实 api/（提供 api 子目录）
  <tmp>\Neutraled\fonts\...           ← 复制真实 fonts/（同层提供 fonts，约 1.3 MB）

断言：
  T1 开发布局 api 指纹有效（16 hex）
  T2 模拟发布布局 api 指纹可解析（修复前是 noapi）
  T3 发布布局与开发布局 api 指纹一致
  T4 改动 api/*.gml 的 mtime 后指纹变化（证明读的是目录内容，不是常量）
  T5 api 目录缺失时降级 noapi 且正常退出
  T5g 守卫：T5 的 rename 只作用于临时布局，绝不碰真实仓库 api/

用法：
  pwsh -File tools\cache-asset-root-test.ps1            # 跑完自动清理临时目录
  pwsh -File tools\cache-asset-root-test.ps1 -Keep      # 保留临时目录便于排查
  pwsh -File tools\cache-asset-root-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
退出码：0 全部通过；1 有断言失败；2 环境不满足（缺构建产物 / 缺 dotnet / 复制布局失败）。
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

function Get-ApiFingerprint([string]$text) {
    # 兼容中文/英文输出（L() 会按语言切换标签）
    $m = [regex]::Match($text, '(?m)^\s*(?:api 指纹|api fingerprint)\s*:\s*(\S+)')
    if ($m.Success) { return $m.Groups[1].Value }
    $m = [regex]::Match($text, '(?m)^.*\bapi\b[^\r\n:]*:\s*(\S+)\s*$')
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

function New-PublishLayout([string]$root) {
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

$script:fail = 0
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

$tmpRoot = Join-Path $env:TEMP ('ntl-cache-fp-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$code = 0
$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    # --- T1：开发布局基线
    $dev = Invoke-CacheCheck $devDll
    $devFp = Get-ApiFingerprint $dev.Text
    Assert 'T1 开发布局 api 指纹有效' ($dev.Code -eq 0 -and $devFp -match '^[0-9a-f]{16}$') ("api=" + $devFp)

    # --- 构造模拟发布布局（复制到本次独有的临时目录）
    Write-Host ("临时布局: " + $tmpRoot)
    $ntl = New-PublishLayout $tmpRoot
    $pubDll = Join-Path $ntl 'bin\ntl-gui.dll'
    if (-not (Test-Path -LiteralPath $pubDll)) { throw ('临时布局缺少 ' + $pubDll) }

    $pub = Invoke-CacheCheck $pubDll
    $pubFp = Get-ApiFingerprint $pub.Text
    Assert 'T2 模拟发布布局 api 指纹可解析（修复前为 noapi）' ($pub.Code -eq 0 -and $pubFp -match '^[0-9a-f]{16}$') ("api=" + $pubFp)
    Assert 'T3 发布布局与开发布局 api 指纹一致' ($pubFp -ne '' -and $pubFp -eq $devFp) ("dev=" + $devFp + " pub=" + $pubFp)

    # --- T4：指纹确实读取 api 目录内容（改一个文件的 mtime，指纹必须变）
    $probe = Get-ChildItem -LiteralPath (Join-Path $ntl 'api') -Recurse -File -Filter '*.gml' | Select-Object -First 1
    if ($probe) {
        $probeOrig = $probe.LastWriteTimeUtc
        try {
            $probe.LastWriteTimeUtc = $probeOrig.AddMinutes(5)
            $pub2 = Invoke-CacheCheck $pubDll
            $pubFp2 = Get-ApiFingerprint $pub2.Text
        }
        finally {
            if (Test-Path -LiteralPath $probe.FullName) { (Get-Item -LiteralPath $probe.FullName).LastWriteTimeUtc = $probeOrig }
        }
        Assert 'T4 改动 api 文件后指纹变化（证明不是常量）' ($pubFp2 -match '^[0-9a-f]{16}$' -and $pubFp2 -ne $pubFp) ("before=" + $pubFp + " after=" + $pubFp2)
    }
    else {
        Assert 'T4 改动 api 文件后指纹变化（证明不是常量）' $false '找不到可改的 api/*.gml'
    }

    # --- T5：api 目录缺失时降级为 noapi 且不崩溃（rename 后无论断言如何都要改回）
    $apiDir = Join-Path $ntl 'api'
    $apiAway = Join-Path $ntl 'api-away'

    # --- T5g 安全守卫：T5 会 rename api 目录，必须先证明目标在本次临时布局内。
    #     真实仓库 api/ 被 rename 会打断构建与其它测试，所以把判定写成可复用的 scriptblock，
    #     并对「真实 api」做一次反向断言（必须判为不安全），证明守卫本身有判别力。
    $realApi = Join-Path $repo 'api'
    $tmpFull = [System.IO.Path]::GetFullPath($tmpRoot).TrimEnd([char[]]@('\', '/'))
    $realFull = [System.IO.Path]::GetFullPath($realApi).TrimEnd([char[]]@('\', '/'))
    $apiFull = [System.IO.Path]::GetFullPath($apiDir).TrimEnd([char[]]@('\', '/'))
    $isSafeT5Target = {
        param([string]$candidate)
        $c = [System.IO.Path]::GetFullPath($candidate).TrimEnd([char[]]@('\', '/'))
        if ($c.Equals($realFull, [System.StringComparison]::OrdinalIgnoreCase)) { return $false }
        return $c.StartsWith($tmpFull + '\', [System.StringComparison]::OrdinalIgnoreCase)
    }
    Assert 'T5g-1 T5 rename 目标位于临时布局内（不碰真实仓库 api）' (& $isSafeT5Target $apiDir) ("target=" + $apiFull)
    Assert 'T5g-2 守卫对真实仓库 api 判为不安全（有判别力）' (-not (& $isSafeT5Target $realApi)) ("real=" + $realFull)
    if (-not (& $isSafeT5Target $apiDir)) {
        throw ('拒绝在非临时布局内执行 T5 rename: ' + $apiFull)
    }
    try {
        Rename-Item -LiteralPath $apiDir -NewName 'api-away'
        $pub3 = Invoke-CacheCheck $pubDll
        $pubFp3 = Get-ApiFingerprint $pub3.Text
        Assert 'T5 api 目录缺失时降级为 noapi 且正常退出' ($pub3.Code -eq 0 -and $pubFp3 -eq 'noapi') ("api=" + $pubFp3)
    }
    finally {
        if (Test-Path -LiteralPath $apiAway) { Rename-Item -LiteralPath $apiAway -NewName 'api' }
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
