# P3-R9. Builder production services only. All data and test outputs are disposable.
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$work = [IO.Directory]::CreateTempSubdirectory('ntl-closure-').FullName
try {
    $builder = [Security.SecurityElement]::Escape((Join-Path $repo 'builder/Neutraled.Builder.csproj'))
    $source = [Security.SecurityElement]::Escape((Join-Path $PSScriptRoot 'P3Closure.cs'))
    $project = Join-Path $work 'Closure.csproj'
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net9.0</TargetFramework>
    <OutputType>Exe</OutputType>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="$builder" />
    <Compile Include="$source" />
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath $project -Encoding utf8
    & dotnet run --project $project --configuration Debug -- $work
    $code = $LASTEXITCODE
}
finally {
    if ([IO.Path]::GetDirectoryName($work) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected fixture parent'
    }
    [IO.Directory]::Delete($work, $true)
}
exit $code
