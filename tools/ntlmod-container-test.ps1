<#
NTLMOD container reader-boundary prototype and tests (P3-R1 Task136, revised by P3-R2 A1/A2/A3).

Contract: docs/contracts/NTLMOD_CONTAINER.md (Proposed - Not Approved - Not Frozen).
This script is a minimal executable prototype of the container reading rules. It reads
the ZIP central directory only, then streams every entry to count decompressed bytes.
It NEVER extracts to disk: manifest bytes are read into memory, payload bytes are counted
and discarded. It does not depend on the builder assembly and does not use the network.

P3-R2 revision (version axis, path safety, ZIP metadata):
  A1 - manifestVersion is a JSON integer and must equal 2. Missing, non-integer types
       (string "2", 2.5/2.0 decimals, true, null) and integers other than 2 are fatal
       CONT-MANIFEST-VERSION. containerVersion is NOT read, written or validated
       (D-11 unresolved). A lone legacy root mod.json is still accepted in v1
       compatibility mode with CONT-LEGACY-MODJSON (warning).
  A2 - entry path checks add trailing-space/trailing-dot segments, Windows reserved
       device names (CON/NUL/COM1/LPT1/CON.txt), empty ("a//b"), "." and ".."
       segments, directory entries that carry content (trailing slash or external
       directory attribute) in addition to the existing duplicate/case-collision
       checks.
  A3 - ZIP metadata checks: unsupported compression methods (CONT-ENTRY-METHOD),
       encrypted entries (CONT-ENTRY-ENCRYPTED), Unix symlink entries
       (CONT-ENTRY-LINK), ZIP64 containers (CONT-ZIP64 warning; read-side accepted),
       central-directory CRC mismatch (CONT-ENTRY-READ), declared-vs-actual size
       mismatch (CONT-SIZE-MISMATCH), per-entry/total/ratio limits and damaged or
       truncated central directories (CONTAINER-UNREADABLE / CONT-CENTRAL-MISMATCH).

Case table (52 checks + 1 SKIP; expectation -> case names):
  accept : legal-v2, legal-v2-container-version-ignored (containerVersion ignored),
           container-version-other-value-ignored, manifest-priority (CONT-MANIFEST-PRIORITY),
           legacy-v1 (CONT-LEGACY-MODJSON warning), zip64-container (CONT-ZIP64 warning)
  reject : manifest-version-missing/string/float/bool/null/one/three (CONT-MANIFEST-VERSION),
           manifest-not-object (CONT-MANIFEST-JSON), manifest-missing (CONT-MANIFEST-MISSING),
           manifest-duplicate (CONT-DUP-PATH + CONT-MANIFEST-DUPLICATE)
  reject : duplicate-path, case-collision, traversal, absolute, drive, unc, backslash,
           empty-name (CONT-NAME-EMPTY), device-name-con/nul/com1/lpt1/con-txt,
           trailing-space, trailing-dot, empty-segment, dot-segment,
           dir-slash-with-content, dir-attribute-with-content (CONT-NAME-*/CONT-DIR-NONEMPTY);
           nul-name/control-name are dropped by the ZIP parser, so they are caught as
           CONT-CENTRAL-MISMATCH + CONT-NO-ENTRIES (documented limitation)
  reject : single-size-limit, total-size-limit, ratio-limit, entry-count-limit,
           entry-declared-size-limit (declared-value precheck) ->
           CONT-ENTRY-SIZE / CONT-TOTAL-SIZE / CONT-RATIO / CONT-ENTRY-COUNT
  reject : entry-method-99 (CONT-ENTRY-METHOD), entry-encrypted (CONT-ENTRY-ENCRYPTED),
           cd-crc-mismatch, crc-corruption (CONT-ENTRY-READ), declared-size-mismatch
           (CONT-SIZE-MISMATCH), symlink-entry (CONT-ENTRY-LINK)
  reject : truncated, truncated-eocd, forged-eocd (CONTAINER-UNREADABLE),
           broken-central-directory (CONT-CENTRAL-MISMATCH + CONT-NO-ENTRIES)
  SKIP   : windows-reparse-entry (see Known limits: no reliable classic-ZIP representation)

