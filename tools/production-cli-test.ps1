#requires -Version 7.4
<#
  P3-R9 / Task150. Independent production CLI processes, the real Builder and disposable fixtures.
  Use -NoBuild only after a current Debug GUI build. No real game, installation or network access.
  The isolated crash driver below exclusively calls the service to seed an interrupted operation.
#>
[CmdletBinding()]
param([switch] $NoBuild)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$gui = Join-Path $repo 'gui/bin/Debug/net9.0-windows/ntl-gui.dll'
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
if (-not $NoBuild) {
    & $dotnet build (Join-Path $repo 'gui/Neutraled.Gui.csproj') -c Debug --nologo
    if ($LASTEXITCODE -ne 0) { exit 2 }
}
if (-not (Test-Path -LiteralPath $gui -PathType Leaf)) { throw 'A current Debug GUI build is required' }

$work = [IO.Directory]::CreateTempSubdirectory('ntl-production-cli-').FullName
$ws = Join-Path $work 'space one'
$game = Join-Path $work 'synthetic'
$script:checks = 0
$script:failures = 0

function Confirm-Test([bool] $ok, [string] $label, [string] $detail = '') {
    $script:checks++
    if ($ok) { Write-Host "PASS $label" }
    else {
        $script:failures++
        Write-Host "FAIL $label $detail"
    }
}

function Get-Snapshot([string] $root) {
    $rows = foreach ($entry in Get-ChildItem -LiteralPath $root -Recurse -Force) {
        $path = [IO.Path]::GetRelativePath($root, $entry.FullName)
        if ($entry.PSIsContainer) { "$path/" }
        else { "$path|$($entry.Length)|$((Get-FileHash -LiteralPath $entry.FullName).Hash)" }
    }
    return (($rows | Sort-Object) -join '|')
}

function Invoke-Isolated([string] $exe, [string[]] $arguments) {
    $start = [Diagnostics.ProcessStartInfo]::new($exe)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $work
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $start.Environment['NTL_LANG'] = 'en'
    foreach ($a in $arguments) { $start.ArgumentList.Add($a) }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $out = $proc.StandardOutput.ReadToEndAsync()
        $err = $proc.StandardError.ReadToEndAsync()
        if (-not $proc.WaitForExit(45000)) {
            $proc.Kill($true)
            throw "Child timed out: $arguments"
        }
        Write-Host "PROCESS pid=$($proc.Id) exit=$($proc.ExitCode) $([IO.Path]::GetFileName($exe)) $arguments"
        return [pscustomobject]@{ Exit = $proc.ExitCode; Stdout = $out.Result; Stderr = $err.Result }
    }
    finally { $proc.Dispose() }
}

function Invoke-Tool([string] $label, [string[]] $arguments, [int] $expected, [switch] $ReadOnly) {
    if ($ReadOnly) { $before = Get-Snapshot $work }
    $result = Invoke-Isolated $dotnet (@($gui) + $arguments)
    try { $doc = ConvertFrom-Json -InputObject $result.Stdout -Depth 64 }
    catch { throw "$label invalid stdout JSON ($($result.Exit)): $($result.Stdout) $($result.Stderr)" }
    $codes = $doc.diagnostics.code -join ','
    Write-Host "JSON $label exitCode=$($doc.exitCode) changed=$($doc.changed) recovered=$($doc.recovered) codes=[$codes]"
    Confirm-Test ($null -ne $doc -and $result.Exit -eq $expected -and $doc.exitCode -eq $result.Exit -and
        $doc.diagnosticCount -eq @($doc.diagnostics).Count -and $result.Stderr.Length -eq 0) "$label/process-json" "$($result.Stdout) $($result.Stderr)"
    if ($ReadOnly) {
        Confirm-Test ($doc.readOnly -eq $true -and (Get-Snapshot $work) -ceq $before) "$label/read-only"
    }
    return $doc
}

function New-ModSource([string] $name, [string] $id, [string] $version, [string] $resource, [string] $dependency = '') {
    $source = Join-Path $work $name
    $payload = Join-Path $source $resource
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($payload))
    [IO.File]::WriteAllText($payload, "$name payload")
    $manifest = @{ manifestVersion = 2; version = $version; id = $id; name = $id; resources = @(@{ path = $resource }) }
    if ($dependency) { $manifest.dependencies = @(@{ id = $dependency; version = '>=1.0.0' }) }
    [IO.File]::WriteAllText((Join-Path $source 'ntlmod.json'), (ConvertTo-Json $manifest -Depth 10 -Compress))
}

