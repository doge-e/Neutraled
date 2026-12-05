<#
.SYNOPSIS
    Pre-commit guard: scan only the Git staging area for sensitive content.

.DESCRIPTION
    Scans the staged diff (git diff --cached), never the repository history, so
    an old leak does not block unrelated commits and a new leak cannot slip in
    unnoticed.

    For every hit it prints the file name, the line number in the new file, the
    rule category and the number of hits. It deliberately never prints the
    matched text, so running the check cannot leak the secret into a terminal,
    a CI log or a chat transcript.

    Categories:
      user-home-path      Windows absolute path inside a user profile
      appdata-path        application-data directory inside a profile
      steam-library-path  absolute path into a Steam library
      private-ip          private IPv4 range
      loopback-address    loopback address (advisory with -AllowLoopback)
      private-tool-dir    known private tooling directory
      credential-token    GitHub classic / fine-grained token format
      cloud-credential    AWS access key id or common API key prefix
      private-key         PEM private key header
      bearer-token        long bearer token
      secret-assignment   quoted literal assigned to a secret-looking name

    Example placeholders (angle-bracket names, ellipsis, "me", "user",
    "%USERPROFILE%" and similar) are suppressed and counted separately. Comment
    lines are still scanned, because a real absolute path in a comment leaks just
    as much as one in code; only placeholder values are suppressed.

    Path and HTTP-header rules are case-insensitive, because Windows paths and
    header names are case-insensitive. A secret-looking assignment whose quoted
    literal sits on the following added line is also reported, so a wrapped
    assignment is not silently skipped.

    Binary files are skipped and listed. The script is read-only toward Git: it
    does not install hooks, change configuration, touch the index or contact any
    network service.

    Parsing is fail-closed: a hunk content line that cannot be attributed to a
    file header is not silently skipped, it makes the run end with exit code 2.

.PARAMETER AllowLoopback
    Report loopback addresses as advisory instead of blocking. All other rules
    keep failing the check. Useful when a legitimate local-UI change mentions a
    loopback address.

.PARAMETER Quiet
    Print only the summary and the final result.

.PARAMETER Help
    Print short usage information and exit.

.EXAMPLE
    pwsh -NoProfile -File tools/check-sensitive-diff.ps1

.EXAMPLE
    pwsh -NoProfile -File tools/check-sensitive-diff.ps1 -AllowLoopback

.NOTES
    Exit codes: 0 = no blocking findings, 1 = blocking findings, 2 = environment error.
    Suggested usage: run manually before committing, or add it to a local wrapper
    script. No hook is installed by this file.
#>
[CmdletBinding()]
param(
    [switch]$AllowLoopback,
    [switch]$Quiet,
    [switch]$Help
)

$ErrorActionPreference = 'Stop'

function Show-Usage {
    Write-Host 'Usage: pwsh -NoProfile -File tools/check-sensitive-diff.ps1 [-AllowLoopback] [-Quiet] [-Help]'
    Write-Host 'Scans only the staged diff for machine paths, private addresses and credentials.'
    Write-Host 'Exit codes: 0 pass, 1 blocking findings, 2 environment error.'
}

if ($Help) {
    Show-Usage
    exit 0
}

function Fail-Environment([string]$Message) {
    [Console]::Error.WriteLine("[check-sensitive-diff] error: $Message")
    exit 2
}

# Runs a git command with native stderr contained: when ErrorActionPreference is
# Stop, PowerShell 5.1 turns git's stderr into a terminating NativeCommandError
# before the exit code can be checked, so the preference is relaxed locally and
# restored afterwards. The caller decides what a non-zero code means.
function Invoke-Git([string[]]$GitArguments) {
    $previousPreference = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& git @GitArguments 2>$null)
        $exitCode = $LASTEXITCODE
    }
    finally {
        $ErrorActionPreference = $previousPreference
    }
    return [pscustomobject]@{ ExitCode = $exitCode; Lines = $output }
}

$null = Get-Command git -ErrorAction SilentlyContinue
if (-not $?) { Fail-Environment 'git executable not found on PATH' }

$repoInfo = Invoke-Git -GitArguments @('rev-parse', '--show-toplevel')
if ($repoInfo.ExitCode -ne 0 -or -not $repoInfo.Lines) {
    Fail-Environment 'not inside a Git working tree'
}
$repoRoot = ($repoInfo.Lines | Select-Object -First 1).Trim()
if (-not $repoRoot) { Fail-Environment 'not inside a Git working tree' }

$diffInfo = Invoke-Git -GitArguments @('-c', 'core.quotepath=false', 'diff', '--cached', '--unified=0', '--no-color', '--no-ext-diff', '--diff-filter=ACMR')
if ($diffInfo.ExitCode -ne 0) {
    Fail-Environment 'git diff --cached failed'
}
$diffLines = $diffInfo.Lines