Known limits (not silently passed): Windows reparse-tag entries cannot be represented
reliably in a classic ZIP central directory, so that class is reported as SKIP, not
PASS. TOCTOU, signature verification and extraction-target checks stay out of scope
(Task140/Task142). ExternalAttributes is read for Unix mode (symlink/directory); the
reader still never maps or uses it for extraction.

Exit codes: 0 all cases matched expectations; 1 a case failed; 2 environment not satisfied.
Usage: powershell -NoProfile -ExecutionPolicy Bypass -File tools\ntlmod-container-test.ps1 [-Keep] [-Only <case>]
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
function Hex32([string]$Hex) { return [uint32]::Parse($Hex, [System.Globalization.NumberStyles]::HexNumber) }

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

# Writes a stored-method ZIP with raw name bytes, so empty/NUL/control names, reserved
# device names, crafted attributes and ZIP64 structures can exist. Items accept optional
# Flags, Method, ExtAttr, Crc, Declared and Zip64 keys.
function Write-RawZip([string]$Path, $Items, [switch]$Zip64Eocd) {
    $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Create)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $records = New-Object System.Collections.ArrayList
    try {
        foreach ($item in $Items) {
            $nameBytes = [byte[]]$item.NameBytes
            $data = [byte[]]$item.Data
            $crc = if ($item.ContainsKey('Crc')) { [uint32]$item.Crc } else { Get-Crc32 $data }
            $flags = if ($item.ContainsKey('Flags')) { [uint16]$item.Flags } else { [uint16]0x800 }
            $method = if ($item.ContainsKey('Method')) { [uint16]$item.Method } else { [uint16]0 }
            $extAttr = if ($item.ContainsKey('ExtAttr')) { [uint32]$item.ExtAttr } else { [uint32]0 }
            $declared = if ($item.ContainsKey('Declared')) { [uint32]$item.Declared } else { [uint32]$data.Length }
            $isZip64 = $item.ContainsKey('Zip64') -and [bool]$item.Zip64
            [byte[]]$cdExtra = @()
            $cdSize = $declared
            if ($isZip64) {
                $cdSize = [uint32]4294967295
                $ms = New-Object System.IO.MemoryStream
                $w = New-Object System.IO.BinaryWriter($ms)
                $w.Write([uint16]1); $w.Write([uint16]16); $w.Write([uint64]$declared); $w.Write([uint64]$declared); $w.Flush()
                $cdExtra = $ms.ToArray(); $w.Dispose(); $ms.Dispose()
            }
            $offset = [uint32]$bw.BaseStream.Position
            $bw.Write([uint32]0x04034b50); $bw.Write([uint16]20); $bw.Write($flags); $bw.Write($method)
            $bw.Write([uint16]0); $bw.Write([uint16]0x21); $bw.Write([uint32]$crc)
            $bw.Write([uint32]$declared); $bw.Write([uint32]$declared)
            $bw.Write([uint16]$nameBytes.Length); $bw.Write([uint16]0)
            $bw.Write($nameBytes, 0, $nameBytes.Length)
            $bw.Write($data, 0, $data.Length)
            [void]$records.Add([pscustomobject]@{ Name = $nameBytes; Crc = $crc; Flags = $flags; Method = $method; Attr = $extAttr; Offset = $offset; Extra = $cdExtra; Size = $cdSize })
        }
        $cdStart = [uint32]$bw.BaseStream.Position
        foreach ($record in $records) {
            $bw.Write([uint32]0x02014b50); $bw.Write([uint16]20); $bw.Write([uint16]20)
            $bw.Write([uint16]$record.Flags); $bw.Write([uint16]$record.Method); $bw.Write([uint16]0); $bw.Write([uint16]0x21)
            $bw.Write([uint32]$record.Crc); $bw.Write([uint32]$record.Size); $bw.Write([uint32]$record.Size)
            $bw.Write([uint16]$record.Name.Length); $bw.Write([uint16]$record.Extra.Length); $bw.Write([uint16]0)
            $bw.Write([uint16]0); $bw.Write([uint16]0); $bw.Write([uint32]$record.Attr); $bw.Write([uint32]$record.Offset)
            $bw.Write($record.Name, 0, $record.Name.Length)
            $bw.Write($record.Extra, 0, $record.Extra.Length)
        }
        $cdSize = [uint32]($bw.BaseStream.Position - $cdStart)
        if ($Zip64Eocd) {
            $zip64Offset = [uint32]$bw.BaseStream.Position
            $bw.Write([uint32]0x06064b50); $bw.Write([uint64]44); $bw.Write([uint16]45); $bw.Write([uint16]45)
            $bw.Write([uint32]0); $bw.Write([uint32]0)
            $bw.Write([uint64]$records.Count); $bw.Write([uint64]$records.Count)
            $bw.Write([uint64]$cdSize); $bw.Write([uint64]$cdStart)
            $bw.Write([uint32]0x07064b50); $bw.Write([uint32]0); $bw.Write([uint64]$zip64Offset); $bw.Write([uint32]1)
            $bw.Write([uint32]0x06054b50); $bw.Write([uint16]0); $bw.Write([uint16]0)
            $bw.Write([uint16]0xFFFF); $bw.Write([uint16]0xFFFF)
            $bw.Write([uint32]4294967295); $bw.Write([uint32]4294967295); $bw.Write([uint16]0)
        } else {
            $bw.Write([uint32]0x06054b50); $bw.Write([uint16]0); $bw.Write([uint16]0)
            $bw.Write([uint16]$records.Count); $bw.Write([uint16]$records.Count)
            $bw.Write([uint32]$cdSize); $bw.Write([uint32]$cdStart); $bw.Write([uint16]0)
        }
    } finally { $bw.Dispose(); $fs.Dispose() }
}