function New-LegacyArchive([string] $file, [string] $json, [switch] $Dual) {
    $archive = [IO.Compression.ZipFile]::Open((Join-Path $work $file), [IO.Compression.ZipArchiveMode]::Create)
    try {
        $entries = @{ 'mod.json' = $json; 'res/item.txt' = 'legacy payload' }
        if ($Dual) { $entries['ntlmod.json'] = [IO.File]::ReadAllText((Join-Path $work 'one/ntlmod.json')) }
        foreach ($name in $entries.Keys) {
            $stream = $archive.CreateEntry($name).Open()
            try { $stream.Write([Text.Encoding]::UTF8.GetBytes($entries[$name])) }
            finally { $stream.Dispose() }
        }
    }
    finally { $archive.Dispose() }
}

function Confirm-Managed([string] $id, [string] $version, [string] $resource, [string] $value, [string] $label) {
    $receipt = Get-Content -Raw -LiteralPath (Join-Path $ws ".ntl/installer/receipts/$id.json") | ConvertFrom-Json
    $tree = Join-Path $ws "mods/$id"
    $ok = $receipt.modId -ceq $id -and $receipt.version -ceq $version -and $receipt.files.Count -eq 2
    foreach ($record in $receipt.files) {
        $file = Get-Item -LiteralPath (Join-Path $tree $record.path)
        $ok = $ok -and $file.Length -eq $record.length -and (Get-FileHash -LiteralPath $file.FullName).Hash -eq $record.sha256
    }
    Confirm-Test ($ok -and [IO.File]::ReadAllText((Join-Path $tree $resource)) -ceq $value -and
        (Get-ChildItem -LiteralPath $tree -Recurse -File).Count -eq 2 -and
        @(Get-ChildItem -Force -LiteralPath (Join-Path $ws '.ntl/installer/transactions')).Count -eq 0) "$label/receipt-and-files"
}

