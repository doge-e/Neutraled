<#
NTLMOD container reader-boundary prototype and tests (P3-R1 Task136).

Contract: docs/contracts/NTLMOD_CONTAINER.md (Proposed - Not Approved - Not Frozen).
This script is a minimal executable prototype of the container reading rules. It reads
the ZIP central directory only, then streams every entry to count decompressed bytes.
It NEVER extracts to disk: manifest bytes are read into memory, payload bytes are counted
and discarded. It does not depend on the builder assembly and does not use the network.

Covered: root-manifest discovery and priority, v1 mod.json compatibility, entry path
grammar (traversal, absolute, drive, UNC, backslash, empty/control names), duplicate and
case-collision paths, entry-count/single-file/total/ratio limits, manifest duplication and
version rejection, CRC corruption, truncation and EOCD forgery.

Known limits: symlink/reparse entries, TOCTOU and signature verification are out of scope
(Task140/Task142); ExternalAttributes carries Unix mode but the prototype does not map it.

Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\ntlmod-container-test.ps1 [-Keep] [-Only <case>]
Exit codes: 0 all cases matched expectations; 1 a case failed; 2 environment not satisfied.
#>
[CmdletBinding()]
param([switch]$Keep, [string]$Only)
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

# --- environment and fixtures root ----------------------------------------
try {
    Add-Type -AssemblyName System.IO.Compression.FileSystem -ErrorAction Stop
    Add-Type -AssemblyName System.IO.Compression -ErrorAction Stop
} catch {
    Write-Host ('ENV: System.IO.Compression assemblies unavailable: ' + $_.Exception.Message)
    exit 2
}
if ($null -eq ('System.IO.Compression.ZipFile' -as [type])) { Write-Host 'ENV: ZipFile type unavailable'; exit 2 }
$root = Join-Path $env:TEMP ('ntl-nlmod-container-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force -Path $root | Out-Null
$script:DefaultLimits = @{
    MaxEntries = 4096; MaxEntryUncompressedBytes = 64MB; MaxTotalUncompressedBytes = 512MB
    MaxCompressionRatio = 100.0; RatioMinBytes = 64KB; MaxManifestBytes = 1MB
    MaxEntryPathLength = 240; MaxPathSegments = 32
}

# --- helpers ---------------------------------------------------------------
function U([string]$Text) { return [System.Text.Encoding]::UTF8.GetBytes($Text) }
function J($Object) { return (U (ConvertTo-Json -InputObject $Object -Compress)) }
function E([string]$Name, $Data) { return @{ Name = $Name; Data = $Data } }

function New-ZipFixture([string]$Path, $Entries) {
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create)
    $zip = New-Object System.IO.Compression.ZipArchive($fs, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($item in $Entries) {
            $level = [System.IO.Compression.CompressionLevel]::Optimal
            if ($item.ContainsKey('Compression')) { $level = $item.Compression }
            $entry = $zip.CreateEntry([string]$item.Name, $level)
            $data = [byte[]]$item.Data
            if ($data.Length -gt 0) { $s = $entry.Open(); try { $s.Write($data, 0, $data.Length) } finally { $s.Dispose() } }
        }
    } finally { $zip.Dispose(); $fs.Dispose() }
}

$script:CrcTable = New-Object 'uint32[]' 256
for ($n = 0; $n -lt 256; $n++) {
    $c = [uint32]$n
    for ($k = 0; $k -lt 8; $k++) {
        if (($c -band 1) -ne 0) { $c = [uint32](3988292384 -bxor ($c -shr 1)) } else { $c = [uint32]($c -shr 1) }
    }
    $script:CrcTable[$n] = $c
}
function Get-Crc32([byte[]]$Bytes) {
    $crc = [uint32]4294967295
    foreach ($b in $Bytes) { $crc = [uint32]($script:CrcTable[[int](($crc -bxor $b) -band 255)] -bxor ($crc -shr 8)) }
    return [uint32]($crc -bxor [uint32]4294967295)
}