function Read-Zip64Eocd([string]$Path, [uint64]$Offset) {
    $info = [pscustomobject]@{ Found = $false; TotalEntries = [uint64]0; CdSize = [uint64]0; CdOffset = [uint64]0 }
    $length = (New-Object System.IO.FileInfo($Path)).Length
    if ($length -lt 56) { return $info }
    if ($Offset -gt [uint64]($length - 56)) { return $info }
    $fs = [System.IO.File]::OpenRead($Path)
    try {
        [void]$fs.Seek([long]$Offset, [System.IO.SeekOrigin]::Begin)
        $buf = New-Object byte[] 56
        $read = 0
        while ($read -lt 56) { $n = $fs.Read($buf, $read, 56 - $read); if ($n -le 0) { break }; $read += $n }
        if ($read -lt 56) { return $info }
        if ([BitConverter]::ToUInt32($buf, 0) -ne 0x06064b50) { return $info }
        $info.Found = $true
        $info.TotalEntries = [BitConverter]::ToUInt64($buf, 32)
        $info.CdSize = [BitConverter]::ToUInt64($buf, 40)
        $info.CdOffset = [BitConverter]::ToUInt64($buf, 48)
    } finally { $fs.Dispose() }
    return $info
}

function Get-EocdInfo([string]$Path) {
    $info = [pscustomobject]@{ Found = $false; TotalEntries = 0; CdOffset = 0; CdSize = 0; Zip64 = $false }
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
                if (($i -ge 20) -and ($tail[$i - 20] -eq 0x50) -and ($tail[$i - 19] -eq 0x4B) -and ($tail[$i - 18] -eq 0x06) -and ($tail[$i - 17] -eq 0x07)) {
                    $zip64Offset = [BitConverter]::ToUInt64($tail, $i - 12)
                    $zip64 = Read-Zip64Eocd $Path $zip64Offset
                    if ($zip64.Found) {
                        $info.Zip64 = $true
                        $info.TotalEntries = $zip64.TotalEntries
                        $info.CdSize = $zip64.CdSize
                        $info.CdOffset = $zip64.CdOffset
                    } else { $info.Zip64 = $true }
                } elseif (($info.TotalEntries -eq 0xFFFF) -or ($info.CdSize -eq 0xFFFFFFFF) -or ($info.CdOffset -eq 0xFFFFFFFF)) {
                    $info.Zip64 = $true
                }
                return $info
            }
        }
    }
    return $info
}