function Invoke-InterruptedUpdate {
    # This process is the only test injector. Production accepts no fault flags, variables or files.
    $driver = Join-Path $work 'interrupt.ps1'
    [IO.File]::WriteAllText($driver, @'
param($dll, $root, $package)
$ErrorActionPreference = 'Stop'
# pwsh itself carries a different JsonSchema.Net, so load the GUI's exact dependency set in isolation.
$context = [Runtime.Loader.AssemblyLoadContext]::new('cli-interruption', $true)
foreach ($name in 'Json.More.dll','JsonPointer.Net.dll','JsonSchema.Net.dll') {
    $null = $context.LoadFromAssemblyPath((Join-Path (Split-Path $dll -Parent) $name))
}
$assembly = $context.LoadFromAssemblyPath($dll)
$type = $assembly.GetType('Neutraled.Builder.NtlmodWorkspaceInstaller', $true)
$hook = $type.GetField('FaultInjectionHook', [Reflection.BindingFlags]'Static, NonPublic')
$hook.SetValue($null, [Action[string]]{ param($point)
    if ($point -eq 'receipt-published') { [Environment]::Exit(93) }
})
$result = $type::Update($root, 'cli.mod', $package)
throw "fault point not reached: $($result.Diagnostics.Message)"
'@)
    $builder = Join-Path (Split-Path $gui -Parent) 'ntl-builder.dll'
    $stop = Invoke-Isolated (Join-Path $PSHOME 'pwsh.exe') @('-NoProfile','-File',$driver,$builder,$ws,(Join-Path $work 'two.ntlmod'))
    Confirm-Test ($stop.Exit -eq 93) 'recover/child-interrupted-before-commit' $stop.Stderr
    if ($stop.Exit -ne 93) { throw "interruption seed failed: $($stop.Stderr)" }
    $journal = Get-ChildItem -LiteralPath (Join-Path $ws '.ntl/installer/transactions') -Filter journal.json -Recurse
    Confirm-Test ((Get-Content -Raw -LiteralPath $journal.FullName | ConvertFrom-Json).state -eq 'receipt-published' -and
        [IO.File]::ReadAllText((Join-Path $journal.DirectoryName 'old/assets/old.txt')) -ceq 'one payload' -and
        [IO.File]::ReadAllText((Join-Path $ws 'mods/cli.mod/assets/new.txt')) -ceq 'two payload') 'recover/durable-journal-and-backup'
}

try {
    [void][IO.Directory]::CreateDirectory($game)
    $null = Invoke-Tool 'create' @('--workspace-create','space one','--name','CLI 空间') 0
    Confirm-Test ((Get-Content -Raw -LiteralPath (Join-Path $ws 'workspace.json') | ConvertFrom-Json).displayName -ceq 'CLI 空间' -and
        -not (Test-Path -LiteralPath (Join-Path $ws '.ntl/installer'))) 'create/metadata-only'
    New-ModSource one cli.mod 1.0.0 assets/old.txt
    New-ModSource two cli.mod 2.0.0 assets/new.txt
    New-ModSource shared other.mod 1.0.0 assets/new.txt
    New-ModSource dependent dependent.mod 1.0.0 data/dep.txt missing.mod
    $manifest = Invoke-Tool 'manifest' @('--ntlmod-manifest','one/ntlmod.json') 0 -ReadOnly
    Confirm-Test ($manifest.manifest.id -eq 'cli.mod' -and $manifest.manifest.schemaValid) 'manifest/identity'
    foreach ($name in 'one','two','shared','dependent') {
        $before = Get-Snapshot (Join-Path $work $name)
        $pack = Invoke-Tool "pack-$name" @('--ntlmod-pack',$name,'--out',"$name.ntlmod") 0
        Confirm-Test ($pack.changed -and $pack.pack.verified -and $pack.pack.sha256 -eq
            (Get-FileHash -LiteralPath (Join-Path $work "$name.ntlmod")).Hash -and (Get-Snapshot (Join-Path $work $name)) -ceq $before) "pack-$name/source-preserved-and-output-hashed"
    }
    $check = Invoke-Tool check @('--ntlmod-check','one.ntlmod') 0 -ReadOnly
    Confirm-Test ($check.container.fileCount -eq 2 -and $check.integrity.verified -and $check.manifest.version -eq '1.0.0') 'check/reader-and-integrity'
    $integrity = Invoke-Tool integrity @('--ntlmod-integrity','one.ntlmod') 0 -ReadOnly
    Confirm-Test ($integrity.snapshot.files.Count -eq 2 -and ($integrity.snapshot.files | Where-Object path -eq 'assets/old.txt').sha256 -eq
        (Get-FileHash -LiteralPath (Join-Path $work 'one/assets/old.txt')).Hash) 'integrity/payload-hash'
    $extract = Invoke-Tool extract @('--ntlmod-extract','one.ntlmod','--out','unpacked') 0
    Confirm-Test ($extract.changed -and (Get-Snapshot (Join-Path $work 'unpacked')) -ceq (Get-Snapshot (Join-Path $work 'one'))) 'extract/exact-tree'
    $before = Get-Snapshot $work
    $null = Invoke-Tool 'extract-existing' @('--ntlmod-extract','one.ntlmod','--out','unpacked') 3
    $null = Invoke-Tool 'pack-existing' @('--ntlmod-pack','two','--out','one.ntlmod') 3
    $null = Invoke-Tool 'extract-managed-scope' @('--ntlmod-extract','one.ntlmod','--out','space one/mods/illegal') 3
    Confirm-Test ((Get-Snapshot $work) -ceq $before) 'archive/no-overwrite-or-workspace-injection'

    # Every negative invocation remains a separate process with no GUI, network, or game access.
    $cases = [ordered]@{
        'empty-root' = @('--workspace-install','','--workspace-package','one.ntlmod')
        'blank-root' = @('--workspace-install','   ','--workspace-package','one.ntlmod')
        'bad-mod' = @('--workspace-uninstall',$ws,'--mod-id','../invalid')
        'no-package' = @('--workspace-install',$ws)
        'no-id' = @('--workspace-update',$ws,'--workspace-package','two.ntlmod')
        'ambiguous-remove' = @('--workspace-uninstall',$ws)
        'duplicated-root' = @('--workspace-install',$ws,'--workspace-install',$ws,'--workspace-package','one.ntlmod')
        'duplicated-flag' = @('--workspace-installed',$ws,'--json','--json')
        'duplicated-file' = @('--workspace-install',$ws,'--workspace-package','one.ntlmod','--workspace-package','two.ntlmod')
        'duplicated-id' = @('--workspace-uninstall',$ws,'--mod-id','cli.mod','--mod-id','cli.mod')
        'mixed-commands' = @('--workspace-install',$ws,'--workspace-package','one.ntlmod','--workspace-recover',$ws)
        'mixed-deploy' = @('--install','--workspace-install',$ws,'--workspace-package','one.ntlmod','--game',$game)
        'mixed-uninstall' = @('--workspace-uninstall',$ws,'--mod-id','cli.mod','--uninstall','--game',$game)
        'mixed-gui' = @('--gui','--workspace-create','forbidden')
        'unknown' = @('--workspace-nonexistent',$ws)
        'force' = @('--workspace-install',$ws,'--workspace-package','one.ntlmod','--force')
        'ads' = @('--ntlmod-pack','one','--out','one.ntlmod:hidden')
    }
    $before = Get-Snapshot $work
    foreach ($case in $cases.GetEnumerator()) {
        $doc = Invoke-Tool "invalid/$($case.Key)" $case.Value 3
        Confirm-Test ($doc.diagnosticCount -gt 0 -and -not $doc.changed) "invalid/$($case.Key)/diagnosed"
    }
    Confirm-Test ((Get-Snapshot $work) -ceq $before) 'invalid/no-disk-mutations'

    $pre = Invoke-Tool preflight @('--workspace-install-check',$ws,'--workspace-package','one.ntlmod') 0 -ReadOnly
    $p = $pre.installation
    Confirm-Test ($p.allowed -and $p.canActivate -and $p.manifestValid -and $p.containerValid -and $p.integrityVerified -and
        $p.dependenciesSatisfied -and !$p.isManaged -and !$p.recoveryRequired -and $p.modId -ceq 'cli.mod' -and
        $p.candidateVersion -eq '1.0.0' -and !$p.currentVersion -and !(Test-Path -LiteralPath (Join-Path $ws '.ntl/installer'))) 'preflight/complete-no-lockfile'
    $dep = Invoke-Tool missing-dependency @('--workspace-install-check',$ws,'--workspace-package','dependent.ntlmod') 2 -ReadOnly
    Confirm-Test ($dep.installation.allowed -and !$dep.installation.canActivate -and !$dep.installation.dependenciesSatisfied -and
        $dep.diagnostics.code -contains 'CLI-ACTIVATION-BLOCKED') 'preflight/storage-distinct-from-activation'
    $install = Invoke-Tool install @('--workspace-install','space one','--workspace-package','one.ntlmod') 0
    Confirm-Test ($install.changed -and !$install.recovered -and $install.modId -eq 'cli.mod') 'install/committed'
    Confirm-Managed cli.mod 1.0.0 assets/old.txt 'one payload' install
    $installed = Invoke-Tool installed @('--workspace-installed',$ws,'--mod-id','cli.mod') 0 -ReadOnly
    Confirm-Test ($installed.installation.isManaged -and $installed.installation.managed[0].verified -and $installed.installation.canActivate) 'installed/verified'
    $null = Invoke-Tool 'duplicate-install' @('--workspace-install',$ws,'--workspace-package','one.ntlmod') 3
    $upgrade = Invoke-Tool 'preflight-update' @('--workspace-install-check',$ws,'--mod-id','cli.mod','--workspace-package','two.ntlmod') 0 -ReadOnly
    Confirm-Test ($upgrade.installation.currentVersion -eq '1.0.0' -and $upgrade.installation.candidateVersion -eq '2.0.0' -and
        $upgrade.installation.canActivate -and $upgrade.installation.isManaged) 'preflight-update/projected'
    $null = Invoke-Tool 'preflight-wrong-id' @('--workspace-install-check',$ws,'--mod-id','other.mod','--workspace-package','two.ntlmod') 3 -ReadOnly

    Invoke-InterruptedUpdate
    $pending = Invoke-Tool 'preflight-during-recovery' @('--workspace-install-check',$ws,'--workspace-package','two.ntlmod','--mod-id','cli.mod') 3 -ReadOnly
    Confirm-Test ($pending.installation.recoveryRequired -and !$pending.installation.allowed -and
        !$pending.installation.canActivate -and $pending.diagnostics.code -contains 'INST-RECOVERY-REQUIRED') 'preflight/pending-no-auto-recovery'
    $retry = Invoke-Tool recover @('--workspace-recover',$ws) 0
    Confirm-Test (!$retry.changed -and $retry.recovered) 'recover/explicit'
    Confirm-Managed cli.mod 1.0.0 assets/old.txt 'one payload' recover
    $fixed = Get-Snapshot $ws
    $retry = Invoke-Tool 'recover-again' @('--workspace-recover',$ws) 0
    Confirm-Test (!$retry.recovered -and !$retry.changed -and (Get-Snapshot $ws) -ceq $fixed) 'recover/idempotent'
    $update = Invoke-Tool update @('--workspace-update',$ws,'--mod-id','cli.mod','--workspace-package','two.ntlmod') 0
    Confirm-Test ($update.changed -and !$update.recovered -and $update.version -eq '2.0.0') 'update/committed'
    Confirm-Managed cli.mod 2.0.0 assets/new.txt 'two payload' update
    $null = Invoke-Tool 'preflight-downgrade' @('--workspace-install-check',$ws,'--workspace-package','one.ntlmod','--mod-id','cli.mod') 3 -ReadOnly
    $blocked = Invoke-Tool 'conflict' @('--workspace-install-check',$ws,'--workspace-package','shared.ntlmod') 2 -ReadOnly
    Confirm-Test ($blocked.installation.allowed -and !$blocked.installation.canActivate -and
        $blocked.installation.introduced.code -contains 'COEX-RESOURCE-CONFLICT' -and
        !$blocked.installation.introduced[0].priorityWinnerDirectory) 'conflict/no-winner'
    $null = Invoke-Tool 'update-recover' @('--workspace-recover',$ws) 0

    [IO.File]::WriteAllText((Join-Path $ws '.ntl/cache/resource-index.json'),'{bad cache')
    foreach ($command in 'open','validate','config','resources','dependencies','conflicts') {
        $expected = if ($command -eq 'config') { 2 } else { 0 }
        $doc = Invoke-Tool "query/$command" @("--workspace-$command",$ws) $expected -ReadOnly
        if ($command -eq 'resources') {
            Confirm-Test ($doc.resources.records.path -contains 'mods/cli.mod/assets/new.txt' -and
                $doc.resources.records.path -notcontains 'mods/cli.mod/assets/old.txt' -and !$doc.resources.cacheWritten) 'query/disk-not-cache'
        }
    }
    $file = Join-Path $ws 'mods/cli.mod/assets/new.txt'
    [IO.File]::WriteAllText($file,'NEW payload')
    $tampered = Invoke-Tool 'tampered' @('--workspace-installed',$ws,'--mod-id','cli.mod') 3 -ReadOnly
    Confirm-Test (!$tampered.installation.canActivate -and !$tampered.installation.managed[0].verified -and
        $tampered.diagnostics.code -contains 'INST-EXTERNAL-MODIFICATION') 'tampered/blocked'
    $before = Get-Snapshot $ws
    $null = Invoke-Tool 'tampered-refuse-remove' @('--workspace-uninstall',$ws,'--mod-id','cli.mod') 3
    Confirm-Test ((Get-Snapshot $ws) -ceq $before) 'tampered/user-content-preserved'
    [IO.File]::WriteAllText($file,'two payload')

    $legacyJson = '{"id":"old.mod","name":"Old","version":"1.2.0","author":"Author"}'
    New-LegacyArchive 'old.ntlmod' $legacyJson
    New-LegacyArchive 'dual.zip' $legacyJson -Dual
    New-LegacyArchive 'review.ntlmod' '{"id":"review.mod","name":"Review","version":"1.0.0","chapter":1}'
    $oldHash = (Get-FileHash -LiteralPath (Join-Path $work 'old.ntlmod')).Hash
    $old = Invoke-Tool 'legacy/check' @('--ntlmod-check','old.ntlmod') 2 -ReadOnly
    Confirm-Test ($old.container.manifestIsLegacy -and $old.integrity.verified) 'legacy/reader'
    $null = Invoke-Tool 'legacy/not-ready' @('--workspace-install-check',$ws,'--workspace-package','old.ntlmod') 3 -ReadOnly
    $plan = Invoke-Tool 'legacy/plan' @('--ntlmod-migrate','old.ntlmod') 2 -ReadOnly
    Confirm-Test ($plan.migration.isAppliable -and $plan.migration.sourceContainerUnchanged -and
        $plan.migration.resourcePaths -contains 'res/item.txt') 'legacy/plan-verified'
    $null = Invoke-Tool 'legacy/candidate' @('--ntlmod-migrate','old.ntlmod','--out','candidate.json') 2
    $candidate = Invoke-Tool 'legacy/manifest' @('--ntlmod-manifest','candidate.json') 0 -ReadOnly
    Confirm-Test ($candidate.manifest.ok -and $candidate.manifest.id -eq 'old.mod' -and
        $candidate.manifest.manifestVersion -eq 2) 'legacy/valid-v2-candidate'
    $before = Get-Snapshot $work
    $null = Invoke-Tool 'legacy/no-replace-candidate' @('--ntlmod-migrate','old.ntlmod','--out','candidate.json') 3
    $null = Invoke-Tool 'legacy/no-replace-source' @('--ntlmod-convert','old.ntlmod','--out','old.ntlmod') 3
    $review = Invoke-Tool 'legacy/review' @('--ntlmod-convert','review.ntlmod','--out','unsafe.ntlmod') 3
    Confirm-Test ($review.migration.unmappedFields -contains 'chapter' -and $review.diagnostics.code -contains 'MIG-REVIEW-REQUIRED' -and
        (Get-Snapshot $work) -ceq $before) 'legacy/refused-lossy-conversion'
    $converted = Invoke-Tool 'legacy/convert' @('--ntlmod-convert','old.ntlmod','--out','converted.ntlmod') 2
    Confirm-Test ($converted.changed -and $converted.conversion.cleanupComplete -and
        $converted.conversion.sha256 -eq (Get-FileHash -LiteralPath (Join-Path $work 'converted.ntlmod')).Hash -and
        @(Get-ChildItem -LiteralPath $work -Filter '.ntl-convert-*' -Force).Count -eq 0) 'legacy/converted-and-cleaned'
    $convertedCheck = Invoke-Tool 'legacy/converted-check' @('--ntlmod-check','converted.ntlmod') 0 -ReadOnly
    Confirm-Test (!$convertedCheck.container.manifestIsLegacy -and $convertedCheck.manifest.id -eq 'old.mod' -and
        $convertedCheck.integrity.verified) 'legacy/checked-new-package'
    $null = Invoke-Tool 'legacy/install' @('--workspace-install',$ws,'--workspace-package','converted.ntlmod') 0
    Confirm-Managed old.mod 1.2.0 res/item.txt 'legacy payload' 'legacy/install'
    Confirm-Test ((Get-FileHash -LiteralPath (Join-Path $ws 'mods/old.mod/ntlmod.json')).Hash -eq
        (Get-FileHash -LiteralPath (Join-Path $work 'candidate.json')).Hash -and
        (Get-FileHash -LiteralPath (Join-Path $work 'old.ntlmod')).Hash -eq $oldHash) 'legacy/manifest-byte-equality-source-unchanged'
    $all = Invoke-Tool 'coexist' @('--workspace-installed',$ws) 0 -ReadOnly
    Confirm-Test ($all.installation.canActivate -and $all.installation.loadOrder.Count -eq 2 -and
        $all.installation.managed.Count -eq 2) 'coexist/eligible'
    $other = Get-Snapshot (Join-Path $ws 'mods/old.mod')
    $removed = Invoke-Tool uninstall @('--workspace-uninstall',$ws,'--mod-id','cli.mod') 0
    Confirm-Test ($removed.changed -and !(Test-Path -LiteralPath (Join-Path $ws 'mods/cli.mod')) -and
        !(Test-Path -LiteralPath (Join-Path $ws '.ntl/installer/receipts/cli.mod.json')) -and
        (Get-Snapshot (Join-Path $ws 'mods/old.mod')) -ceq $other) 'uninstall/other-mod-unchanged'
    $resources = Invoke-Tool 'post-uninstall' @('--workspace-resources',$ws) 0 -ReadOnly
    Confirm-Test ($resources.resources.records.path -contains 'mods/old.mod/res/item.txt' -and
        $resources.resources.records.path -notcontains 'mods/cli.mod/assets/new.txt') 'uninstall/not-in-index'
    $null = Invoke-Tool 'legacy/uninstall' @('--workspace-uninstall',$ws,'--mod-id','old.mod') 0
    $valid = Invoke-Tool 'final' @('--workspace-validate',$ws) 0 -ReadOnly
    Confirm-Test ($valid.workspace.structureValid -and $valid.workspace.mods.Count -eq 0 -and
        @(Get-ChildItem -Force -LiteralPath (Join-Path $ws '.ntl/installer/receipts')).Count -eq 0 -and
        @(Get-ChildItem -Force -LiteralPath (Join-Path $ws '.ntl/installer/transactions')).Count -eq 0) 'final/no-residue'

    # The pre-existing deployment CLI always receives an explicit synthetic root.
    $before = Get-Snapshot $game
    foreach ($inputName in 'one.ntlmod','old.ntlmod','dual.zip','unpacked') {
        $result = Invoke-Isolated $dotnet @($gui,'--game',$game,'--route-probe',$inputName,'--json')
        $route = $result.Stdout | ConvertFrom-Json
        $kind = if ($inputName -eq 'old.ntlmod') { 'ntlmod' } else { 'ntlmod-v2' }
        $importer = if ($inputName -eq 'old.ntlmod') { 'modding' } else { 'workspace' }
        Confirm-Test ($result.Exit -eq 0 -and $route.kind -ceq $kind -and $route.importer -ceq $importer) "route/$inputName" $result.Stdout
    }
    $forced = Invoke-Isolated $dotnet @($gui,'--game',$game,'--route-probe','dual.zip','--as','xdelta','--json')
    $route = $forced.Stdout | ConvertFrom-Json
    Confirm-Test ($forced.Exit -eq 0 -and $route.kind -ceq 'ntlmod-v2' -and !$route.forced) 'route/forced-no-downgrade'
    foreach ($verb in '--mod-install','--import-mod') {
        $result = Invoke-Isolated $dotnet @($gui,'--game',$game,$verb,'dual.zip')
        Confirm-Test ($result.Exit -eq 3 -and $result.Stderr.Contains('--workspace-install')) "route/$verb-refused" $result.Stderr
    }
    Confirm-Test ((Get-Snapshot $game) -ceq $before) 'route/no-game-writes'
    $mockMods = Join-Path $game 'Neutraled/mods'
    foreach ($entry in 'old','dual') {
        $dir = [IO.Directory]::CreateDirectory((Join-Path $mockMods $entry)).FullName
        [IO.File]::WriteAllText((Join-Path $dir 'mod.json'), $legacyJson)
    }
    [IO.File]::Copy((Join-Path $work 'one/ntlmod.json'), (Join-Path $mockMods 'dual/ntlmod.json'))
    $listing = Invoke-Isolated $dotnet @($gui,'--game',$game,'--mod-list','--json')
    $list = $listing.Stdout | ConvertFrom-Json
    Confirm-Test ($listing.Exit -eq 0 -and $list.mods.Count -eq 1 -and $list.mods[0].id -ceq 'old.mod' -and
        $list.mods[0].dir -eq (Join-Path $mockMods 'old')) 'route/legacy-only-scan' $listing.Stdout
    $audit = Invoke-Isolated $dotnet @($gui,'--game',$game,'--help','--audit','--json')
    $catalog = $audit.Stdout | ConvertFrom-Json
    Confirm-Test ($audit.Exit -eq 0 -and $catalog.ok -and $catalog.totalKnown -eq $catalog.totalCatalog) 'help/audit' $audit.Stdout
    $help = Invoke-Isolated $dotnet @($gui,'--help','--workspace-update')
    Confirm-Test ($help.Exit -eq 0 -and $help.Stdout.Contains('--workspace-package') -and
        $help.Stdout.Contains('--mod-id')) 'help/workspace-update' $help.Stdout
}
catch {
    Confirm-Test $false 'unexpected-exception' "$_ $($_.ScriptStackTrace)"
}
finally {
    if ([IO.Path]::GetDirectoryName($work) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
        ![IO.Path]::GetFileName($work).StartsWith('ntl-production-cli-')) { throw 'Unexpected fixture root' }
    [IO.Directory]::Delete($work, $true)
}
$state = if ($script:failures -eq 0) { 'OK' } else { 'FAIL' }
Write-Host "RESULT: $state checks=$script:checks failures=$script:failures skips=0"
if ($script:failures) { exit 1 }
exit 0