# Writes a stored-method ZIP with raw name bytes, so empty/NUL/control names can exist.
function Write-RawZip([string]$Path, $Items) {
    $enc = New-Object System.Text.UTF8Encoding($false)
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $records = New-Object System.Collections.ArrayList
    try {
        foreach ($item in $Items) {
            $nameBytes = [byte[]]$item.NameBytes
            $data = [byte[]]$item.Data
            $crc = Get-Crc32 $data
            $offset = [uint32]$bw.BaseStream.Position
            $bw.Write([uint32]0x04034b50); $bw.Write([uint16]20); $bw.Write([uint16]0x800)
            $bw.Write([uint16]0); $bw.Write([uint16]0); $bw.Write([uint16]0x21)
            $bw.Write([uint32]$crc); $bw.Write([uint32]$data.Length); $bw.Write([uint32]$data.Length)
            $bw.Write([uint16]$nameBytes.Length); $bw.Write([uint16]0)
            $bw.Write($nameBytes); $bw.Write($data)
            [void]$records.Add([pscustomobject]@{ Name = $nameBytes; Crc = $crc; Len = [uint32]$data.Length; Offset = $offset })
        }
        $cdStart = [uint32]$bw.BaseStream.Position
        foreach ($record in $records) {
            $bw.Write([uint32]0x02014b50); $bw.Write([uint16]20); $bw.Write([uint16]20)
            $bw.Write([uint16]0x800); $bw.Write([uint16]0); $bw.Write([uint16]0); $bw.Write([uint16]0x21)
            $bw.Write([uint32]$record.Crc); $bw.Write([uint32]$record.Len); $bw.Write([uint32]$record.Len)
            $bw.Write([uint16]$record.Name.Length); $bw.Write([uint16]0); $bw.Write([uint16]0)
            $bw.Write([uint16]0); $bw.Write([uint16]0); $bw.Write([uint32]0); $bw.Write([uint32]$record.Offset)
            $bw.Write($record.Name)
        }
        $cdSize = [uint32]($bw.BaseStream.Position - $cdStart)
        $bw.Write([uint32]0x06054b50); $bw.Write([uint16]0); $bw.Write([uint16]0)
        $bw.Write([uint16]$records.Count); $bw.Write([uint16]$records.Count)
        $bw.Write([uint32]$cdSize); $bw.Write([uint32]$cdStart); $bw.Write([uint16]0)
    } finally { $bw.Dispose(); $fs.Dispose() }
}

function Get-EocdInfo([string]$Path) {
    $info = [pscustomobject]@{ Found = $false; TotalEntries = 0; CdOffset = 0; CdSize = 0 }
    $length = (New-Object System.IO.FileInfo($Path)).Length
    if ($length -lt 22) { return $info }
    $tailLength = [int][Math]::Min($length, 65557)
    $tail = New-Object byte[] $tailLength
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        [void]$fs.Seek($length - $tailLength, [System.IO.SeekOrigin]::Begin)
        $read = 0
        while ($read -lt $tailLength) { $n = $fs.Read($tail, $read, $tailLength - $read); if ($n -le 0) { break }; $read += $n }
    } finally { $fs.Dispose() }
    for ($i = $tailLength - 22; $i -ge 0; $i--) {
        if ($tail[$i] -eq 0x50 -and $tail[$i + 1] -eq 0x4B -and $tail[$i + 2] -eq 5 -and $tail[$i + 3] -eq 6) {
            $commentLength = [BitConverter]::ToUInt16($tail, $i + 20)
            if (($i + 22 + $commentLength) -eq $tailLength) {
                $info.Found = $true
                $info.TotalEntries = [BitConverter]::ToUInt16($tail, $i + 10)
                $info.CdSize = [BitConverter]::ToUInt32($tail, $i + 12)
                $info.CdOffset = [BitConverter]::ToUInt32($tail, $i + 16)
                return $info
            }
        }
    }
    return $info
}

