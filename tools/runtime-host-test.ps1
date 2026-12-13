<#
.SYNOPSIS
    Task151-156, 161-164 and isolated Task168 regression. No game or deployment.
#>
[CmdletBinding()]
param([string] $RepoRoot)
$ErrorActionPreference = 'Stop'
if (-not $RepoRoot) { $RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..')) }
$dotnetCommand = Get-Command dotnet -ErrorAction SilentlyContinue | Select-Object -First 1
$dotnetPath = if ($dotnetCommand) { $dotnetCommand.Source } else { Join-Path $env:USERPROFILE '.dotnet\dotnet.exe' }
if ($env:OS -ne 'Windows_NT' -or -not $env:NTL_UTMT_DIR -or -not (Test-Path -LiteralPath $dotnetPath)) {
    Write-Output 'BLOCKED: requires Windows, .NET SDK 9 and NTL_UTMT_DIR'
    exit 2
}
$temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$name = 'ntl-runtime-' + [guid]::NewGuid().ToString('N')
$work = New-Item -ItemType Directory -Path (Join-Path $temp $name)
$project = Join-Path $work.FullName 'runtime-tests.csproj'
$builder = [Security.SecurityElement]::Escape((Join-Path $RepoRoot 'builder\Neutraled.Builder.csproj'))
$src = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'runtime-host-test.cs'))
$csproj = @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$builder" />
    <Compile Include="$src" />
  </ItemGroup>
</Project>
"@
try {
    [IO.File]::WriteAllText($project, $csproj)
    & $dotnetPath run --project $project -c Debug -- $work.FullName
    $rc = $LASTEXITCODE
}
finally {
    $verifiedPath = (Resolve-Path -LiteralPath $work.FullName -ErrorAction Stop).ProviderPath
    if ($verifiedPath -ne [IO.Path]::GetFullPath((Join-Path $temp $name)) -or
        ([IO.File]::GetAttributes($verifiedPath) -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected runtime test directory'
    }
    [IO.Directory]::Delete($verifiedPath, $true)
}
exit $rc
