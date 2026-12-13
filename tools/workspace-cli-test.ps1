<#
.SYNOPSIS
    P3-R6 Workstream D end-to-end tests for the read-only workspace CLI.

.DESCRIPTION
    Builds the real GUI/Builder executable and invokes it through the production entry point.
    Temporary fixtures cover Open, Validate, config/environment, resource indexing, dependency
    resolution, coexistence analysis, invalid/missing inputs, locked-file I/O failures, dependency errors, reparse points,
    diagnostic severity/exit mapping, and byte-for-byte zero-write behavior.

    All fixture data is created under a unique temp directory and removed unless -Keep is passed.
    The script does not access or modify a game save or install directory.

    Exit codes: 0 = all checks passed; 1 = checks failed; 2 = SDK/build environment unavailable.
#>
[CmdletBinding()]
param(
    [string] $RepoRoot,
    [switch] $Keep,
    [switch] $NoBuild
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

if (-not $RepoRoot) { $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }
$builderProject = Join-Path $RepoRoot 'builder\Neutraled.Builder.csproj'
$guiProject = Join-Path $RepoRoot 'gui\Neutraled.Gui.csproj'
foreach ($path in @($builderProject, $guiProject, (Join-Path $RepoRoot 'builder\WorkspaceCli.cs'))) {
    if (-not (Test-Path -LiteralPath $path)) { Write-Output "ERROR: required source not found: $path"; exit 2 }
}

$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnetPath)) { Write-Output 'ERROR: .NET SDK executable not found'; exit 2 }
if ($PSVersionTable.PSVersion.Major -lt 7) { Write-Output 'ERROR: PowerShell 7 or later is required'; exit 2 }

if (-not $env:NTL_UTMT_DIR -or -not (Test-Path -LiteralPath (Join-Path $env:NTL_UTMT_DIR 'UndertaleModLib.dll'))) {
    Write-Output 'ERROR: set NTL_UTMT_DIR to a UTMT directory containing UndertaleModLib.dll'; exit 2
}

$guiDll = Join-Path $RepoRoot 'gui\bin\Debug\net9.0-windows\ntl-gui.dll'
$buildExit = 0
if (-not $NoBuild) {
    $buildOutput = & $dotnetPath build $guiProject -c Debug --no-incremental --nologo 2>&1
    $buildExit = $LASTEXITCODE
    $buildOutput | ForEach-Object { Write-Output $_ }
}
if ($buildExit -ne 0 -or -not (Test-Path -LiteralPath $guiDll)) {
    Write-Output "ERROR: GUI/Builder Debug build failed; exit=$buildExit"
    exit 2
}