# ZIP64 locator layout: signature(4) disk(4) zip64-eocd-offset(8) total-disks(4);
# the offset sits at locator+8, i.e. tail index (i-20)+8 = i-12.
function Get-EntryMeta($Entry) {
    $meta = [pscustomobject]@{ Available = $false; Flags = 0; Method = -1; Crc = [uint32]0; ExternalAttributes = [uint32]0 }
    try {
        $type = $Entry.GetType()
        $flagsField = $type.GetField('_generalPurposeBitFlag', [System.Reflection.BindingFlags]'NonPublic,Instance')
        $methodField = $type.GetField('_storedCompressionMethod', [System.Reflection.BindingFlags]'NonPublic,Instance')
        $crcField = $type.GetField('_crc32', [System.Reflection.BindingFlags]'NonPublic,Instance')
        if (($null -ne $flagsField) -and ($null -ne $methodField) -and ($null -ne $crcField)) {
            $meta.Flags = [int]$flagsField.GetValue($Entry)
            $meta.Method = [int]$methodField.GetValue($Entry)
            $meta.Crc = [uint32]$crcField.GetValue($Entry)
            $meta.Available = $true
        }
    } catch { }
    try {
        $signed = [int]$Entry.ExternalAttributes
        $meta.ExternalAttributes = [uint32]([BitConverter]::ToUInt32([BitConverter]::GetBytes($signed), 0))
    } catch { }
    return $meta
}

function Test-DirectoryAttribute([uint32]$Attributes, [long]$Length) {
    if ($Length -le 0) { return $false }
    if (($Attributes -band [uint32]0x10) -ne 0) { return $true }
    $unixMode = [uint32](($Attributes -shr 16) -band [uint32]0xFFFF)
    if (($unixMode -band [uint32]0xF000) -eq [uint32]0x4000) { return $true }
    return $false
}

function Test-SymlinkAttribute([uint32]$Attributes) {
    $unixMode = [uint32](($Attributes -shr 16) -band [uint32]0xFFFF)
    return (($unixMode -band [uint32]0xF000) -eq [uint32]0xA000)
}