$numstatInfo = Invoke-Git -GitArguments @('-c', 'core.quotepath=false', 'diff', '--cached', '--numstat', '--diff-filter=ACMR')
if ($numstatInfo.ExitCode -ne 0) {
    Fail-Environment 'git diff --cached --numstat failed'
}
$numstatLines = $numstatInfo.Lines

$binaryFiles = New-Object System.Collections.Generic.List[string]
$textFileCount = 0
foreach ($row in $numstatLines) {
    if ([string]::IsNullOrWhiteSpace($row)) { continue }
    $parts = $row -split "\t"
    if ($parts.Count -ge 3 -and $parts[0] -eq '-' -and $parts[1] -eq '-') {
        $binaryFiles.Add($parts[2].Trim('"'))
    }
    else {
        $textFileCount++
    }
}

# Fragments are assembled at runtime so this script does not match itself when
# it is staged, and so it never contains a complete credential-looking literal.
$frag = @{
    Users     = 'Us' + 'ers'
    AppData   = 'App' + 'Data'
    SteamApps = 'steam' + 'apps'
}

$placeholderPattern = '(?i)^(?:<[^>]*>|\.{2,}|me|user|username|yourname|example|sample|test|demo|someone|public|%userprofile%|\$home|~)$'

# Names that look like they hold a secret, with the value expected on the next
# added line (wrapped assignment). The same names inline are covered below.
$secretNamePattern = '(?i)^\s*(?:export\s+|public\s+|private\s+|const\s+|var\s+|let\s+|readonly\s+)?(?:password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?key|client[_-]?secret)\s*[:=]\s*$'
$secretLiteralPattern = '^\s*["'']([^"''\s]{6,})["'']\s*$'

$rules = @(
    [pscustomobject]@{
        Category = 'user-home-path'
        Pattern  = '(?i)[A-Za-z]:[\\/]+' + $frag.Users + '[\\/]+([^\\/\s"'']+)'
        Suppress = 'Placeholder'
    },
    [pscustomobject]@{
        Category = 'appdata-path'
        Pattern  = '(?i)' + $frag.AppData + '[\\/]+(?:Local|Roaming|LocalLow)'
    },
    [pscustomobject]@{
        Category = 'steam-library-path'
        Pattern  = '(?i)[A-Za-z]:[\\/][^"''\r\n]{0,200}' + $frag.SteamApps
    },
    [pscustomobject]@{
        Category = 'private-ip'
        Pattern  = '\b(?:10\.\d{1,3}\.\d{1,3}\.\d{1,3}|192\.168\.\d{1,3}\.\d{1,3}|172\.(?:1[6-9]|2\d|3[01])\.\d{1,3}\.\d{1,3})\b'
    },
    [pscustomobject]@{
        Category   = 'loopback-address'
        Pattern    = '\b127\.0\.0\.1\b|\:\:1'
        IsLoopback = $true
    },
    [pscustomobject]@{
        Category = 'private-tool-dir'
        Pattern  = '(?i)(?:^|[\\/])(?:\.dsh|dsh-pilot)(?:[\\/]|$)'
    },
    [pscustomobject]@{
        Category = 'credential-token'
        Pattern  = '(?:ghp|gho|ghu|ghs|ghr)' + '_[A-Za-z0-9]{20,}|github' + '_pat_[A-Za-z0-9_]{20,}'
    },
    [pscustomobject]@{
        Category = 'cloud-credential'
        Pattern  = 'AK' + 'IA[0-9A-Z]{16}|AS' + 'IA[0-9A-Z]{16}|sk' + '-[A-Za-z0-9_-]{20,}'
    },
    [pscustomobject]@{
        Category = 'private-key'
        Pattern  = '-----BEGIN [A-Z ]{0,20}PRIV' + 'ATE KEY-----'
    },
    [pscustomobject]@{
        Category = 'bearer-token'
        Pattern  = '(?i)Bearer\s+[A-Za-z0-9._\-]{20,}'
    },
    [pscustomobject]@{
        Category = 'secret-assignment'
        Pattern  = '(?i)\b(?:password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?key|client[_-]?secret)\b\s*[:=]\s*["'']([^"''\s]{6,})["'']'
        Suppress = 'Placeholder'
    }
)

$findings = New-Object System.Collections.Generic.List[object]
$suppressedCount = 0
$commentPrefix = '^\s*(?:#|//|/\*|\*|;|<!--|--)'

function Test-Placeholder([string]$value) {
    if ([string]::IsNullOrEmpty($value)) { return $false }
    return [regex]::IsMatch($value.Trim(), $placeholderPattern)
}