$tempRoot = Join-Path ([IO.Path]::GetTempPath()) ('ntl-workspace-cli-test-' + [guid]::NewGuid().ToString('N'))
$tempFullPath = [IO.Path]::GetFullPath($tempRoot)
$tempParent = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$isExpectedTemp = $tempFullPath.StartsWith($tempParent, [StringComparison]::OrdinalIgnoreCase) `
    -and [IO.Path]::GetFileName($tempFullPath).StartsWith('ntl-workspace-cli-test-', [StringComparison]::Ordinal)
if (-not $isExpectedTemp) {
    Write-Output "ERROR: refusing to use unexpected temporary fixture path: $tempFullPath"
    exit 2
}
$work = Join-Path $tempRoot 'fixtures'
New-Item -ItemType Directory -Path $work | Out-Null
$utf8NoBom = [Text.UTF8Encoding]::new($false)
$script:checks = 0
$script:failures = 0
$script:skips = 0

function Check([bool] $ok, [string] $label, [string] $detail = '') {
    $script:checks++
    if ($ok) { Write-Host "PASS $label" }
    else { $script:failures++; Write-Host ("FAIL " + $label + $(if ($detail) { ' :: ' + $detail } else { '' })) }
}

function Skip([string] $label, [string] $reason) {
    $script:skips++
    Write-Host "SKIP $label :: $reason"
}

function Write-Utf8([string] $path, [string] $text) {
    [IO.File]::WriteAllText($path, $text, $utf8NoBom)
}

function New-Workspace([string] $name, [bool] $withMods = $true) {
    $root = Join-Path $work $name
    foreach ($relative in @('mods', '.ntl\cache', '.ntl\tmp', '.ntl\diagnostics', 'reports')) {
        New-Item -ItemType Directory -Path (Join-Path $root $relative) -Force | Out-Null
    }
    Write-Utf8 (Join-Path $root 'workspace.json') @'
{"schemaVersion":1,"workspaceId":"cli-test","displayName":"CLI Test","createdBy":"workspace-cli-test"}
'@
    if ($withMods) {
        $modA = Join-Path $root 'mods\mod-a'
        $modB = Join-Path $root 'mods\mod-b'
        New-Item -ItemType Directory -Path (Join-Path $modA 'assets') -Force | Out-Null
        New-Item -ItemType Directory -Path $modB -Force | Out-Null
        Write-Utf8 (Join-Path $modA 'ntlmod.json') @'
{"manifestVersion":2,"id":"mod-a","name":"Mod A","version":"1.0.0","resources":[{"path":"assets/data.txt"}],"dependencies":[{"id":"mod-b","version":">=1.0.0"},{"id":"mod-optional","optional":true}]}
'@
        Write-Utf8 (Join-Path $modA 'assets\data.txt') 'resource-a'
        Write-Utf8 (Join-Path $modB 'ntlmod.json') '{"manifestVersion":2,"id":"mod-b","name":"Mod B","version":"1.2.0"}'
    }
    return $root
}

function Get-TreeSnapshot([string] $root) {
    $records = [Collections.Generic.List[string]]::new()
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push([IO.Path]::GetFullPath($root))
    while ($pending.Count -gt 0) {
        $directory = $pending.Pop()
        foreach ($entry in [IO.Directory]::GetFileSystemEntries($directory)) {
            $attributes = [IO.File]::GetAttributes($entry)
            $relative = [IO.Path]::GetRelativePath($root, $entry).Replace('\', '/')
            if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                $records.Add("$relative|REPARSE|$attributes")
                continue
            }
            if (($attributes -band [IO.FileAttributes]::Directory) -ne 0) {
                $records.Add("$relative|DIR|$attributes")
                $pending.Push($entry)
            } else {
                $stream = [IO.File]::OpenRead($entry)
                try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
                finally { $stream.Dispose() }
                $records.Add("$relative|FILE|$([IO.FileInfo]::new($entry).Length)|$hash")
            }
        }
    }
    return (($records | Sort-Object) -join "`n")
}

function Invoke-Cli([string[]] $arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $dotnetPath
    $start.WorkingDirectory = $work
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.ArgumentList.Add($guiDll)
    foreach ($argument in $arguments) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    $stdoutTask = $process.StandardOutput.ReadToEndAsync()
    $stderrTask = $process.StandardError.ReadToEndAsync()
    $process.WaitForExit()
    return [pscustomobject]@{ Exit = $process.ExitCode; Out = $stdoutTask.GetAwaiter().GetResult(); Err = $stderrTask.GetAwaiter().GetResult() }
}

function Invoke-Case([string] $label, [string] $switch, [string] $root, [int] $expectedExit,
    [string] $expectedCode = '', [string[]] $extra = @(), [bool] $expectJson = $true) {
    $before = if (Test-Path -LiteralPath $root) { Get-TreeSnapshot $root } else { '<MISSING>' }
    $args = @($switch, $root) + $extra
    $result = Invoke-Cli $args
    $after = if (Test-Path -LiteralPath $root) { Get-TreeSnapshot $root } else { '<MISSING>' }
    $text = if ($null -eq $result.Out) { '' } else { $result.Out.Trim() }
    $document = $null
    $jsonOk = $false
    if ($text.Length -gt 0) {
        try { $document = $text | ConvertFrom-Json -ErrorAction Stop; $jsonOk = $text.StartsWith('{') -and $text.EndsWith('}') }
        catch { $jsonOk = $false }
    }
    $codes = if ($document -and $document.diagnostics) { (@($document.diagnostics | ForEach-Object { $_.code }) -join ',') } else { '' }
    $detail = "exit=$($result.Exit) expected=$expectedExit codes=$codes stderr=$($result.Err.Trim())"
    $protocolOk = $result.Exit -eq $expectedExit
    if ($expectJson) {
        $protocolOk = $protocolOk -and $jsonOk -and $document.tool -eq 'ntl-workspace' -and $document.readOnly -eq $true
        if ($jsonOk) { $protocolOk = $protocolOk -and $document.exitCode -eq $result.Exit -and $document.command -eq $switch.Replace('--workspace-', '') }
    }
    if ($expectedCode) { $protocolOk = $protocolOk -and @($document.diagnostics | Where-Object { $_.code -eq $expectedCode }).Count -gt 0 }
    Check $protocolOk "$label protocol/exit" $detail
    Check ($before -ceq $after) "$label read-only snapshot" 'filesystem tree changed'
    return [pscustomobject]@{ Result = $result; Document = $document; Snapshot = $before }
}