function Test-ReservedDeviceName([string]$Segment) {
    $stem = $Segment
    $dot = $Segment.IndexOf('.')
    if ($dot -ge 0) { $stem = $Segment.Substring(0, $dot) }
    $upper = $stem.ToUpperInvariant()
    if ($upper -eq 'CON' -or $upper -eq 'PRN' -or $upper -eq 'AUX' -or $upper -eq 'NUL') { return $true }
    if ($upper -match '^COM[1-9]$') { return $true }
    if ($upper -match '^LPT[1-9]$') { return $true }
    return $false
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
# streamed byte counts and CRC; nothing is extracted to disk.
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
        if ($eocd.Zip64) { Add-Finding $findings 'CONT-ZIP64' 'warning' '' 'ZIP64 end-of-central-directory structures present; accepted for read-only inspection' }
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
            $meta = Get-EntryMeta $entry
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
                $leadingEmpty = 0
                if ($name.StartsWith('//')) { $leadingEmpty = 2 } elseif ($name.StartsWith('/')) { $leadingEmpty = 1 }
                for ($si = 0; $si -lt $segments.Length; $si++) {
                    $segment = $segments[$si]
                    if (($segment.Length -eq 0) -and ($si -lt $leadingEmpty)) { continue }
                    if ($segment.Length -eq 0) { Add-Finding $findings 'CONT-NAME-EMPTY-SEGMENT' 'fatal' $name 'entry path contains an empty segment'; $entryFatal = $true }
                    elseif ($segment -eq '.') { Add-Finding $findings 'CONT-NAME-DOT-SEGMENT' 'fatal' $name 'entry path contains a dot segment'; $entryFatal = $true }
                    elseif ($segment -eq '..') { }
                    else {
                        if ($segment.EndsWith(' ')) { Add-Finding $findings 'CONT-NAME-RESERVED' 'fatal' $name 'entry path has a segment ending in a space'; $entryFatal = $true }
                        if ($segment.EndsWith('.')) { Add-Finding $findings 'CONT-NAME-RESERVED' 'fatal' $name 'entry path has a segment ending in a dot'; $entryFatal = $true }
                        if (Test-ReservedDeviceName $segment) { Add-Finding $findings 'CONT-NAME-RESERVED' 'fatal' $name 'entry path uses a Windows reserved device name'; $entryFatal = $true }
                    }
                }
                if ($segments.Length -gt [int]$lim.MaxPathSegments) { Add-Finding $findings 'CONT-NAME-TOO-DEEP' 'fatal' $name 'entry path has too many segments'; $entryFatal = $true }
            }
            if ($name.EndsWith('/') -and ($entry.Length -ne 0)) { Add-Finding $findings 'CONT-DIR-NONEMPTY' 'fatal' $name 'directory entry carries content'; $entryFatal = $true }
            if (Test-DirectoryAttribute $meta.ExternalAttributes ([long]$entry.Length)) { Add-Finding $findings 'CONT-DIR-NONEMPTY' 'fatal' $name 'directory-attribute entry carries content'; $entryFatal = $true }
            if ($meta.Available) {
                if (($meta.Flags -band 0x1) -ne 0) { Add-Finding $findings 'CONT-ENTRY-ENCRYPTED' 'fatal' $name 'entry is encrypted (general purpose bit 0)'; $entryFatal = $true }
                if (($meta.Method -ne 0) -and ($meta.Method -ne 8)) { Add-Finding $findings 'CONT-ENTRY-METHOD' 'fatal' $name ('unsupported compression method ' + $meta.Method); $entryFatal = $true }
                if (Test-SymlinkAttribute $meta.ExternalAttributes) { Add-Finding $findings 'CONT-ENTRY-LINK' 'fatal' $name 'entry carries a Unix symbolic-link mode'; $entryFatal = $true }
            }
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
                    [uint32]$crc = [uint32]4294967295
                    while ($true) {
                        $n = $stream.Read($buffer, 0, $buffer.Length)
                        if ($n -le 0) { break }
                        if ($meta.Available) {
                            for ($bi = 0; $bi -lt $n; $bi++) {
                                [uint32]$bval = $buffer[$bi]
                                $crc = [uint32]($script:CrcTable[[int](($crc -bxor $bval) -band 255)] -bxor ($crc -shr 8))
                            }
                        }
                        $actual += $n
                        if ($actual -gt [long]$entry.Length) { break }
                        if ($actual -gt [long]$lim.MaxEntryUncompressedBytes) { Add-Finding $findings 'CONT-ENTRY-SIZE' 'fatal' $name 'streamed bytes exceed the per-entry limit'; $entryFatal = $true; break }
                    }
                    if ($meta.Available) {
                        $crc = [uint32]($crc -bxor [uint32]4294967295)
                        if ($crc -ne [uint32]$meta.Crc) {
                            Add-Finding $findings 'CONT-ENTRY-READ' 'fatal' $name ('central-directory CRC 0x' + ('{0:X8}' -f [uint32]$meta.Crc) + ' does not match streamed data CRC 0x' + ('{0:X8}' -f $crc))
                            $entryFatal = $true
                        }
                    }
                    if ($actual -ne [long]$entry.Length) { Add-Finding $findings 'CONT-SIZE-MISMATCH' 'fatal' $name ('declared ' + $entry.Length + ' bytes, streamed ' + $actual); $entryFatal = $true }
                    $totalActual += $actual
                } catch {
                    $message = $_.Exception.Message
                    if ($message -match 'unsupported compression method') { Add-Finding $findings 'CONT-ENTRY-METHOD' 'fatal' $name $message }
                    else { Add-Finding $findings 'CONT-ENTRY-READ' 'fatal' $name ('entry read failed: ' + $message) }
                    $entryFatal = $true
                }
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
                        if ($object -isnot [System.Management.Automation.PSCustomObject]) {
                            Add-Finding $findings 'CONT-MANIFEST-JSON' 'fatal' 'ntlmod.json' 'manifest root is not a JSON object'
                        } else {
                            # containerVersion is deliberately not read: D-11 is unresolved and the
                            # contract forbids implementing it before approval.
                            $versionProperty = $object.PSObject.Properties['manifestVersion']
                            if ($null -eq $versionProperty) {
                                Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' 'manifestVersion is missing'
                            } else {
                                $value = $versionProperty.Value
                                if (-not (($value -is [int]) -or ($value -is [long]))) {
                                    $typeName = if ($null -eq $value) { 'null' } else { $value.GetType().Name }
                                    Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' ('manifestVersion is not a JSON integer (got ' + $typeName + ')')
                                } elseif ($value -ne 2) {
                                    Add-Finding $findings 'CONT-MANIFEST-VERSION' 'fatal' 'ntlmod.json' ('unsupported manifestVersion ' + $value + '; only integer 2 is supported')
                                }
                            }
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
function Get-CdOffset([byte[]]$Bytes) {
    for ($i = $Bytes.Length - 22; $i -ge 0; $i--) {
        if ($Bytes[$i] -eq 0x50 -and $Bytes[$i + 1] -eq 0x4B -and $Bytes[$i + 2] -eq 5 -and $Bytes[$i + 3] -eq 6) {
            return [BitConverter]::ToUInt32($Bytes, $i + 16)
        }
    }
    return -1
}
function Find-CdRecordOffset([byte[]]$Bytes, [string]$Name) {
    $cdOffset = Get-CdOffset $Bytes
    if ($cdOffset -lt 0) { return -1 }
    $i = [int]$cdOffset
    while ($i -lt ($Bytes.Length - 46)) {
        if (-not ($Bytes[$i] -eq 0x50 -and $Bytes[$i + 1] -eq 0x4B -and $Bytes[$i + 2] -eq 1 -and $Bytes[$i + 3] -eq 2)) { return -1 }
        $nameLength = [BitConverter]::ToUInt16($Bytes, $i + 28)
        $extraLength = [BitConverter]::ToUInt16($Bytes, $i + 30)
        $commentLength = [BitConverter]::ToUInt16($Bytes, $i + 32)
        $candidate = [System.Text.Encoding]::UTF8.GetString($Bytes, $i + 46, $nameLength)
        if ($candidate -ceq $Name) { return $i }
        $i += 46 + $nameLength + $extraLength + $commentLength
    }
    return -1
}

$M2 = J @{ manifestVersion = 2 }
$BigZeros = New-Object byte[] 1048576
$cases = @(
    C 'legal-v2' 'accept' $null @(E 'ntlmod.json' $M2; E 'assets/hello.txt' (U 'hello world'))
    C 'legal-v2-container-version-ignored' 'accept' $null @(E 'ntlmod.json' (J @{ containerVersion = 1; manifestVersion = 2 }); E 'assets/hello.txt' (U 'hello'))
    C 'container-version-other-value-ignored' 'accept' $null @(E 'ntlmod.json' (J @{ containerVersion = 99; manifestVersion = 2 }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-priority' 'accept' 'CONT-MANIFEST-PRIORITY' @(E 'ntlmod.json' $M2; E 'mod.json' (J @{ id = 'old' }); E 'assets/hello.txt' (U 'hello'))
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
    C 'manifest-version-missing' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ id = 'no-version' }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-string' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = '2' }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-float' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = 2.5 }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-bool' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = $true }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-null' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = $null }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-one' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = 1 }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-version-three' 'reject' 'CONT-MANIFEST-VERSION' @(E 'ntlmod.json' (J @{ manifestVersion = 3 }); E 'assets/hello.txt' (U 'hello'))
    C 'manifest-not-object' 'reject' 'CONT-MANIFEST-JSON' @(E 'ntlmod.json' (U '[1,2,3]'); E 'assets/hello.txt' (U 'hello'))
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
    # A2: Windows reserved device names (container contract §5.2/T-11 "reserved names";
    # no dedicated diagnostic code exists yet, so CONT-NAME-RESERVED is reused).
    @{ Name = 'device-name-con'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'device-name-con.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'CON'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'device-name-nul'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'device-name-nul.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'NUL'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'device-name-com1'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'device-name-com1.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'assets/COM1'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'device-name-lpt1'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'device-name-lpt1.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'LPT1'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'device-name-con-txt'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'device-name-con-txt.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'CON.txt'); Data = (U 'x') })
        return $p
    } }
    # A2: trailing space / trailing dot segments (container contract §5.1 rule 4, proposed).
    @{ Name = 'trailing-space'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'trailing-space.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'assets /hello.txt'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'trailing-dot'; Expect = 'reject'; MustContain = @('CONT-NAME-RESERVED'); Build = {
        param($Root)
        $p = Join-Path $Root 'trailing-dot.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'assets./hello.txt'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'empty-segment'; Expect = 'reject'; MustContain = @('CONT-NAME-EMPTY-SEGMENT'); Build = {
        param($Root)
        $p = Join-Path $Root 'empty-segment.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'a//b.txt'); Data = (U 'x') })
        return $p
    } }
    @{ Name = 'dot-segment'; Expect = 'reject'; MustContain = @('CONT-NAME-DOT-SEGMENT'); Build = {
        param($Root)
        $p = Join-Path $Root 'dot-segment.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'a/./b.txt'); Data = (U 'x') })
        return $p
    } }
    # A2: directory entry carrying content, both trailing-slash and external-attribute forms.
    @{ Name = 'dir-slash-with-content'; Expect = 'reject'; MustContain = @('CONT-DIR-NONEMPTY'); Build = {
        param($Root)
        $p = Join-Path $Root 'dir-slash-with-content.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'dir/'); Data = (U 'x'); ExtAttr = [uint32]0x10 })
        return $p
    } }
    @{ Name = 'dir-attribute-with-content'; Expect = 'reject'; MustContain = @('CONT-DIR-NONEMPTY'); Build = {
        param($Root)
        $p = Join-Path $Root 'dir-attribute-with-content.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'dirnoise'); Data = (U 'data'); ExtAttr = [uint32]0x10 })
        return $p
    } }
    # A3: ZIP metadata, compression and central-directory integrity.
    @{ Name = 'entry-method-99'; Expect = 'reject'; MustContain = @('CONT-ENTRY-METHOD'); Build = {
        param($Root)
        $p = Join-Path $Root 'entry-method-99.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'm99.txt'); Data = (U 'rawdata'); Method = [uint16]99 })
        return $p
    } }
    @{ Name = 'entry-encrypted'; Expect = 'reject'; MustContain = @('CONT-ENTRY-ENCRYPTED'); Build = {
        param($Root)
        $p = Join-Path $Root 'entry-encrypted.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'enc.txt'); Data = (U 'secret'); Flags = [uint16]0x801 })
        return $p
    } }
    @{ Name = 'zip64-container'; Expect = 'accept'; MustContain = @('CONT-ZIP64'); Build = {
        param($Root)
        $p = Join-Path $Root 'zip64-container.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2; Zip64 = $true }, @{ NameBytes = (U 'z.txt'); Data = (U 'zip64 data'); Zip64 = $true }) -Zip64Eocd
        return $p
    } }
    @{ Name = 'cd-crc-mismatch'; Expect = 'reject'; MustContain = @('CONT-ENTRY-READ'); Build = {
        param($Root)
        $p = Join-Path $Root 'cd-crc-mismatch.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'data.txt'); Data = (U 'hello crc payload'); Crc = (Hex32 'DEADBEEF') })
        return $p
    } }
    @{ Name = 'declared-size-mismatch'; Expect = 'reject'; MustContain = @('CONT-SIZE-MISMATCH'); Build = {
        param($Root)
        $p = Join-Path $Root 'declared-size-mismatch.ntlmod'
        New-ZipFixture -Path $p -Entries @(E 'ntlmod.json' $M2; E 'data.txt' (U '01234567890123456789'))
        $bytes = [System.IO.File]::ReadAllBytes($p)
        $offset = Find-CdRecordOffset $bytes 'data.txt'
        if ($offset -lt 0) { throw 'data.txt CD record not found' }
        [Array]::Copy([BitConverter]::GetBytes([uint32]5), 0, $bytes, $offset + 24, 4)
        [System.IO.File]::WriteAllBytes($p, $bytes)
        return $p
    } }
    @{ Name = 'entry-declared-size-limit'; Expect = 'reject'; MustContain = @('CONT-ENTRY-SIZE'); Limits = @{ MaxEntryUncompressedBytes = 1024 }; Build = {
        param($Root)
        $p = Join-Path $Root 'entry-declared-size-limit.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'big.bin'); Data = (U '0123456789'); Declared = [uint32]2048 })
        return $p
    } }
    @{ Name = 'symlink-entry'; Expect = 'reject'; MustContain = @('CONT-ENTRY-LINK'); Build = {
        param($Root)
        $p = Join-Path $Root 'symlink-entry.ntlmod'
        Write-RawZip -Path $p -Items @(@{ NameBytes = (U 'ntlmod.json'); Data = $M2 }, @{ NameBytes = (U 'link.txt'); Data = (U '/etc/passwd'); ExtAttr = (Hex32 'A1FF0000') })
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
    @{ Name = 'truncated-eocd'; Expect = 'reject'; MustContain = @('CONTAINER-UNREADABLE'); Build = {
        param($Root)
        $p = Join-Path $Root 'truncated-eocd.ntlmod'
        New-ZipFixture -Path $p -Entries @(E 'ntlmod.json' $M2; E 'assets/hello.txt' (U 'hello'))
        $bytes = [System.IO.File]::ReadAllBytes($p)
        $short = New-Object byte[] ($bytes.Length - 10)
        [Array]::Copy($bytes, $short, $short.Length)
        [System.IO.File]::WriteAllBytes($p, $short)
        return $p
    } }
    @{ Name = 'broken-central-directory'; Expect = 'reject'; MustContain = @('CONT-CENTRAL-MISMATCH'); Build = {
        param($Root)
        $p = Join-Path $Root 'broken-central-directory.ntlmod'
        New-ZipFixture -Path $p -Entries @(E 'ntlmod.json' $M2; E 'assets/hello.txt' (U 'hello'))
        $bytes = [System.IO.File]::ReadAllBytes($p)
        $offset = Get-CdOffset $bytes
        if ($offset -lt 0) { throw 'central directory offset not found' }
        $bytes[$offset] = 0
        [System.IO.File]::WriteAllBytes($p, $bytes)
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
    # SKIP: a classic ZIP has no portable representation for an NTFS reparse tag. The
    # Unix S_IFLNK mode is covered by symlink-entry; Windows reparse-point detection
    # needs the extraction-target filesystem and stays with Task140/Task142.
    @{ Name = 'windows-reparse-entry'; Expect = 'skip'; Skip = 'NTFS reparse tag has no reliable classic-ZIP representation; Unix link mode is covered by symlink-entry. Deferred to Task140/Task142.' }
)

# --- run -------------------------------------------------------------------
$checks = 0
$skips = 0
$failures = 0
$exitCode = 0
try {
    Write-Host 'NTLMOD container prototype (read-only central directory + streamed byte counts; no extraction to disk)'
    Write-Host 'contract: docs/contracts/NTLMOD_CONTAINER.md (Proposed - Not Approved - Not Frozen)'
    foreach ($case in $cases) {
        if ($Only -and ($case.Name -ne $Only)) { continue }
        if ($case.ContainsKey('Skip')) { $skips++; Write-Host ('[SKIP] ' + $case.Name + ' - ' + $case.Skip); continue }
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
    if ($failures -gt 0) { Write-Host ('RESULT: FAIL checks=' + $checks + ' failures=' + $failures + ' skips=' + $skips); $exitCode = 1 }
    else { Write-Host ('RESULT: OK checks=' + $checks + ' failures=' + $failures + ' skips=' + $skips); $exitCode = 0 }
} finally {
    if ($Keep) { Write-Host ('kept fixture directory: ' + $root) }
    else { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
exit $exitCode
