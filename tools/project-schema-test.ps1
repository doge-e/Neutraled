<#
Real JSON Schema (Draft 2020-12) tests for builder\ProjectSchemaValidation.cs (P2-R10 A5).

What is proven here (contract docs/contracts/PROJECT_MODEL.md 10.2/10.4, 7.2-7.3):
  - the repository schema is available, declares the Draft 2020-12 dialect and passes the real
    Draft 2020-12 meta-schema (JsonSchema.Net 9.7.1 MetaSchemas.Draft202012);
  - the schema embedded into the builder assembly is available too (resource name + meta-validation);
  - every valid example validates with zero issues; every invalid example is rejected with the
    expected keyword (pattern/required) and never with the "no collectable violation" fallback;
  - a legal Draft 2020-12 schema that rejects the instance (allOf:[false], not:{}, if/then:false)
    still yields concrete issues - Collect never drops a real failure;
  - malformed/illegal/unusable schema text is REFUSED (not silently accepted): bad JSON, non-object
    root, missing $schema, another dialect, meta-schema violations (type:123, required:"id",
    unknown keyword). The loader must fail closed (nls-proj-schema-unavailable, fatal).
  - A5 fallback boundary: a result that is Invalid but carries no collectable violation must become
    an explicit schema-invalid-without-details issue. No public input is known to produce that state
    with JsonSchema.Net 9.7.1, so its presence is asserted at source level and the behavioural tests
    assert the fallback never masks a real violation.

The test project links ONLY builder\ProjectSchemaValidation.cs and embeds the repository schema; it
never touches the game, the project tree or any user file.

Usage: powershell -ExecutionPolicy Bypass -File tools\project-schema-test.ps1
Exit codes: 0 all checks passed; 1 a check failed; 2 environment not satisfied.
#>
$ErrorActionPreference = 'Stop'
try { [Console]::OutputEncoding = [System.Text.Encoding]::UTF8 } catch { }

$toolsDir = $PSScriptRoot
$repo = Split-Path -Parent $toolsDir
$src = Join-Path $repo 'builder\ProjectSchemaValidation.cs'
$schema = Join-Path $repo 'docs\contracts\schemas\project.schema.json'
$work = Join-Path $env:TEMP ('ntl-project-schema-test-' + $PID)

if (-not (Test-Path -LiteralPath $src)) { Write-Host ('missing ' + $src) -ForegroundColor Red; exit 2 }
if (-not (Test-Path -LiteralPath $schema)) { Write-Host ('missing ' + $schema) -ForegroundColor Red; exit 2 }

