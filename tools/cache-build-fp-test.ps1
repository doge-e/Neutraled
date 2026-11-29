<#
Regression test: in the dev layout (dotnet gui\bin\Release\net9.0-windows\ntl-gui.dll),
the deploy signature's build= entry must reflect a rebuild of **ntl-gui.dll / ntl-builder.dll themselves**,
not the dotnet host exe, and must not count only the entry assembly.

Symptom (before the fix):
  · Cache.BuilderFingerprint() used Environment.ProcessPath; in the dev layout that points at dotnet.exe
    (fixed length+mtime) ⇒ changing builder sources and rebuilding the dll leaves the signature unchanged
  · when only the entry assembly was counted (ntl-gui.dll, about 179 KB, rarely rebuilt), the signature stayed the same even when
    ntl-builder.dll — where the deploy/inject logic really lives — changed (confirmed by measurement)
  ⇒ --launch / --deploy hit the stale cache and silently use the old injection patch (the only workaround is --force)

Isolation design (the focus of this version):
  First copy the whole "dev layout" to %TEMP%\ntl-build-fp-<time>-<PID>\Neutraled\
    bin   ← full copy of gui\bin\Release\net9.0-windows\ (about 190 MB)
    api   ← copy of the real api/
    fonts ← copy of the real fonts/ (about 1.3 MB)
  Only then is mtime changed on the **temporary copy** to reproduce the defect; the repository's build artifacts are read-only,
  so a failing, throwing or interrupted test leaves no modifications in the repository.

Assertions:
  S1 temp layout --cache-check can get a 16-hex-digit state signature (baseline)
  S2 after changing only the mtime of ntl-gui.dll (content unchanged), the state signature must change
  S2b after changing only the mtime of ntl-builder.dll, the state signature must change
  S3 after restoring the mtime, the state signature must return to the baseline

Usage:
  pwsh -File tools\cache-build-fp-test.ps1
  pwsh -File tools\cache-build-fp-test.ps1 -Keep        # keep the temp layout for troubleshooting
  pwsh -File tools\cache-build-fp-test.ps1 -DotnetRoot 'C:\Users\me\.dotnet'
Exit codes: 0 passed; 1 failed; 2 environment not satisfied (missing build artifacts / missing dotnet / layout copy failed).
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

Write-Host "===== Cache build fingerprint regression test (temp copy layout) ====="
if (-not (Test-Path -LiteralPath $devDll)) {
    Write-Host "missing dev build artifact: $devDll"
    Write-Host "run first: dotnet build gui\Neutraled.Gui.csproj -c Release"
    exit 2
}
$script:dotnet = Resolve-Dotnet
if (-not $script:dotnet) { Write-Host 'dotnet.exe not found (pass -DotnetRoot to point at it)'; exit 2 }
$env:DOTNET_ROOT = Split-Path -Parent $script:dotnet
Write-Host ("dotnet : " + $script:dotnet)
Write-Host ("dev src : " + $devOut)

$tmpRoot = Join-Path $env:TEMP ('ntl-build-fp-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + $PID)
$code = 0
$sw = [System.Diagnostics.Stopwatch]::StartNew()
try {
    Write-Host ("temp layout: " + $tmpRoot)
    $ntl = New-TempLayout $tmpRoot
    $pubDll = Join-Path $ntl 'bin\ntl-gui.dll'
    $builderDll = Join-Path $ntl 'bin\ntl-builder.dll'
    if (-not (Test-Path -LiteralPath $pubDll)) { throw ('temp layout is missing ' + $pubDll) }

    $guiOrig = (Get-Item -LiteralPath $pubDll).LastWriteTimeUtc
    $bOrig = $null
    $guiTouched = $false
    $bTouched = $false
    try {
        $base = Invoke-CacheCheck $pubDll
        $baseSig = Get-StatusSig $base.Text
        Assert 'S1 temp layout state signature is readable' ($base.Code -eq 0 -and $baseSig -ne '') ("sig=" + $baseSig)

        # S2: change only the mtime of ntl-gui.dll (content unchanged)
        Set-MtimeUtc $pubDll $guiOrig.AddHours(3)
        $guiTouched = $true
        $t = Invoke-CacheCheck $pubDll
        $tSig = Get-StatusSig $t.Text
        Set-MtimeUtc $pubDll $guiOrig
        $guiTouched = $false
        Assert 'S2 signature changes after touching the ntl-gui.dll mtime (unchanged before the fix)' ($tSig -ne '' -and $tSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $tSig)

        # S2b: change only the mtime of ntl-builder.dll (where the deploy/inject logic really lives)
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
            Assert 'S2b signature changes after touching the ntl-builder.dll mtime (unchanged before the fix)' ($btSig -ne '' -and $btSig -ne $baseSig) ("base=" + $baseSig + " touched=" + $btSig)
        }
        else { Write-Host ("SKIP  S2b missing " + $builderDll) }

        $r = Invoke-CacheCheck $pubDll
        $rSig = Get-StatusSig $r.Text
        Assert 'S3 signature returns to the baseline after restoring the mtime' ($rSig -eq $baseSig) ("restored=" + $rSig + " base=" + $baseSig)
    }
    finally {
        # Belt and braces: whether an assertion fails or an exception is thrown, restore the temp copy's mtime first
        if ($guiTouched -and (Test-Path -LiteralPath $pubDll)) { Set-MtimeUtc $pubDll $guiOrig }
        if ($bTouched -and $bOrig -and (Test-Path -LiteralPath $builderDll)) { Set-MtimeUtc $builderDll $bOrig }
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