try {
    Write-Output "dotnet: $dotnetPath"
    Write-Output "gui: $guiDll"
    Write-Output "fixtures: $work"

    $valid = New-Workspace 'valid'
    $opened = Invoke-Case 'open/valid' '--workspace-open' $valid 0
    Check ($opened.Document.workspace.structureValid -and $opened.Document.workspace.mods.Count -eq 2) 'open returns real workspace model'

    $ignoredGameRoot = Join-Path $work 'must-not-be-probed-as-game-root'
    $independent = Invoke-Case 'open/independent-of-game-install' '--workspace-open' $valid 0 '' @('--game', $ignoredGameRoot)
    Check (-not (Test-Path -LiteralPath $ignoredGameRoot) -and $independent.Document.workspace.structureValid) 'workspace CLI does not probe or create the game root'

    $validated = Invoke-Case 'validate/valid' '--workspace-validate' $valid 0
    Check ($validated.Document.workspace.metadata.workspaceId -eq 'cli-test') 'validate returns metadata'

    $configMissing = Invoke-Case 'config/unconfigured' '--workspace-config' $valid 2 'CFG-ENV-UNCONFIGURED'
    Check ($configMissing.Document.config.found -eq $false -and $configMissing.Document.environment.status -eq 'Unconfigured' -and -not $configMissing.Document.environment.configured) 'config distinguishes missing and unconfigured'

    $environmentRoot = Join-Path $work 'explicit-environment'
    New-Item -ItemType Directory -Path $environmentRoot -Force | Out-Null
    $environmentFile = Join-Path $environmentRoot 'data.win'
    Write-Utf8 $environmentFile 'test-only'
    $environmentWorkspace = New-Workspace 'configured'
    $environmentConfigDir = Join-Path $environmentWorkspace '.ntl'
    $environmentConfig = '{"schemaVersion":1,"workspaceId":"cli-test","displayName":"CLI Test","environment":{"kind":"custom","gameRoot":' + (ConvertTo-Json -Compress $environmentRoot) + ',"dataWin":' + (ConvertTo-Json -Compress $environmentFile) + '}}'
    Write-Utf8 (Join-Path $environmentConfigDir 'config.json') $environmentConfig
    $configured = Invoke-Case 'config/verified-environment' '--workspace-config' $environmentWorkspace 2 'CFG-ENV-VERIFIED'
    Check ($configured.Document.config.found -and $configured.Document.environment.verified -and $configured.Document.environment.normalizedRoot -eq $environmentRoot) 'config reads and validates explicit environment paths'

    $invalidConfigWorkspace = New-Workspace 'config-unsupported-schema'
    $invalidConfigPath = Join-Path $invalidConfigWorkspace '.ntl\config.json'
    Write-Utf8 $invalidConfigPath '{"schemaVersion":999,"workspaceId":"cli-test"}'
    $invalidConfig = Invoke-Case 'config/unsupported-schema' '--workspace-config' $invalidConfigWorkspace 3 'CFG-VERSION-UNSUPPORTED'
    Check (@($invalidConfig.Document.diagnostics | Where-Object { $_.code -eq 'CFG-VERSION-UNSUPPORTED' }).Count -eq 1 -and @($invalidConfig.Document.diagnostics | Where-Object { $_.code -eq 'CFG-ENV-INACCESSIBLE' }).Count -eq 1) 'config errors are deduplicated across Load and environment validation'

    Write-Utf8 (Join-Path $valid 'mods\mod-a\extra.txt') 'intentionally undeclared resource for info severity'
    $resources = Invoke-Case 'resources/index' '--workspace-resources' $valid 2 'RES-UNDECLARED'
    Check ($resources.Document.resources.cacheWritten -eq $false -and @($resources.Document.resources.records | Where-Object { $_.path -eq 'mods/mod-a/assets/data.txt' }).Count -eq 1) 'resources use in-memory Builder index'
    $filtered = Invoke-Case 'resources/filter' '--workspace-resources' $valid 2 '' @('--workspace-filter', 'mods/mod-a/assets/data.txt')
    Check ($filtered.Document.resources.filter -eq 'mods/mod-a/assets/data.txt' -and $filtered.Document.resources.emitted -eq 1) 'resources filter is applied' ("filter=" + $filtered.Document.resources.filter + " emitted=" + $filtered.Document.resources.emitted + " paths=" + (@($filtered.Document.resources.records | ForEach-Object { $_.path }) -join ','))

    $dependencies = Invoke-Case 'dependencies/resolved-and-optional-info' '--workspace-dependencies' $valid 2 'DEP-OPTIONAL-MISSING'
    Check (@($dependencies.Document.dependencies.edges | Where-Object { $_.from -eq 'mod-a' -and $_.to -eq 'mod-b' -and $_.satisfied }).Count -eq 1) 'dependencies use real resolver graph'
    Check ($null -ne $dependencies.Document.dependencies.topologicalOrder -and $dependencies.Document.dependencies.topologicalOrder.Count -eq 2) 'dependencies include valid topology'

    $conflictRoot = New-Workspace 'coexistence-conflict'
    Write-Utf8 (Join-Path $conflictRoot 'mods\mod-b\ntlmod.json') '{"manifestVersion":2,"id":"mod-b","name":"Mod B","version":"1.2.0","resources":[{"path":"assets/data.txt"}]}'
    $conflictBefore = Get-TreeSnapshot $conflictRoot
    $conflicts = Invoke-Case 'coexistence/conflict-report' '--workspace-conflicts' $conflictRoot 3 'COEX-RESOURCE-CONFLICT'
    Check ($conflicts.Document.conflicts.analysisOnly -and @($conflicts.Document.conflicts.diagnostics | Where-Object { $_.code -eq 'COEX-RESOURCE-CONFLICT' -and $_.modDirectories.Count -eq 2 }).Count -eq 1) 'coexistence CLI reports both Mod directories without choosing a winner'
    Check ((Get-TreeSnapshot $conflictRoot) -ceq $conflictBefore) 'coexistence CLI leaves the workspace byte-identical'

    $warningRoot = New-Workspace 'warning'
    Write-Utf8 (Join-Path $warningRoot 'notes.md') 'unknown top-level file'
    $warning = Invoke-Case 'diagnostics/info-maps-to-exit-2' '--workspace-open' $warningRoot 2 'WS-UNKNOWN-ENTRY'
    Check (@($warning.Document.diagnostics | Where-Object { $_.severity -eq 'Info' }).Count -gt 0) 'info diagnostic is preserved'

    $invalidRoot = New-Workspace 'invalid-schema'
    Write-Utf8 (Join-Path $invalidRoot 'workspace.json') '{"schemaVersion":999,"workspaceId":"cli-test","displayName":"CLI Test"}'
    $invalid = Invoke-Case 'open/unsupported-workspace-schema' '--workspace-open' $invalidRoot 3 'WS-METADATA-VERSION'
    $invalidBefore = Get-TreeSnapshot $invalidRoot
    $again = Invoke-Cli @('--workspace-open', $invalidRoot)
    Check ((Get-TreeSnapshot $invalidRoot) -ceq $invalidBefore -and $again.Out -eq $invalid.Result.Out) 'invalid workspace is neither repaired nor rewritten'

    $missing = Join-Path $work 'does-not-exist'
    $missingResult = Invoke-Case 'open/missing-root' '--workspace-open' $missing 3 'WS-ROOT-MISSING'
    Check (-not (Test-Path -LiteralPath $missing)) 'missing-root query does not create directory'

    $badFilter = Invoke-Case 'resources/invalid-filter' '--workspace-resources' $valid 3 'WS-INVALID-ARGUMENT' @('--workspace-filter', '..\escape')

    $filterMisuse = Invoke-Case 'arguments/filter-only-resources' '--workspace-open' $valid 3 'WS-INVALID-ARGUMENT' @('--workspace-filter', 'mods')

    $dependencyErrorRoot = New-Workspace 'dependency-error'
    $depFile = Join-Path $dependencyErrorRoot 'mods\mod-a\ntlmod.json'
    Write-Utf8 $depFile '{"manifestVersion":2,"id":"mod-a","name":"Mod A","version":"1.0.0","dependencies":[{"id":"not-installed","version":">=1.0.0"}]}'
    $dependencyError = Invoke-Case 'dependencies/missing-required' '--workspace-dependencies' $dependencyErrorRoot 3 'DEP-MISSING'
    Check ($dependencyError.Document.dependencies.unresolvedCount -gt 0) 'dependency error is explicit in structured result'

    $lockedWorkspace = New-Workspace 'locked-metadata' $false
    $lockedPath = Join-Path $lockedWorkspace 'workspace.json'
    $lockedBefore = Get-TreeSnapshot $lockedWorkspace
    $lockedStream = [IO.File]::Open($lockedPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try { $locked = Invoke-Cli @('--workspace-open', $lockedWorkspace) }
    finally { $lockedStream.Dispose() }
    Check ($locked.Exit -eq 4 -and $locked.Out -match '"code": "WS-READ-FAILED"' -and $locked.Out -match '"exitCode": 4') 'locked workspace metadata maps to I/O exit 4' "exit=$($locked.Exit) stdout=$($locked.Out) stderr=$($locked.Err)"
    Check ((Get-TreeSnapshot $lockedWorkspace) -ceq $lockedBefore) 'locked metadata read-only snapshot'

    $lockedConfigWorkspace = New-Workspace 'locked-config' $false
    $lockedConfigPath = Join-Path $lockedConfigWorkspace '.ntl\config.json'
    Write-Utf8 $lockedConfigPath '{"schemaVersion":1}'
    $configBefore = Get-TreeSnapshot $lockedConfigWorkspace
    $lockedConfigStream = [IO.File]::Open($lockedConfigPath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try { $lockedConfig = Invoke-Cli @('--workspace-config', $lockedConfigWorkspace) }
    finally { $lockedConfigStream.Dispose() }
    Check ($lockedConfig.Exit -eq 4 -and $lockedConfig.Out -match '"code": "CFG-READ-FAILED"' -and $lockedConfig.Out -match '"exitCode": 4') 'locked config file maps to I/O exit 4' "exit=$($lockedConfig.Exit) stdout=$($lockedConfig.Out) stderr=$($lockedConfig.Err)"
    Check ((Get-TreeSnapshot $lockedConfigWorkspace) -ceq $configBefore) 'locked config read-only snapshot'

    $reparseWorkspace = New-Workspace 'reparse'
    $outside = Join-Path $work 'outside-target'
    New-Item -ItemType Directory -Path $outside | Out-Null
    Write-Utf8 (Join-Path $outside 'secret.txt') 'outside data'
    $outsideBefore = Get-TreeSnapshot $outside
    $junction = Join-Path $reparseWorkspace 'mods\mod-a\assets\outside-link'
    try {
        New-Item -ItemType Junction -Path $junction -Target $outside -ErrorAction Stop | Out-Null
        $reparse = Invoke-Case 'resources/reparse-point' '--workspace-resources' $reparseWorkspace 3 'RES-REPARSE-POINT'
        Check (@($reparse.Document.resources.records | Where-Object { $_.path -like '*outside-link*' }).Count -eq 0) 'resource query does not follow reparse target'
        Check ((Get-TreeSnapshot $outside) -ceq $outsideBefore) 'outside fixture unchanged'
    } catch {
        Skip 'resources/reparse-point' ("junction creation or inspection unavailable: " + $_.Exception.Message)
    }

    $help = Invoke-Cli @('--help', '--audit')
    Check ($help.Exit -eq 0 -and $help.Out -match 'audit.*PASS|PASS.*audit|无遗漏|覆盖') 'CLI help catalog audit' "exit=$($help.Exit) output=$($help.Out)"

    Write-Output "RESULT: $(if ($script:failures -eq 0) { 'OK' } else { 'FAIL' }) checks=$script:checks failures=$script:failures skips=$script:skips"
    if ($script:failures -eq 0) { exit 0 } else { exit 1 }
}
catch {
    Write-Output ("EXCEPTION: " + $_.ToString())
    Write-Output "RESULT: FAIL checks=$script:checks failures=$($script:failures + 1) skips=$script:skips"
    exit 1
}
finally {
    if ($Keep) { Write-Output "KEEP: $tempRoot" }
    elseif (Test-Path -LiteralPath $tempRoot) {
        $resolvedTemp = [IO.Path]::GetFullPath($tempRoot)
        $isExpectedTemp = $resolvedTemp.StartsWith($tempParent, [StringComparison]::OrdinalIgnoreCase) `
            -and [IO.Path]::GetFileName($resolvedTemp).StartsWith('ntl-workspace-cli-test-', [StringComparison]::Ordinal)
        if ($isExpectedTemp) {
            Remove-Item -LiteralPath $resolvedTemp -Recurse -Force
        } else {
            Write-Output "CLEANUP-SKIPPED: unexpected temporary path: $resolvedTemp"
        }
    }
}
