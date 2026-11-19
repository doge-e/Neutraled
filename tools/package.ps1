# Neutraled 发布打包器 -> <Out>\Neutraled-<Version>\{install,src}
#   install/ = 单文件自包含安装器（ntl-gui.exe：管理器 + builder CLI + 编辑器 + Studio 的唯一入口）
#   src/     = 源码 + 运行期载荷（也是 --install 的复制源）
# 用法: powershell -ExecutionPolicy Bypass -File tools\package.ps1 [-Out <输出目录>] [-Version <版本>] [-Flavor full|trim] [-NoPublish] [-NoVerify] [-KeepStage] [-FailAt none|swap|restore]
#   默认 full（约 60 MB：exe 38.39 + Magick 原生库 21.41）。
#   版本：-Version 省略时从 gui\Neutraled.Gui.csproj 读取，并与 builder/studio/mapedit 三个项目的 <Version> 交叉校验；
#         显式传入但与项目声明不一致时直接失败（在任何文件被改动之前）。
#   产物安全：先在 <Out>\.staging-<dir>-<时间戳>\ 构建并校验，全部通过后才替换 <Out>\Neutraled-<Version>；
#         旧产物改名为 .bak-<时间戳> 保留（只保留最近一份），失败时正式产物保持不变。
#         替换带回滚：旧目录移走后若 staging 无法移入，自动把备份移回原位并校验文件数/exe 大小；
#         恢复失败时保留 staging 与备份、打印两者路径与状态并失败，绝不自动删除可能用于恢复的内容。
#         任何情况下都不会删除、覆盖仓库目录或已有正式发布目录。
#   -FailAt 仅用于验证回滚路径的故障注入（swap = staging 移入失败后恢复成功；restore = 替换失败且恢复也失败），正式发布请保持 none。
#   ⚠ 不要用 trim 出正式包：实测 -p:PublishTrimmed=true 会把 System.Text.Json 的反射序列化剪掉，
#     导致 mod.json 读取报 'Reflection-based serialization has been disabled' 而静默丢 mod、冲突分析失真
#     （c2 电池：--conflicts 从 exit 2 变 exit 0）。裁剪路线要等 JSON 改成 source-generated 后再评估。
param(
    [string]$Out = '',
    [string]$Version = '',
    [ValidateSet('trim', 'full')][string]$Flavor = 'full',
    [switch]$NoPublish,
    [switch]$NoVerify,
    [switch]$KeepStage,
    [ValidateSet('none', 'swap', 'restore')][string]$FailAt = 'none'
)
$ErrorActionPreference = 'Stop'
$N = Split-Path $PSScriptRoot -Parent

function Fail([string]$msg) { throw ('[package] ' + $msg) }

# 目录指纹（文件数 + install 内安装器大小）：用于「恢复后仍需与替换前一致」的校验
function Get-DirFingerprint([string]$path) {
    $scan = @(Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue)
    $exeLen = 0
    $exePath = Join-Path $path 'install\ntl-gui.exe'
    if (Test-Path -LiteralPath $exePath) { $exeLen = (Get-Item -LiteralPath $exePath).Length }
    return [pscustomobject]@{ Files = $scan.Count; ExeLen = $exeLen }
}

# ---- 0) 版本：默认从项目文件读，显式传入必须与项目声明一致 ----
function ReadProjVersion([string]$rel) {
    $p = Join-Path $N $rel
    if (-not (Test-Path -LiteralPath $p)) { Fail ('找不到项目文件: ' + $p) }
    $raw = [System.IO.File]::ReadAllText($p)
    # 只取产品版本 <Version>，不要 AssemblyVersion/FileVersion（后两者可能故意不同）
    $m = [regex]::Match($raw, '<Version>\s*([0-9][^<]*?)\s*</Version>')
    if (-not $m.Success) { Fail ('项目文件里没有 <Version>: ' + $p) }
    return $m.Groups[1].Value.Trim()
}
$versionFiles = @(
    'gui\Neutraled.Gui.csproj',
    'builder\Neutraled.Builder.csproj',
    'studio\Neutraled.Studio.csproj',
    'mapedit\src\ntl-mapedit\ntl-mapedit.csproj'
)
$declared = @{}
foreach ($vf in $versionFiles) { $declared[$vf] = ReadProjVersion $vf }
$projVersion = $declared[$versionFiles[0]]
$mismatch = @()
foreach ($k in $versionFiles) { if ($declared[$k] -ne $projVersion) { $mismatch += ($k + ' = ' + $declared[$k]) } }
if ($mismatch.Count -gt 0) {
    Fail ('四个项目的 <Version> 不一致（拒绝打包，未改动任何文件）: gui = ' + $projVersion + '；' + ($mismatch -join '；'))
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $projVersion
    $verSource = '项目文件（' + $versionFiles[0] + '，四个项目一致）'
}
elseif ($Version -ne $projVersion) {
    Fail ('-Version ' + $Version + ' 与项目声明版本 ' + $projVersion + ' 不一致（拒绝打包，未改动任何文件）')
}
else {
    $verSource = '显式参数（与项目文件一致）'
}

