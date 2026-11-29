# Neutraled release packager -> <Out>\Neutraled-<Version>\{install,src}
#   install/ = single-file self-contained installer (ntl-gui.exe: the single entry point for the manager + builder CLI + editor + Studio)
#   src/     = sources + runtime payload (also the copy source for --install)
# Usage: powershell -ExecutionPolicy Bypass -File tools\package.ps1 [-Out <output dir>] [-Version <version>] [-Flavor full|trim] [-NoPublish] [-NoVerify] [-KeepStage] [-FailAt none|swap|restore]
#   Defaults to full (about 60 MB: exe 38.39 + Magick native libs 21.41).
#   Version: when -Version is omitted, read it from gui\Neutraled.Gui.csproj and cross-check it against the <Version> of the builder/studio/mapedit projects;
#         an explicit value that disagrees with the project declaration fails immediately (before any file is touched).
#   Artifact safety: build and verify in <Out>\.staging-<dir>-<timestamp>\ first, and only replace <Out>\Neutraled-<Version> once everything passes;
#         the old artifact is renamed to .bak-<timestamp> and kept (only the most recent one), so a failure leaves the live artifact untouched.
#         Replacement rolls back: if staging cannot be moved in after the old directory is moved away, the backup is moved back automatically and its file count/exe size are verified;
#         if the restore fails, staging and the backup are kept, both paths and their states are printed, and the script fails; content that may be needed for recovery is never deleted automatically.
#         under no circumstances does it delete or overwrite the repository directory or an existing live release directory.
#   -FailAt is only for fault injection when validating the rollback paths (swap = staging move-in fails and the restore succeeds; restore = replacement fails and the restore fails too); keep it at none for real releases.
#   ⚠ Do not ship a release built with trim: measurements show -p:PublishTrimmed=true trims away System.Text.Json reflection serialization,
#     so mod.json reading reports 'Reflection-based serialization has been disabled', mods are silently dropped and conflict analysis is distorted
#     (c2 battery: --conflicts goes from exit 2 to exit 0). Re-evaluate trimming only after the JSON code is switched to source-generated.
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

# Directory fingerprint (file count + installer size in install): used for the "must still match the pre-replacement state after restore" check
function Get-DirFingerprint([string]$path) {
    $scan = @(Get-ChildItem -LiteralPath $path -Recurse -File -Force -ErrorAction SilentlyContinue)
    $exeLen = 0
    $exePath = Join-Path $path 'install\ntl-gui.exe'
    if (Test-Path -LiteralPath $exePath) { $exeLen = (Get-Item -LiteralPath $exePath).Length }
    return [pscustomobject]@{ Files = $scan.Count; ExeLen = $exeLen }
}

# ---- 0) Version: read from the project file by default; an explicit value must match the project declaration ----
function ReadProjVersion([string]$rel) {
    $p = Join-Path $N $rel
    if (-not (Test-Path -LiteralPath $p)) { Fail ('project file not found: ' + $p) }
    $raw = [System.IO.File]::ReadAllText($p)
    # Take only the product version <Version>, not AssemblyVersion/FileVersion (the latter two may intentionally differ)
    $m = [regex]::Match($raw, '<Version>\s*([0-9][^<]*?)\s*</Version>')
    if (-not $m.Success) { Fail ('no <Version> in project file: ' + $p) }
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
    Fail ('the four projects declare different <Version> values (refusing to package, no file was touched): gui = ' + $projVersion + '; ' + ($mismatch -join '; '))
}
if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = $projVersion
    $verSource = 'project files (' + $versionFiles[0] + ', all four projects agree)'
}
elseif ($Version -ne $projVersion) {
    Fail ('-Version ' + $Version + ' does not match the version declared by the projects ' + $projVersion + ' (refusing to package, no file was touched)')
}
else {
    $verSource = 'explicit argument (matches the project files)'
}

$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet } else { $dotnet = 'dotnet' }
}

# Session output convention: default <aiwork>\out\<session name>\release; falls back to the user directory when drive E: does not exist (no longer hard-coded across machines)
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

