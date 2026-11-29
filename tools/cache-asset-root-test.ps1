<#
Regression test: the deploy cache counts the contents of the "api/" and "fonts/" directories into the deploy signature,
but the fingerprint used to locate them as Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "api"),
which only holds for the dev layout (<Neutraled>\gui\bin\Release\net9.0-windows\).

The release/install layout is <Neutraled>\bin\ntl-gui.exe, and going up 4 levels lands on <game root>\..\api (nonexistent)
⇒ the fingerprint is always "noapi" / "nofonts" ⇒ changing api/*.gml or the font pack leaves the signature unchanged
⇒ --launch / --deploy hit the stale cache and silently run the old API (the only workaround is --force).

Locating rule after the fix (Cache.AssetRoot()): walk up at most 8 levels from AppContext.BaseDirectory and
find a directory that "contains an api subdirectory, and also has one of builder\, fonts\, lang\ at the same level".
So the simulated release layout this script builds only needs to satisfy those two conditions:
  <tmp>\Neutraled\bin\ntl-gui.dll     ← copy of the dev build artifact (bin and api at the same level)
  <tmp>\Neutraled\api\...             ← copy of the real api/ (provides the api subdirectory)
  <tmp>\Neutraled\fonts\...           ← copy of the real fonts/ (provides fonts at the same level, about 1.3 MB)

Assertions:
  T1 dev layout api fingerprint is valid (16 hex)
  T2 simulated release layout api fingerprint is parsable (noapi before the fix)
  T3 release layout and dev layout api fingerprints match
  T4 after changing the mtime of api/*.gml the fingerprint changes (proving the directory contents are read, not a constant)
  T5 when the api directory is missing it degrades to noapi and exits normally
  T5g guard: T5's rename only touches the temp layout and never the real repository api/

Usage:
  pwsh -File tools\cache-asset-root-test.ps1            # cleans up the temp directory automatically when done
  pwsh -File tools\cache-asset-root-test.ps1 -Keep      # keeps the temp directory for troubleshooting
  pwsh -File tools\cache-asset-root-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
Exit codes: 0 all passed; 1 an assertion failed; 2 environment not satisfied (missing build artifacts / missing dotnet / layout copy failed).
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
    # Works with Chinese/English output (L() switches labels by language)
    $m = [regex]::Match($text, '(?m)^\s*(?:api 指纹|api fingerprint)\s*:\s*(\S+)')
    if ($m.Success) { return $m.Groups[1].Value }
    $m = [regex]::Match($text, '(?m)^.*\bapi\b[^\r\n:]*:\s*(\S+)\s*$')
    if ($m.Success) { return $m.Groups[1].Value }
    return ''
}

function Invoke-CacheCheck([string]$dllPath) {
    # Native commands writing to stderr make Stop throw NativeCommandError; degrade locally here so the exit code can be read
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

Write-Host "===== Deploy cache asset fingerprint regression test ====="
if (-not (Test-Path -LiteralPath $devDll)) {
    Write-Host "missing dev build artifact: $devDll"
    Write-Host "run first: dotnet build gui\Neutraled.Gui.csproj -c Release"
    exit 2
}
$script:dotnet = Resolve-Dotnet
if (-not $script:dotnet) {
    Write-Host 'dotnet.exe not found (pass -DotnetRoot to point at it)'
    exit 2
}
$env:DOTNET_ROOT = Split-Path -Parent $script:dotnet
Write-Host ("dotnet : " + $script:dotnet)
Write-Host ("dev dll: " + $devDll)

$tmpRoot = Join-Path $env:TEMP ('ntl-cache-fp-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$code = 0
$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    # --- T1: dev layout baseline
    $dev = Invoke-CacheCheck $devDll
    $devFp = Get-ApiFingerprint $dev.Text
    Assert 'T1 dev layout api fingerprint is valid' ($dev.Code -eq 0 -and $devFp -match '^[0-9a-f]{16}$') ("api=" + $devFp)

    # --- Build the simulated release layout (copy into a temp directory unique to this run)
    Write-Host ("temp layout: " + $tmpRoot)
    $ntl = New-PublishLayout $tmpRoot
    $pubDll = Join-Path $ntl 'bin\ntl-gui.dll'
    if (-not (Test-Path -LiteralPath $pubDll)) { throw ('temp layout is missing ' + $pubDll) }

    $pub = Invoke-CacheCheck $pubDll
    $pubFp = Get-ApiFingerprint $pub.Text
    Assert 'T2 simulated release layout api fingerprint is parsable (noapi before the fix)' ($pub.Code -eq 0 -and $pubFp -match '^[0-9a-f]{16}$') ("api=" + $pubFp)
    Assert 'T3 release layout and dev layout api fingerprints match' ($pubFp -ne '' -and $pubFp -eq $devFp) ("dev=" + $devFp + " pub=" + $pubFp)

    # --- T4: the fingerprint really reads the api directory contents (change one file's mtime; the fingerprint must change)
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
        Assert 'T4 fingerprint changes after touching an api file (proves it is not a constant)' ($pubFp2 -match '^[0-9a-f]{16}$' -and $pubFp2 -ne $pubFp) ("before=" + $pubFp + " after=" + $pubFp2)
    }
    else {
        Assert 'T4 fingerprint changes after touching an api file (proves it is not a constant)' $false 'no api/*.gml available to touch'
    }

    # --- T5: when the api directory is missing, degrade to noapi without crashing (always rename back after the assertion, pass or fail)
    $apiDir = Join-Path $ntl 'api'
    $apiAway = Join-Path $ntl 'api-away'

    # --- T5g safety guard: T5 renames the api directory, so first prove the target is inside this run's temp layout.
    #     renaming the real repository api/ would break builds and other tests, so the check is written as a reusable scriptblock,
    #     plus one inverted assertion against "the real api" (must be judged unsafe), proving the guard itself discriminates.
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
    Assert 'T5g-1 T5 rename target is inside the temp layout (never touches the real repo api)' (& $isSafeT5Target $apiDir) ("target=" + $apiFull)
    Assert 'T5g-2 the guard judges the real repo api unsafe (has discriminating power)' (-not (& $isSafeT5Target $realApi)) ("real=" + $realFull)
    if (-not (& $isSafeT5Target $apiDir)) {
        throw ('refusing to run the T5 rename outside the temp layout: ' + $apiFull)
    }
    try {
        Rename-Item -LiteralPath $apiDir -NewName 'api-away'
        $pub3 = Invoke-CacheCheck $pubDll
        $pubFp3 = Get-ApiFingerprint $pub3.Text
        Assert 'T5 missing api directory degrades to noapi and exits normally' ($pub3.Code -eq 0 -and $pubFp3 -eq 'noapi') ("api=" + $pubFp3)
    }
    finally {
        if (Test-Path -LiteralPath $apiAway) { Rename-Item -LiteralPath $apiAway -NewName 'api' }
    }
}
catch {
    Write-Host ("[ERROR] " + $_.Exception.Message) -ForegroundColor Red
    $code = 2
}
finally {
    $sw.Stop()
    Write-Host ("elapsed: " + [int]$sw.Elapsed.TotalMilliseconds + " ms")
    if ($Keep) { Write-Host ("temp layout kept: " + $tmpRoot) }
    elseif (Test-Path -LiteralPath $tmpRoot) {
        try { Remove-Item -LiteralPath $tmpRoot -Recurse -Force -ErrorAction Stop }
        catch { Write-Host ("[warn] failed to clean up the temp directory, delete it manually: " + $tmpRoot + "  " + $_.Exception.Message) -ForegroundColor Yellow }
    }
}

if ($code -ne 0) { exit $code }
Write-Host ''
if ($script:fail -eq 0) { Write-Host 'result: all passed'; exit 0 }
Write-Host ("result: " + $script:fail + " check(s) failed")
exit 1