function Add-Finding([string]$file, [int]$line, [string]$category, [bool]$isLoopback, [bool]$inComment) {
    $existing = $findings | Where-Object { $_.File -eq $file -and $_.Line -eq $line -and $_.Category -eq $category } | Select-Object -First 1
    if ($existing) {
        $existing.Count++
        return
    }
    $findings.Add([pscustomobject]@{
        File       = $file
        Line       = $line
        Category   = $category
        Count      = 1
        IsLoopback = $isLoopback
        InComment  = $inComment
        Advisory   = ($isLoopback -and $AllowLoopback)
    })
}

# Parse the diff as a small state machine. --unified=0 emits no context lines,
# so every '+' line inside a hunk is added content; a '+++ ' line that appears
# after the hunk header is content too and must not be mistaken for a file
# header. Only the non-hunk part of a file section may set the current file.
$currentFile = $null
$newLine = 0
$inHunk = $false
$previousText = $null
$parseErrors = 0
foreach ($line in $diffLines) {
    if ($line -like 'diff --git *') {
        $currentFile = $null
        $inHunk = $false
        $previousText = $null
        continue
    }
    if (-not $inHunk) {
        if ($line -like '+++ *') {
            $raw = $line.Substring(4).Trim()
            if ($raw -eq '/dev/null') { $currentFile = $null; continue }
            if ($raw.Length -ge 2 -and $raw.StartsWith('"') -and $raw.EndsWith('"')) {
                $raw = $raw.Substring(1, $raw.Length - 2)
            }
            if ($raw.StartsWith('b/')) { $raw = $raw.Substring(2) }
            $currentFile = $raw
            continue
        }
        if ($line -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@') {
            $newLine = [int]$Matches[1]
            $inHunk = $true
            $previousText = $null
            continue
        }
        continue
    }

    if ($line -match '^@@ -\d+(?:,\d+)? \+(\d+)(?:,\d+)? @@') {
        $newLine = [int]$Matches[1]
        $previousText = $null
        continue
    }
    if ($line.StartsWith('+')) {
        if (-not $currentFile) {
            $parseErrors++
            continue
        }
        $text = $line.Substring(1)
        $inComment = $text -match $commentPrefix
        foreach ($rule in $rules) {
            foreach ($match in [regex]::Matches($text, $rule.Pattern)) {
                if ($rule.Suppress -eq 'Placeholder' -and $match.Groups.Count -ge 2) {
                    if (Test-Placeholder $match.Groups[1].Value) {
                        $suppressedCount++
                        continue
                    }
                }
                $isLoopback = [bool]$rule.IsLoopback
                Add-Finding $currentFile $newLine $rule.Category $isLoopback $inComment
            }
        }
        if ($previousText -and $previousText -match $secretNamePattern) {
            $literal = [regex]::Match($text, $secretLiteralPattern)
            if ($literal.Success) {
                $value = $literal.Groups[1].Value
                if (Test-Placeholder $value) {
                    $suppressedCount++
                }
                else {
                    Add-Finding $currentFile $newLine 'secret-assignment' $false $inComment
                }
            }
        }
        $previousText = $text
        $newLine++
        continue
    }
    continue
}

if ($parseErrors -gt 0) {
    Fail-Environment 'staged diff could not be parsed reliably; no silent skip'
}

$blocking = @($findings | Where-Object { -not $_.Advisory })
$advisory = @($findings | Where-Object { $_.Advisory })
$blockingHits = 0
foreach ($finding in $blocking) { $blockingHits += $finding.Count }

if (-not $Quiet) {
    Write-Host ("[check-sensitive-diff] repository: {0}" -f (Split-Path -Leaf $repoRoot))
    Write-Host ("[check-sensitive-diff] staged text files: {0}; binary skipped: {1}" -f $textFileCount, $binaryFiles.Count)
    foreach ($binary in $binaryFiles) {
        Write-Host ("[check-sensitive-diff]   binary skipped: {0}" -f $binary)
    }
    foreach ($finding in $findings) {
        $tag = ''
        if ($finding.Advisory) { $tag += ' advisory' }
        if ($finding.InComment) { $tag += ' comment' }
        Write-Host ("[check-sensitive-diff]   {0}:{1}  category={2}  hits={3}{4}" -f $finding.File, $finding.Line, $finding.Category, $finding.Count, $tag)
    }
    Write-Host ("[check-sensitive-diff] suppressed placeholders: {0}" -f $suppressedCount)
    Write-Host ("[check-sensitive-diff] findings: {0}" -f $findings.Count)
}

if ($blockingHits -gt 0) {
    Write-Host ("[check-sensitive-diff] RESULT: FAIL ({0} blocking hit(s) in {1} finding(s))" -f $blockingHits, $blocking.Count)
    exit 1
}

if ($advisory.Count -gt 0) {
    Write-Host ("[check-sensitive-diff] RESULT: OK with {0} advisory finding(s)" -f $advisory.Count)
    exit 0
}

Write-Host '[check-sensitive-diff] RESULT: OK'
exit 0