# ---- 1) Output path validation (before any write/delete) ----
$Out = [System.IO.Path]::GetFullPath($Out)
$leaf = 'Neutraled-' + $Version
if ($leaf -notmatch '^Neutraled-[0-9]+\.[0-9]+\.[0-9]+(-[A-Za-z0-9\.]+)?$') { Fail ('invalid version number: ' + $Version) }
$rel = [System.IO.Path]::GetFullPath((Join-Path $Out $leaf))
if (-not ($rel.StartsWith($Out + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) {
    Fail ('output directory escapes the output root: ' + $rel)
}
$repoFull = [System.IO.Path]::GetFullPath($N)
if ($rel.StartsWith($repoFull + [System.IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or $rel -eq $repoFull) {
    Fail ('refusing to write the release into the repository directory: ' + $rel)
}
$rootOfRel = [System.IO.Path]::GetPathRoot($rel)
if ($null -ne $rootOfRel -and $rel.Length -le ($rootOfRel.Length + 1)) { Fail ('refusing to write the release to a drive root: ' + $rel) }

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

    # ---- 2) install/: self-contained single-file installer ----
    if (-not $NoPublish) {
        $trimArgs = @()
        if ($Flavor -eq 'trim') {
            $trimArgs = @('-p:PublishTrimmed=true', '-p:TrimMode=partial')
            Write-Warning 'Flavor=trim: System.Text.Json reflection gets trimmed away (mod.json parsing fails); experimental only, do not ship!'
        }
        Write-Host '  publishing ntl-gui (self-contained single file, merges builder/editor/studio) ...'
        & $dotnet publish (Join-Path $N 'gui\Neutraled.Gui.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true @trimArgs -o $installDir -v q --nologo
        if ($LASTEXITCODE -ne 0) { Fail 'publish failed' }
    }
    # Keep only what is needed at runtime: pdb / xml docs / deps and the like stay out of the release package
    foreach ($pat in @('*.pdb', '*.xml', '*.deps.json', '*.runtimeconfig.json')) {
        Get-ChildItem -LiteralPath $installDir -Filter $pat -File -ErrorAction SilentlyContinue | Remove-Item -Force
    }
    $exe = Join-Path $installDir 'ntl-gui.exe'
    if (-not (Test-Path -LiteralPath $exe)) { Fail ('installer not found: ' + $exe) }
    # v1.1.0: builder/studio/editor are all libraries now, so their apphosts should no longer be in the release package
    foreach ($stale in @('ntl-builder.exe', 'ntl-studio.exe', 'ntl-mapedit.exe', 'sdump.exe')) {
        $p = Join-Path $installDir $stale
        if (Test-Path -LiteralPath $p) { Remove-Item -LiteralPath $p -Force; Write-Warning ('removed stale exe: ' + $stale) }
    }

    # ---- 3) src/: sources + runtime payload ----
    $copyDirs = @('api', 'docs', 'fonts', 'tools', 'scripts', 'plugins', 'web', 'themes', 'templates', 'kristal', 'kristal-maps', 'live', 'sdk', 'builder', 'gui', 'studio', 'mapedit')
    foreach ($d in $copyDirs) {
        $s = Join-Path $N $d
        if (Test-Path -LiteralPath $s) { Copy-Item -LiteralPath $s -Destination (Join-Path $srcDir $d) -Recurse -Force; Write-Host ('  + ' + $d + '/') }
    }

    # Build intermediates stay out of the release package
    Get-ChildItem -LiteralPath $srcDir -Recurse -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -eq 'bin' -or $_.Name -eq 'obj' -or $_.Name -eq '.vs' -or $_.Name -eq 'node_modules' } | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue

    # lang/: only finished language packs (the translator's temporary shards _<code>.partNN.json stay out)
    $langDst = Join-Path $srcDir 'lang'
    New-Item -ItemType Directory -Force -Path $langDst | Out-Null
    $langCount = 0
    Get-ChildItem -LiteralPath (Join-Path $N 'lang') -File -Filter '*.json' -ErrorAction SilentlyContinue | Where-Object { $_.Name -notlike '_*.part*.json' -and $_.Name -notlike '*.bak' } | ForEach-Object { Copy-Item $_.FullName (Join-Path $langDst $_.Name) -Force; $langCount++ }
    Write-Host ('  + lang/ (' + $langCount + ' packs)')

    # mods/: only sample mods (the dev tree may hold gigabytes of user mods)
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

    # ---- 4) Self-check: the installer requires api/ and docs/ inside src/ ----
    foreach ($need in @('api', 'docs')) {
        if (-not (Test-Path -LiteralPath (Join-Path $srcDir $need))) { Fail ('src/' + $need + ' is missing, the installer cannot find the source directory') }
    }

    # ---- 5) Version self-check: actually run the candidate package and confirm the reported version ----
    if (-not $NoVerify) {
        $verOut = ''
        try { $verOut = (& $exe --version 2>&1 | Out-String) } catch { $verOut = '' }
        if ([string]::IsNullOrWhiteSpace($verOut)) { Fail ('candidate package version self-check failed: ' + $exe + ' --version produced no output') }
        # Must match the whole line "starts with Neutraled + version number": the staging path also contains 1.2.1, so a whole-text match is not enough
        $verPat = '^\s*Neutraled\s+' + [regex]::Escape($Version) + '(\s|$)'
        $verLine = ($verOut -split "\r?\n" | Where-Object { $_ -match $verPat } | Select-Object -First 1)
        if ([string]::IsNullOrWhiteSpace($verLine)) {
            Fail ('candidate package version self-check failed: no "Neutraled ' + $Version + '" line in the --version output; actual output: ' + $verOut.Trim())
        }
        Write-Host ('  [verify] --version OK: ' + $verLine.Trim())
    }
    else { Write-Warning 'NoVerify: skipping the candidate package --version self-check' }

    # ---- 6) README.txt in the release root (written into staging and swapped in with the directory) ----
    $tplPath = Join-Path $PSScriptRoot 'release-readme.txt'
    if (Test-Path -LiteralPath $tplPath) {
        $enc = New-Object System.Text.UTF8Encoding($false)
        $text = [System.IO.File]::ReadAllText($tplPath, [System.Text.Encoding]::UTF8).Replace('{{VERSION}}', $Version)
        [System.IO.File]::WriteAllText((Join-Path $stage 'README.txt'), $text, $enc)
        Write-Host '  + README.txt'
    }

    # ---- 7) Atomic swap: rename the old artifact to a backup, staging becomes the live directory (auto-rollback on failure) ----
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
            if (-not $relMoved) { Fail ('the release directory still exists after moving the old artifact away, aborting the swap (the old directory was not touched): ' + $rel) }
            Write-Host ('  [swap] old artifact kept as: ' + $backup)
        }
        if ($FailAt -eq 'swap' -or $FailAt -eq 'restore') { throw '(fault injection) simulating a staging move-in failure' }
        Move-Item -LiteralPath $stage -Destination $rel -ErrorAction Stop
    }
    catch {
        $swapErr = $_.Exception.Message
        if (-not $relMoved) {
            # The old directory was not moved away; the live artifact is still in place, so no rollback is needed
            Fail ('swap aborted, the release directory was not affected: ' + $rel + '; reason: ' + $swapErr)
        }
        # The old directory was moved away: try moving the backup back into place
        $restoreErr = ''
        $restored = $false
        try {
            if ($FailAt -eq 'restore') { throw '(fault injection) simulating a restore failure' }
            if (Test-Path -LiteralPath $rel) { throw ('restore target already exists, refusing to overwrite: ' + $rel) }
            Move-Item -LiteralPath $backup -Destination $rel -ErrorAction Stop
            $newPrint = Get-DirFingerprint $rel
            if ($newPrint.Files -ne $oldPrint.Files -or $newPrint.ExeLen -ne $oldPrint.ExeLen) {
                throw ('moved back but the content check does not match: expected ' + $oldPrint.Files + ' files / exe ' + $oldPrint.ExeLen + ' B, actual ' + $newPrint.Files + ' files / exe ' + $newPrint.ExeLen + ' B')
            }
            $restored = $true
        }
        catch {
            $restoreErr = $_.Exception.Message
        }
        if ($restored) {
            Fail ('Swap failed, original release directory restored (file count and installer size verified): ' + $rel + '; reason: ' + $swapErr)
        }
        # Restore failed: keep staging and the backup, print their paths and states, and leave it to manual handling
        $protectStage = $true
        $relState = 'missing'
        if (Test-Path -LiteralPath $rel) { $relState = 'exists (possibly incomplete, not overwritten)' }
        $bakState = 'missing'
        if (Test-Path -LiteralPath $backup) { $bakState = 'exists (kept, usable for manual recovery)' }
        Fail ('Swap failed and automatic restore failed, manual action required (nothing was deleted): release=' + $rel + ' (' + $relState + '); backup=' + $backup + ' (' + $bakState + '); staging=' + $stage + ' (kept); swap failure reason: ' + $swapErr + '; restore failure reason: ' + $restoreErr)
    }
    $ok = $true
    # Keep only the most recent .bak and clean up older ones (these are backups this script created itself)
    Get-ChildItem -LiteralPath $Out -Directory -Force -ErrorAction SilentlyContinue | Where-Object { $_.Name -like ($leaf + '.bak-*') } | Sort-Object Name -Descending | Select-Object -Skip 1 | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
}
catch {
    $m = $_.Exception.Message
    if ($m.StartsWith('[package]')) { throw }   # Fail already carries a prefix, so rethrow as-is
    Fail ('packaging failed (the live artifact was not touched): ' + $m)
}
finally {
    if (-not $ok -and (Test-Path -LiteralPath $stage)) {
        if ($KeepStage -or $protectStage) { Write-Warning ('keeping the failed staging directory for troubleshooting: ' + $stage) }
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