$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet } else { $dotnet = 'dotnet' }
}

# 会话输出约定：默认 <aiwork>\out\<会话名>\release；E: 盘不存在时退回用户目录（换机不再写死）
if ([string]::IsNullOrEmpty($Out)) {
    $outRoot = $env:NTL_OUT_ROOT
    if ([string]::IsNullOrEmpty($outRoot)) {
        if (Test-Path -LiteralPath 'E:\aiwork\out') { $outRoot = 'E:\aiwork\out' }
        else { $outRoot = Join-Path $env:USERPROFILE 'Desktop\aiwork\out' }
    }
    $sessFile = Join-Path $outRoot '.current-session'
    $sess = 'default'
    if (Test-Path -LiteralPath $sessFile) { $sess = (Get-Content -LiteralPath $sessFile -Raw).Trim() }
    if ([string]::IsNullOrEmpty($sess)) { $sess = 'default' }
    $Out = Join-Path (Join-Path $outRoot $sess) 'release'
}

# ---- 1) 输出路径校验（在任何写入/删除之前）----
$Out = [System.IO.Path]::GetFullPath($Out)
$leaf = 'Neutraled-' + $Version
if ($leaf -notmatch '^Neutraled-[0-9]+\.[0-9]+\.[0-9]+(-[A-Za-z0-9\.]+)?$') { Fail ('版本号不合法: ' + $Version) }
$rel = [System.IO.Path]::GetFullPath((Join-Path $Out $leaf))
if (-not ($rel.StartsWith($Out + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) {
    Fail ('输出目录越界: ' + $rel)
}
$repoFull = [System.IO.Path]::GetFullPath($N)
if ($rel.StartsWith($repoFull + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $rel -eq $repoFull) {
    Fail ('拒绝把发布包写进仓库目录: ' + $rel)
}
$rootOfRel = [System.IO.Path]::GetPathRoot($rel)
if ($null -ne $rootOfRel -and $rel.Length -le ($rootOfRel.Length + 1)) { Fail ('拒绝把发布包写到盘根: ' + $rel) }

$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$stage      = Join-Path $Out ('.staging-' + $leaf + '-' + $stamp)
$installDir = Join-Path $stage 'install'
$srcDir     = Join-Path $stage 'src'

Write-Host '===== Neutraled release packager =====' -ForegroundColor Cyan
Write-Host ('  project  : ' + $N)
Write-Host ('  version  : ' + $Version + '   [' + $verSource + ']')
Write-Host ('  release  : ' + $rel)
Write-Host ('  staging  : ' + $stage)
Write-Host ('  flavor   : ' + $Flavor)

$ok = $false
$protectStage = $false
try {
    New-Item -ItemType Directory -Force -Path $installDir | Out-Null
    New-Item -ItemType Directory -Force -Path $srcDir | Out-Null

    # ---- 2) install/：自包含单文件安装器 ----
    if (-not $NoPublish) {
        $trimArgs = @()
        if ($Flavor -eq 'trim') {
            $trimArgs = @('-p:PublishTrimmed=true', '-p:TrimMode=partial')
            Write-Warning 'Flavor=trim：System.Text.Json 反射会被裁掉（mod.json 解析失败），仅供实验，勿用于发布！'
        }
        Write-Host '  publishing ntl-gui (self-contained single file, merges builder/editor/studio) ...'
        & $dotnet publish (Join-Path $N 'gui\Neutraled.Gui.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true @trimArgs -o $installDir -v q --nologo
        if ($LASTEXITCODE -ne 0) { Fail 'publish failed' }
    }
    # 只留运行必需：pdb / xml 文档 / deps 之类不进发布包
    foreach ($pat in @('*.pdb', '*.xml', '*.deps.json', '*.runtimeconfig.json')) {
        Get-ChildItem -LiteralPath $installDir -Filter $pat -File -ErrorAction SilentlyContinue | Remove-Item -Force
    }
    $exe = Join-Path $installDir 'ntl-gui.exe'
    if (-not (Test-Path -LiteralPath $exe)) { Fail ('installer not found: ' + $exe) }
    # v1.1.0：builder/studio/编辑器都是库，发布包里不该再有它们的 apphost
    foreach ($stale in @('ntl-builder.exe', 'ntl-studio.exe', 'ntl-mapedit.exe', 'sdump.exe')) {
        $p = Join-Path $installDir $stale
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force; Write-Warning ('removed stale exe: ' + $stale) }
    }

    # ---- 3) src/：源码 + 运行期载荷 ----
    $copyDirs = @('api', 'docs', 'fonts', 'tools', 'scripts', 'plugins', 'web', 'themes', 'templates', 'kristal', 'kristal-maps', 'live', 'sdk', 'builder', 'gui', 'studio', 'mapedit')
    foreach ($d in $copyDirs) {
        $s = Join-Path $N $d
        if (Test-Path -LiteralPath $s) { Copy-Item -LiteralPath $s -Destination (Join-Path $srcDir $d) -Recurse -Force; Write-Host ('  + ' + $d + '/') }
    }

    # 编译中间产物不进发布包
    Get-ChildItem -LiteralPath $srcDir -Recurse -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'bin' -or $_.Name -eq 'obj' -or $_.Name -eq '.vs' -or $_.Name -eq 'node_modules' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

    # lang/：只带成品语言包（译者的临时分片 _<code>.partNN.json 不进）
    $langDst = Join-Path $srcDir 'lang'
    New-Item -ItemType Directory -Force -Path $langDst | Out-Null
    $langCount = 0
    Get-ChildItem -LiteralPath (Join-Path $N 'lang') -File -Filter '*.json' -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '_*.part*.json' -and $_.Name -notlike '*.bak' } | ForEach-Object { Copy-Item $_.FullName (Join-Path $langDst $_.Name) -Force; $langCount++ }
    Write-Host ('  + lang/ (' + $langCount + ' packs)')

    # mods/：只带示例 mod（开发树里可能有几个 GB 的用户 mod）
    $modsDst = Join-Path $srcDir 'mods'
    New-Item -ItemType Directory -Force -Path $modsDst | Out-Null
    foreach ($m in @('ExampleMod', 'InteropA', 'InteropB', 'HookExample')) {
        $s = Join-Path $N ('mods\' + $m)
        if (Test-Path -LiteralPath $s) { Copy-Item -LiteralPath $s -Destination (Join-Path $modsDst $m) -Recurse -Force; Write-Host ('  + mods/' + $m + '/') }
    }

    foreach ($f in @('README.md', 'LICENSE', 'NOTICE', 'launch.ps1', 'test.bat', 'test.ps1', 'console-theme.json', 'api-registry.json', 'kristal-scripts.txt')) {
        $s = Join-Path $N $f
        if (Test-Path -LiteralPath $s) { Copy-Item -LiteralPath $s (Join-Path $srcDir $f) -Force; Write-Host ('  + ' + $f) }
    }

    # ---- 4) 自检：安装器要求 src/ 里有 api/ 与 docs/ ----
    foreach ($need in @('api', 'docs')) {
        if (-not (Test-Path -LiteralPath (Join-Path $srcDir $need))) { Fail ('src/' + $need + ' 缺失，安装器找不到源目录') }
    }

    # ---- 5) 版本自检：实际运行候选包，确认输出版本 ----
    if (-not $NoVerify) {
        $verOut = ''
        try { $verOut = (& $exe --version 2>&1 | Out-String) } catch { $verOut = '' }
        if ([string]::IsNullOrWhiteSpace($verOut)) { Fail ('候选包版本自检失败：' + $exe + ' --version 无输出') }
        # 必须匹配「以 Neutraled 开头 + 版本号」的整行：staging 路径里也含 1.2.1，不能只做全文匹配
        $verPat = '^\s*Neutraled\s+' + [regex]::Escape($Version) + '(\s|$)'
        $verLine = ($verOut -split "\r?\n" | Where-Object { $_ -match $verPat } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($verLine)) {
            Fail ('候选包版本自检失败：--version 输出里没有 "Neutraled ' + $Version + '" 行；实际输出: ' + $verOut.Trim())
        }
        Write-Host ('  [verify] --version OK: ' + $verLine.Trim())
    }
    else { Write-Warning 'NoVerify：跳过候选包 --version 自检' }

    # ---- 6) 发布根目录的 README.txt（写进 staging，随目录一起替换）----
    $tplPath = Join-Path $PSScriptRoot 'release-readme.txt'
    if (Test-Path -LiteralPath $tplPath) {
        $enc = New-Object System.Text.UTF8Encoding($false)
        $text = [System.IO.File]::ReadAllText($tplPath, [System.Text.Encoding]::UTF8).Replace('{{VERSION}}', $Version)
        [System.IO.File]::WriteAllText((Join-Path $stage 'README.txt'), $text, $enc)
        Write-Host '  + README.txt'
    }

    # ---- 7) 原子替换：旧产物改名备份，staging 变成正式目录（失败自动回滚）----
    $backup = $null
    $oldPrint = $null
    $relMoved = $false
    try {
        if (Test-Path -LiteralPath $rel) {
            $oldPrint = Get-DirFingerprint $rel
            $backup = $rel + '.bak-' + $stamp
            if (Test-Path -LiteralPath $backup) { $backup = $backup + '-' + ([guid]::NewGuid().ToString('N').Substring(0, 8)) }
            Move-Item -LiteralPath $rel -Destination $backup -ErrorAction Stop
            $relMoved = -not (Test-Path -LiteralPath $rel)
            if (-not $relMoved) { Fail ('旧产物移动后正式目录仍然存在，中止替换（未改动旧目录）: ' + $rel) }
            Write-Host ('  [swap] 旧产物已保留为: ' + $backup)
        }
        if ($FailAt -eq 'swap' -or $FailAt -eq 'restore') { throw '(测试注入) 模拟 staging 移入正式目录失败' }
        Move-Item -LiteralPath $stage -Destination $rel -ErrorAction Stop
    }
    catch {
        $swapErr = $_.Exception.Message
        if (-not $relMoved) {
            # 旧目录没有被移走，正式产物仍在原位，无需回滚
            Fail ('替换中止，正式目录未受影响: ' + $rel + '；原因: ' + $swapErr)
        }
        # 旧目录已被移走：尝试把备份移回原位
        $restoreErr = ''
        $restored = $false
        try {
            if ($FailAt -eq 'restore') { throw '(测试注入) 模拟恢复失败' }
            if (Test-Path -LiteralPath $rel) { throw ('恢复目标已存在，拒绝覆盖: ' + $rel) }
            Move-Item -LiteralPath $backup -Destination $rel -ErrorAction Stop
            $newPrint = Get-DirFingerprint $rel
            if ($newPrint.Files -ne $oldPrint.Files -or $newPrint.ExeLen -ne $oldPrint.ExeLen) {
                throw ('已移回但内容校验不一致: 期望 ' + $oldPrint.Files + ' 文件 / exe ' + $oldPrint.ExeLen + ' B，实际 ' + $newPrint.Files + ' 文件 / exe ' + $newPrint.ExeLen + ' B')
            }
            $restored = $true
        }
        catch {
            $restoreErr = $_.Exception.Message
        }
        if ($restored) {
            Fail ('替换失败，已恢复原正式目录（文件数与安装器大小校验一致）: ' + $rel + '；原因: ' + $swapErr)
        }
        # 恢复失败：保留 staging 与备份，打印路径与状态，交由人工处理
        $protectStage = $true
        $relState = '不存在'
        if (Test-Path -LiteralPath $rel) { $relState = '存在（可能不完整，未覆盖）' }
        $bakState = '不存在'
        if (Test-Path -LiteralPath $backup) { $bakState = '存在（保留，可用于人工恢复）' }
        Fail ('替换失败且自动恢复失败，需人工处理（未删除任何内容）: 正式目录=' + $rel + '（' + $relState + '）；备份=' + $backup + '（' + $bakState + '）；staging=' + $stage + '（保留）；替换失败原因: ' + $swapErr + '；恢复失败原因: ' + $restoreErr)
    }
    $ok = $true
    # 只保留最近一份 .bak，更早的清理掉（这些是本脚本自己创建的备份）
    Get-ChildItem -LiteralPath $Out -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -like ($leaf + '.bak-*') } | Sort-Object Name -Descending | Select-Object -Skip 1 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
catch {
    $m = $_.Exception.Message
    if ($m.StartsWith('[package]')) { throw }   # Fail 已经带前缀，原样抛出
    Fail ('打包失败（正式产物未改动）: ' + $m)
}
finally {
    if (-not $ok -and (Test-Path -LiteralPath $stage)) {
        if ($KeepStage -or $protectStage) { Write-Warning ('保留失败临时目录供排查: ' + $stage) }
        else { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
    }
}

Write-Host ''
Write-Host '===== done =====' -ForegroundColor Green
foreach ($part in @('install', 'src')) {
    $files = Get-ChildItem -LiteralPath (Join-Path $rel $part) -Recurse -File -Force -ErrorAction SilentlyContinue
    Write-Host ('  ' + $part.PadRight(8) + $files.Count.ToString().PadLeft(6) + ' files  ' + [math]::Round((($files | Measure-Object Length -Sum).Sum / 1MB), 2) + ' MB')
}
Write-Host ('  release: ' + $rel)