function New-Finding([string]$Code, [string]$Severity, [string]$Entry, [string]$Message) {
    return [pscustomobject]@{ Code = $Code; Severity = $Severity; Entry = $Entry; Message = $Message }
}
function Add-Finding($List, [string]$Code, [string]$Severity, [string]$Entry, [string]$Message) {
    foreach ($existing in $List) { if ($existing.Code -eq $Code) { return } }
    [void]$List.Add((New-Finding $Code $Severity $Entry $Message))
}
function Read-EntryBytes($Entry, [int]$MaxBytes) {
    $ms = New-Object System.IO.MemoryStream
    $stream = $Entry.Open()
    try {
        $buffer = New-Object byte[] 8192
        while ($true) {
            $n = $stream.Read($buffer, 0, $buffer.Length)
            if ($n -le 0) { break }
            $ms.Write($buffer, 0, $n)
            if ($ms.Length -gt $MaxBytes) { break }
        }
    } finally { $stream.Dispose() }
    return $ms.ToArray()
}

# --- prototype API ---------------------------------------------------------
# Returns findings (Code/Severity/Entry/Message). Read-only: central directory plus
# streamed byte counts; nothing is extracted to disk.
function Test-NtlmodArchive {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)][string]$Path, [hashtable]$Limits)
    $lim = @{}
    foreach ($key in $script:DefaultLimits.Keys) { $lim[$key] = $script:DefaultLimits[$key] }
    if ($Limits) { foreach ($key in $Limits.Keys) { $lim[$key] = $Limits[$key] } }
    $findings = New-Object System.Collections.ArrayList
    $result = [pscustomobject]@{ Path = $Path; Readable = $false; EntryCount = 0; ManifestKind = 'none'; TotalUncompressed = [long]0; Findings = @() }
    $zip = $null
    try { $zip = [System.IO.Compression.ZipFile]::OpenRead($Path) }
    catch {
        Add-Finding $findings 'CONTAINER-UNREADABLE' 'fatal' '' ('cannot open container: ' + $_.Exception.Message)
        $result.Findings = $findings.ToArray()
        return $result
    }
    $result.Readable = $true
    try {
        $result.EntryCount = $zip.Entries.Count
        $eocd = Get-EocdInfo $Path
        if ($eocd.Found -and ($eocd.TotalEntries -ne $zip.Entries.Count)) {
            Add-Finding $findings 'CONT-CENTRAL-MISMATCH' 'fatal' '' ('EOCD declares ' + $eocd.TotalEntries + ' entries, parser produced ' + $zip.Entries.Count)
        }
        if ($zip.Entries.Count -eq 0) { Add-Finding $findings 'CONT-NO-ENTRIES' 'fatal' '' 'container has no readable entries' }
        if ($zip.Entries.Count -gt [int]$lim.MaxEntries) { Add-Finding $findings 'CONT-ENTRY-COUNT' 'fatal' '' ('entry count ' + $zip.Entries.Count + ' exceeds ' + $lim.MaxEntries) }
        $exact = [System.Collections.Hashtable]::new([System.StringComparer]::Ordinal)
        $folded = [System.Collections.Hashtable]::new([System.StringComparer]::OrdinalIgnoreCase)
        $manifestCandidates = New-Object System.Collections.ArrayList
        $legacyCandidates = New-Object System.Collections.ArrayList
        $nestedManifest = $false
        $totalDeclared = [long]0
        $totalActual = [long]0
        foreach ($entry in $zip.Entries) {
            $name = [string]$entry.FullName
            $entryFatal = $false
            if ($name.Length -eq 0) { Add-Finding $findings 'CONT-NAME-EMPTY' 'fatal' '' 'entry name is empty'; $entryFatal = $true }
            else {
                foreach ($ch in $name.ToCharArray()) {
                    $code = [int]$ch
                    if (($code -lt 0x20) -or ($code -eq 0x7f)) { Add-Finding $findings 'CONT-NAME-CONTROL' 'fatal' $name 'entry name contains a control character'; $entryFatal = $true; break }
                }
            }
            if ($name.IndexOf([char]92) -ge 0) { Add-Finding $findings 'CONT-NAME-BACKSLASH' 'fatal' $name 'entry name uses a backslash separator'; $entryFatal = $true }
            if ($name.StartsWith('//')) { Add-Finding $findings 'CONT-NAME-UNC' 'fatal' $name 'entry name is a UNC path'; $entryFatal = $true }
            elseif ($name.StartsWith('/')) { Add-Finding $findings 'CONT-NAME-ABSOLUTE' 'fatal' $name 'entry name is absolute'; $entryFatal = $true }
            if ($name -match '^[A-Za-z]:') { Add-Finding $findings 'CONT-NAME-DRIVE' 'fatal' $name 'entry name starts with a drive letter'; $entryFatal = $true }
            if ($name.Contains('..')) { Add-Finding $findings 'CONT-NAME-TRAVERSAL' 'fatal' $name 'entry name contains a dot-dot sequence'; $entryFatal = $true }
            if ($name -match '[<>:"|?*]') { Add-Finding $findings 'CONT-NAME-RESERVED' 'fatal' $name 'entry name contains a Windows reserved character'; $entryFatal = $true }
            if ($name.Length -gt [int]$lim.MaxEntryPathLength) { Add-Finding $findings 'CONT-NAME-TOO-LONG' 'fatal' $name 'entry path exceeds the length limit'; $entryFatal = $true }
            $proof = $name
            if ($proof.EndsWith('/')) { $proof = $proof.Substring(0, $proof.Length - 1) }
            if ($proof.Length -gt 0) {
                $segments = $proof.Split('/')
                foreach ($segment in $segments) {
                    if ($segment.Length -eq 0) { Add-Finding $findings 'CONT-NAME-EMPTY-SEGMENT' 'fatal' $name 'entry path contains an empty segment'; $entryFatal = $true }
                    elseif ($segment -eq '.') { Add-Finding $findings 'CONT-NAME-DOT-SEGMENT' 'fatal' $name 'entry path contains a dot segment'; $entryFatal = $true }
                }
                if ($segments.Length -gt [int]$lim.MaxPathSegments) { Add-Finding $findings 'CONT-NAME-TOO-DEEP' 'fatal' $name 'entry path has too many segments'; $entryFatal = $true }
            }
            if ($name.EndsWith('/') -and ($entry.Length -ne 0)) { Add-Finding $findings 'CONT-DIR-NONEMPTY' 'fatal' $name 'directory entry carries content'; $entryFatal = $true }
            if ($exact.ContainsKey($name)) { Add-Finding $findings 'CONT-DUP-PATH' 'fatal' $name 'duplicate entry path'; $entryFatal = $true }
            else {
                $exact[$name] = $true
                $foldedKey = $name.ToLowerInvariant()
                if ($folded.ContainsKey($foldedKey)) {
                    if ($folded[$foldedKey] -cne $name) { Add-Finding $findings 'CONT-CASE-COLLISION' 'fatal' $name 'entry path collides by case'; $entryFatal = $true }
                } else { $folded[$foldedKey] = $name }
            }
            $totalDeclared += [long]$entry.Length
            if ([long]$entry.Length -gt [long]$lim.MaxEntryUncompressedBytes) { Add-Finding $findings 'CONT-ENTRY-SIZE' 'fatal' $name 'declared uncompressed size exceeds the per-entry limit'; $entryFatal = $true }
            if ($totalDeclared -gt [long]$lim.MaxTotalUncompressedBytes) { Add-Finding $findings 'CONT-TOTAL-SIZE' 'fatal' $name 'declared total uncompressed size exceeds the limit'; $entryFatal = $true }
            if ([long]$entry.Length -ge [long]$lim.RatioMinBytes) {
                if ([long]$entry.CompressedLength -le 0) { $ratio = [double]::PositiveInfinity }
                else { $ratio = [double]$entry.Length / [double]$entry.CompressedLength }
                if ($ratio -gt [double]$lim.MaxCompressionRatio) { Add-Finding $findings 'CONT-RATIO' 'fatal' $name ('compression ratio ' + [Math]::Round($ratio, 1) + ' exceeds the limit'); $entryFatal = $true }
            }
            if ($name -ieq 'ntlmod.json') { [void]$manifestCandidates.Add($entry) }
            if ($name -ieq 'mod.json') { [void]$legacyCandidates.Add($entry) }
            if (($name -ine 'ntlmod.json') -and ($name -imatch '(^|/)ntlmod\.json$')) { $nestedManifest = $true }
            if ((-not $entryFatal) -and ([long]$entry.Length -gt 0)) {
                $stream = $null
                try {
                    $stream = $entry.Open()
                    $buffer = New-Object byte[] 65536
                    $actual = [long]0
                    while ($true) {
                        $n = $stream.Read($buffer, 0, $buffer.Length)
                        if ($n -le 0) { break }
                        $actual += $n
                        if ($actual -gt [long]$lim.MaxEntryUncompressedBytes) { Add-Finding $findings 'CONT-ENTRY-SIZE' 'fatal' $name 'streamed bytes exceed the per-entry limit'; $entryFatal = $true; break }
                        if ($actual -gt [long]$entry.Length) { break }
                    }
                    if ($actual -ne [long]$entry.Length) { Add-Finding $findings 'CONT-SIZE-MISMATCH' 'fatal' $name ('declared ' + $entry.Length + ' bytes, streamed ' + $actual); $entryFatal = $true }
                    $totalActual += $actual
                } catch { Add-Finding $findings 'CONT-ENTRY-READ' 'fatal' $name ('entry read failed: ' + $_.Exception.Message); $entryFatal = $true }
                finally { if ($stream) { $stream.Dispose() } }
            }
        }
        $result.TotalUncompressed = $totalActual
        if ($manifestCandidates.Count -gt 1) {
            Add-Finding $findings 'CONT-MANIFEST-DUPLICATE' 'fatal' '' ('container has ' + $manifestCandidates.Count + ' root ntlmod.json entries')
        } elseif ($manifestCandidates.Count -eq 1) {
            $result.ManifestKind = 'v2'
            $manifestEntry = $manifestCandidates[0]
            if ($legacyCandidates.Count -gt 0) { Add-Finding $findings 'CONT-MANIFEST-PRIORITY' 'warning' '' 'ntlmod.json wins; mod.json is ignored' }
            if ($manifestEntry.FullName -cne 'ntlmod.json') { Add-Finding $findings 'CONT-MANIFEST-CASE' 'warning' $manifestEntry.FullName 'manifest name is not lower case' }
            $bytes = $null
            if ([long]$manifestEntry.Length -gt [long]$lim.MaxManifestBytes) { Add-Finding $findings 'CONT-MANIFEST-SIZE' 'fatal' 'ntlmod.json' 'manifest exceeds the size limit' }
            else {
                try { $bytes = Read-EntryBytes $manifestEntry ([int]$lim.MaxManifestBytes + 1) }
                catch { Add-Finding $findings 'CONT-ENTRY-READ' 'fatal' 'ntlmod.json' ('manifest read failed: ' + $_.Exception.Message) }
            }
            if ($null -ne $bytes) {
                if ($bytes.Length -gt [int]$lim.MaxManifestBytes) { Add-Finding $findings 'CONT-MANIFEST-SIZE' 'fatal' 'ntlmod.json' 'manifest exceeds the size limit' }
                else {
                    $object = $null
                    try { $object = ConvertFrom-Json -InputObject ([System.Text.Encoding]::UTF8.GetString($bytes)) }
                    catch { Add-Finding $findings 'CONT-MANIFEST-JSON' 'fatal' 'ntlmod.json' 'manifest is not valid JSON' }
                    if ($null -ne $object) {
                        $cv = $object.PSObject.Properties['containerVersion']
                        if ($null -eq $cv) { Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' 'containerVersion is missing' }
                        else {
                            $value = 0
                            if (-not [int]::TryParse([string]$cv.Value, [ref]$value)) { Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' 'containerVersion is not an integer' }
                            elseif ($value -ne 1) { Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' ('unsupported containerVersion ' + $value) }
                        }
                        $mv = $object.PSObject.Properties['manifestVersion']
                        if ($null -ne $mv) {
                            $match = [regex]::Match([string]$mv.Value, '^([0-9]+)\.([0-9]+)\.([0-9]+)$')
                            if (-not $match.Success) { Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' 'manifestVersion is not MAJOR.MINOR.PATCH' }
                            elseif ([int]$match.Groups[1].Value -ne 1) { Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' ('unsupported manifestVersion major ' + $match.Groups[1].Value) }
                            elseif ([int]$match.Groups[2].Value -gt 0) { Add-Finding $findings 'CONT-MANIFEST-MINOR' 'warning' 'ntlmod.json' 'manifest minor version is newer than this reader' }
                        }
                    }
                }
            }
        } elseif ($legacyCandidates.Count -gt 0) {
            $result.ManifestKind = 'v1'
            Add-Finding $findings 'CONT-LEGACY-MODJSON' 'warning' 'mod.json' 'legacy v1 manifest; accepted in compatibility mode'
        } elseif ($nestedManifest) {
            Add-Finding $findings 'CONT-MANIFEST-NOT-ROOT' 'fatal' '' 'ntlmod.json exists only below the archive root'
        } else {
            Add-Finding $findings 'CONT-MANIFEST-MISSING' 'fatal' '' 'no root ntlmod.json or mod.json'
        }
    } finally { $zip.Dispose() }
    $result.Findings = $findings.ToArray()
    return $result
}

# --- cases -----------------------------------------------------------------
function Merge-Limits($Override) {
    $merged = @{}
    foreach ($key in $script:DefaultLimits.Keys) { $merged[$key] = $script:DefaultLimits[$key] }
    if ($Override) { foreach ($key in $Override.Keys) { $merged[$key] = $Override[$key] } }
    return $merged
}
function C([string]$Name, [string]$Expect, [string[]]$Must, $Entries, [string[]]$Any, [hashtable]$Limits) {
    $case = @{ Name = $Name; Expect = $Expect; Entries = $Entries }
    if ($Must) { $case.MustContain = $Must }
    if ($Any) { $case.MustContainAny = $Any }
    if ($Limits) { $case.Limits = $Limits }
    return $case
}
function New-CaseFixture([string]$Root, [string]$Name, $Entries) {
    $path = Join-Path $Root ($Name + '.ntlmod')
    New-ZipFixture -Path $path -Entries $Entries
    return $path
}

$M2 = J @{ containerVersion = 1; manifestVersion = '1.0.0' }
$BigZeros = New-Object byte[] 1048576
$cases = @(
    C 'legal-v2' 'accept' $null @(E 'ntlmod.json' $M2; E 'assets/hello.txt' (U 'hello world'))
    C 'legacy-v1' 'accept' 'CONT-LEGACY-MODJSON' @(E 'mod.json' (J @{ id = 'demo'; name = 'Demo'; chapter = 'demo' }); E 'assets/hello.txt' (U 'hello'))
    C 'duplicate-path' 'reject' 'CONT-DUP-PATH' @(E 'ntlmod.json' $M2; E 'dup.txt' (U 'first'); E 'dup.txt' (U 'second'))
    C 'case-collision' 'reject' 'CONT-CASE-COLLISION' @(E 'ntlmod.json' $M2; E 'A.txt' (U 'upper'); E 'a.txt' (U 'lower'))
    C 'traversal' 'reject' 'CONT-NAME-TRAVERSAL' @(E 'ntlmod.json' $M2; E '../evil.txt' (U 'x'); E 'a/../../evil.txt' (U 'y'))
    C 'absolute-path' 'reject' 'CONT-NAME-ABSOLUTE' @(E 'ntlmod.json' $M2; E '/etc/evil.txt' (U 'x'))
    C 'drive-path' 'reject' 'CONT-NAME-DRIVE' @(E 'ntlmod.json' $M2; E 'C:/evil.txt' (U 'x'))
    C 'unc-path' 'reject' 'CONT-NAME-UNC' @(E 'ntlmod.json' $M2; E '//server/share/evil.txt' (U 'x'))
    C 'backslash-path' 'reject' 'CONT-NAME-BACKSLASH' @(E 'ntlmod.json' $M2; E '..\evil.txt' (U 'x'))
    C 'manifest-duplicate' 'reject' 'CONT-MANIFEST-DUPLICATE' @(E 'ntlmod.json' $M2; E 'ntlmod.json' $M2)
    C 'manifest-missing' 'reject' 'CONT-MANIFEST-MISSING' @(E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ containerVersion = 2; manifestVersion = '2.0.0' }); E 'assets/hello.txt' (U 'hello'))
    C 'single-size-limit' 'reject' 'CONT-ENTRY-SIZE' @(E 'ntlmod.json' $M2; E 'big.bin' (New-Object byte[] 2048)) -Limits @{ MaxEntryUncompressedBytes = 1024 }
    C 'total-size-limit' 'reject' 'CONT-TOTAL-SIZE' @(E 'ntlmod.json' $M2; E 'a.bin' (New-Object byte[] 1024); E 'b.bin' (New-Object byte[] 1024); E 'c.bin' (New-Object byte[] 1024)) -Limits @{ MaxTotalUncompressedBytes = 2048 }
    C 'ratio-limit' 'reject' 'CONT-RATIO' @(E 'ntlmod.json' $M2; E 'zeros.bin' $BigZeros) -Limits @{ MaxCompressionRatio = 50.0 }
    @{ Name = 'empty-name'; Expect = 'reject'; MustContain = @('CONT-NAME-EMPTY'); Build = {
        param($Root)
        $p = Join-Path $Root 'empty-name.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (New-Object byte[] 0); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'nul-name'; Expect = 'reject'; MustContainAny = @('CONT-CENTRAL-MISMATCH', 'CONT-NO-ENTRIES'); Build = {
        param($Root)
        $p = Join-Path $Root 'nul-name.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = [byte[]](0x61, 0x00, 0x62); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'control-name'; Expect = 'reject'; MustContainAny = @('CONT-NAME-CONTROL', 'CONT-CENTRAL-MISMATCH', 'CONT-NO-ENTRIES'); Build = {
        param($Root)
        $p = Join-Path $Root 'control-name.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = [byte[]](0x61, 0x01, 0x62); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'entry-count-limit'; Expect = 'reject'; MustContain = @('CONT-ENTRY-COUNT'); Limits = @{ MaxEntries = 4 }; Build = {
        param($Root)
        $entries = New-Object System.Collections.ArrayList
        [void]$entries.Add((E 'ntlmod.json' $M2))
        for ($i = 0; $i -lt 4; $i++) { [void]$entries.Add((E ('f' + $i + '.txt') (U 'x'))) }
        $p = Join-Path $Root 'entry-count-limit.ntlmod'
        New-ZipFixture -Path $p -Entries $entries.ToArray()
        return $p
    } }
    @{ Name = 'crc-corruption'; Expect = 'reject'; MustContain = @('CONT-ENTRY-READ'); Build = {
        param($Root)
        $p = Join-Path $Root 'crc-corruption.ntlmod'
        New-ZipFixture -Path $p -Entries @(
            @{ Name = 'data.bin'; Data = (U 'hello crc payload'); Compression = [System.IO.Compression.CompressionLevel]::NoCompression },
            @{ Name = 'ntlmod.json'; Data = $M2 })
        $bytes = [System.IO.File]::ReadAllBytes($p)
        $dataOffset = 30 + [BitConverter]::ToUInt16($bytes, 26) + [BitConverter]::ToUInt16($bytes, 28)
        $bytes[$dataOffset] = [byte]($bytes[$dataOffset] -bxor 0xFF)
        [System.IO.File]::WriteAllBytes($p, $bytes)
        return $p
    } }
    @{ Name = 'truncated'; Expect = 'reject'; MustContain = @('CONTAINER-UNREADABLE'); Build = {
        param($Root)
        $p = Join-Path $Root 'truncated.ntlmod'
        New-ZipFixture -Path $p -Entries @(E 'ntlmod.json' $M2; E 'assets/hello.txt' (U 'hello'))
        $bytes = [System.IO.File]::ReadAllBytes($p)
        $short = New-Object byte[] ([int]($bytes.Length / 2))
        [Array]::Copy($bytes, $short, $short.Length)
        [System.IO.File]::WriteAllBytes($p, $short)
        return $p
    } }
    @{ Name = 'forged-eocd'; Expect = 'reject'; MustContainAny = @('CONTAINER-UNREADABLE', 'CONT-CENTRAL-MISMATCH'); Build = {
        param($Root)
        $p = Join-Path $Root 'forged-eocd.ntlmod'
        New-ZipFixture -Path $p -Entries @(E 'ntlmod.json' $M2)
        $bytes = [System.IO.File]::ReadAllBytes($p)
        for ($i = $bytes.Length - 22; $i -ge 0; $i--) {
            if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4B -and $bytes[$i + 2] -eq 5 -and $bytes[$i + 3] -eq 6) {
                $bytes[$i + 10] = 5; $bytes[$i + 11] = 0; break
            }
        }
        [System.IO.File]::WriteAllBytes($p, $bytes)
        return $p
    } }
)

# --- run -------------------------------------------------------------------
$checks = 0
$failures = 0
$exitCode = 0
try {
    Write-Host 'NTLMOD container prototype (read-only central directory + streamed byte counts; no extraction to disk)'
    Write-Host 'contract: docs/contracts/NTLMOD_CONTAINER.md (Proposed - Not Approved - Not Frozen)'
    foreach ($case in $cases) {
        if ($Only -and ($case.Name -ne $Only)) { continue }
        $checks++
        $pass = $false
        $codes = @()
        $detail = ''
        try {
            if ($case.ContainsKey('Build')) { $path = & $case.Build $root }
            else { $path = New-CaseFixture $root $case.Name $case.Entries }
            $override = $null
            if ($case.ContainsKey('Limits')) { $override = $case.Limits }
            $limits = Merge-Limits $override
            $result = Test-NtlmodArchive -Path $path -Limits $limits
            $codes = @($result.Findings | ForEach-Object { $_.Code } | Sort-Object -Unique)
            $fatal = @($result.Findings | Where-Object { $_.Severity -eq 'fatal' })
            if ($case.Expect -eq 'accept') {
                $pass = $result.Readable -and ($fatal.Count -eq 0)
                if ($case.ContainsKey('MustContain')) { foreach ($expected in @($case.MustContain)) { if ($codes -notcontains $expected) { $pass = $false } } }
            } else {
                $pass = ($fatal.Count -gt 0)
                if ($case.ContainsKey('MustContain')) { foreach ($expected in @($case.MustContain)) { if ($codes -notcontains $expected) { $pass = $false } } }
                if ($case.ContainsKey('MustContainAny')) {
                    $hit = $false
                    foreach ($expected in @($case.MustContainAny)) { if ($codes -contains $expected) { $hit = $true } }
                    if (-not $hit) { $pass = $false }
                }
            }
            if (-not $pass) { $detail = ' got=[' + ($codes -join ',') + '] fatal=' + $fatal.Count }
        } catch { $detail = ' exception: ' + $_.Exception.Message }
        if ($pass) { Write-Host ('[PASS] ' + $case.Name + ' [' + ($codes -join ',') + ']') }
        else { $failures++; Write-Host ('[FAIL] ' + $case.Name + $detail) -ForegroundColor Red }
    }
    if ($checks -eq 0) { Write-Host ('[FAIL] no cases matched selector: ' + $Only); $failures++ }
    if ($failures -gt 0) { Write-Host ('RESULT: FAIL checks=' + $checks + ' failures=' + $failures); $exitCode = 1 }
    else { Write-Host ('RESULT: OK checks=' + $checks + ' failures=' + $failures); $exitCode = 0 }
} finally {
    if ($Keep) { Write-Host ('kept fixture directory: ' + $root) }
    else { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $exitCode