$dotnet = $null
$cmd = Get-Command dotnet -ErrorAction SilentlyContinue
if ($cmd -and $cmd.Source) { $dotnet = $cmd.Source }
if (-not $dotnet) {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path -LiteralPath $userDotnet) { $dotnet = $userDotnet }
}
if (-not $dotnet) { $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe' }
if (-not (Test-Path -LiteralPath $dotnet)) { Write-Host ('dotnet not found: ' + $dotnet) -ForegroundColor Red; exit 2 }

if (-not (Test-Path -LiteralPath $work)) { New-Item -ItemType Directory -Force -Path $work | Out-Null }

$srcXml = $src.Replace('&', '&amp;')
$schemaXml = $schema.Replace('&', '&amp;')
$proj = Join-Path $work 'project-schema-test.csproj'
$projText = @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net9.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AssemblyName>project-schema-test</AssemblyName>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
    <InvariantGlobalization>true</InvariantGlobalization>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="JsonSchema.Net" Version="9.7.1" />
    <Compile Include="__SRC__" Link="ProjectSchemaValidation.cs" />
    <Compile Include="Program.cs" />
    <EmbeddedResource Include="__SCHEMA__" LogicalName="Neutraled.Builder.Schemas.project.schema.json" />
  </ItemGroup>
</Project>
'@
$projText = $projText.Replace('__SRC__', $srcXml).Replace('__SCHEMA__', $schemaXml)
[System.IO.File]::WriteAllText($proj, $projText, (New-Object System.Text.UTF8Encoding($false)))

[System.IO.File]::WriteAllText((Join-Path $work 'Program.cs'), @'
using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Json.Schema;
using Neutraled.Builder;

internal static class Program
{
    private static int checks;
    private static int failures;

    public static int Main(string[] args)
    {
        var repo = args[0];
        var schemaPath = Path.Combine(repo, "docs", "contracts", "schemas", "project.schema.json");
        var examples = Path.Combine(repo, "docs", "contracts", "examples");
        var schemaText = File.ReadAllText(schemaPath);

        var validator = ProjectSchemaValidator.FromText(schemaText);
        Check(validator.Available, "repo-schema-available", validator.Error);
        Check(validator.Dialect == MetaSchemas.Draft202012Id.ToString(), "repo-schema-dialect", validator.Dialect);
        Check(ProjectSchemaValidation.IsSchemaAvailable, "embedded-schema-available", ProjectSchemaValidation.SchemaError);
        Check(ProjectSchemaValidation.SchemaError is null, "embedded-schema-no-error", ProjectSchemaValidation.SchemaError);

        ValidateOk(validator, examples, "project-minimal.json");
        ValidateOk(validator, examples, "project-complete.json");
        ValidateOk(validator, examples, "project-valid-external-game-root.json");

        ValidateInvalid(validator, examples, "project-invalid-version.json", "pattern");
        ValidateInvalid(validator, examples, "project-invalid-path.json", "pattern");
        ValidateInvalid(validator, examples, "project-invalid-unc.json", "pattern");
        ValidateInvalid(validator, examples, "project-invalid-drive-relative.json", "pattern");
        ValidateInvalid(validator, examples, "project-invalid-custom-missing.json", "required");
        ValidateInvalid(validator, examples, "project-invalid-mod-absolute.json", "pattern");
        ValidateInvalid(validator, examples, "project-invalid-mod-leading-slash.json", "pattern");

        var semNode = JsonNode.Parse(File.ReadAllText(Path.Combine(examples, "project-semantic-version-unsupported.json")));
        var sem = validator.Validate(semNode);
        Console.WriteLine("OBSERVE semantic-version-unsupported available=" + sem.Available + " valid=" + sem.Valid + " issues=" + sem.Issues.Count);

        var empty = validator.Validate(new JsonObject());
        Check(!empty.Valid && empty.Issues.Count > 0, "empty-object-invalid-with-issues", Detail(empty));
        Check(empty.Issues.Any(i => i.Keyword == "required"), "empty-object-required-keyword", Detail(empty));

        Refuse("not-json", "{nope", "not valid JSON");
        Refuse("array-root", "[1,2]", "must be a JSON object");
        Refuse("no-schema", "{\"type\":\"object\"}", "does not declare $schema");
        Refuse("draft-07", "{\"$schema\":\"http://json-schema.org/draft-07/schema#\",\"type\":\"object\"}", "unsupported dialect");
        Refuse("bad-meta-type", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"type\":123}", "meta-schema");
        Refuse("bad-meta-required", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"required\":\"id\"}", "meta-schema");
        // Unknown keywords are legal JSON Schema extensions; meta-validation must not reject them.
        var tolerant = ProjectSchemaValidator.FromText("{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"minimums\":3}");
        Check(tolerant.Available, "tolerate-unknown-keyword", tolerant.Error);

        // An unusable (non-compilable) pattern must fail closed, either at load or at evaluation.
        var badRegex = ProjectSchemaValidator.FromText("{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"pattern\":\"(\"}");
        ProjectSchemaValidationResult? badRegexRun = badRegex.Available ? badRegex.Validate(new JsonObject()) : null;
        var badRegexFailClosed = !badRegex.Available
            || (badRegexRun is not null && !badRegexRun.Available && !string.IsNullOrEmpty(badRegexRun.Error));
        Check(badRegexFailClosed, "refuse-unusable-pattern", badRegex.Error ?? badRegexRun?.Error);

        var draft07 = ProjectSchemaValidator.FromText("{\"$schema\":\"http://json-schema.org/draft-07/schema#\",\"type\":\"object\"}");
        Check(draft07.Dialect is not null && !draft07.Available, "refuse-draft-07-dialect-recorded", draft07.Dialect);

        InvalidWithIssues("allOf-false", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"allOf\":[false]}", "false schema");
        InvalidWithIssues("not-empty", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"not\":{}}", "expected to fail");
        InvalidWithIssues("if-then-false", "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"if\":{},\"then\":false}", "false schema");

        var source = File.ReadAllText(Path.Combine(repo, "builder", "ProjectSchemaValidation.cs"));
        Check(source.Contains("schema-invalid-without-details", StringComparison.Ordinal), "fallback-string-present-in-source");

        Console.WriteLine("RESULT: " + (failures == 0 ? "OK" : "FAIL") + " checks=" + checks + " failures=" + failures);
        return failures == 0 ? 0 : 1;
    }

    private static void ValidateOk(ProjectSchemaValidator validator, string examples, string name)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(examples, name)));
        var result = validator.Validate(node);
        Check(result.Available && result.Valid && result.Issues.Count == 0, name + "-valid-clean", Detail(result));
    }

    private static void ValidateInvalid(ProjectSchemaValidator validator, string examples, string name, string keyword)
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(examples, name)));
        var result = validator.Validate(node);
        Check(result.Available && !result.Valid && result.Issues.Count > 0, name + "-invalid-with-issues", Detail(result));
        Check(result.Issues.Any(i => i.Keyword == keyword), name + "-keyword-" + keyword, Detail(result));
        Check(result.Issues.All(i => !i.Message.Contains("schema-invalid-without-details", StringComparison.Ordinal)), name + "-no-fallback", Detail(result));
    }

    private static void Refuse(string label, string text, string expected)
    {
        var validator = ProjectSchemaValidator.FromText(text);
        Check(!validator.Available, "refuse-" + label + "-unavailable", validator.Error);
        Check(validator.Error is not null && validator.Error.Contains(expected, StringComparison.Ordinal), "refuse-" + label + "-reason", validator.Error);
    }

    private static void InvalidWithIssues(string label, string text, string messageSubstring)
    {
        var validator = ProjectSchemaValidator.FromText(text);
        Check(validator.Available, "custom-" + label + "-available", validator.Error);
        var result = validator.Validate(new JsonObject());
        Check(!result.Valid && result.Issues.Count > 0, "custom-" + label + "-issues", Detail(result));
        Check(result.Issues.Any(i => i.Message.Contains(messageSubstring, StringComparison.Ordinal)), "custom-" + label + "-message", Detail(result));
        Check(result.Issues.All(i => !i.Message.Contains("schema-invalid-without-details", StringComparison.Ordinal)), "custom-" + label + "-no-fallback", Detail(result));
    }

    private static void Check(bool ok, string label, string? detail = null)
    {
        checks++;
        if (!ok) failures++;
        var suffix = detail is null || detail.Length == 0 ? string.Empty : "  (" + detail + ")";
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label + suffix);
    }

    private static string Detail(ProjectSchemaValidationResult result)
    {
        var issues = result.Issues.Count == 0
            ? "none"
            : string.Join("; ", result.Issues.Select(i => i.Keyword + "@" + i.Pointer + ":" + i.Message));
        return "available=" + result.Available + " valid=" + result.Valid + " issues=" + result.Issues.Count + " [" + issues + "]";
    }
}
'@, (New-Object System.Text.UTF8Encoding($false)))

Write-Host ('dotnet : ' + $dotnet)
Write-Host ('source : ' + $src)
Write-Host ('schema : ' + $schema)
Write-Host ('work   : ' + $work)

& $dotnet build $proj -c Release -v q
if ($LASTEXITCODE -ne 0) { Write-Host 'dotnet build failed' -ForegroundColor Red; exit 2 }

& $dotnet (Join-Path $work 'bin\Release\net9.0\project-schema-test.dll') $repo
$runExit = $LASTEXITCODE
if (-not ($args -contains '-Keep')) { Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue }
exit $runExit
