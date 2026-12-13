// Proposed isolated Builder host. No public NTLMOD field or in-game ABI is defined here.
namespace Neutraled.Builder;

public enum RuntimeState { Created, Initializing, Initialized, Active, Stopping, Stopped, Faulted }

[Flags]
public enum RuntimeCapability { None = 0, ReadResources = 1, ReadUnits = 2, Subscribe = 4, ExecuteUnit = 8 }

public sealed record RuntimeDiagnostic(string Code, string? ModId, string Stage, bool Fatal,
    string? ExceptionType = null);

public sealed record RuntimeResult<T>(T? Value, RuntimeDiagnostic? Error)
{
    public bool Ok => Error is null;
}

public static class RuntimeApi
{
    // This is the host compatibility layer, distinct from the GML bootstrap and live interpreter.
    public static string Current => Paths.ApiVersion();
    public const RuntimeCapability Supported = RuntimeCapability.ReadResources | RuntimeCapability.ReadUnits |
        RuntimeCapability.Subscribe | RuntimeCapability.ExecuteUnit;

    public static RuntimeResult<bool> Check(string? range)
    {
        if (!NtlmodSemVer.TryParse(Current, out var version, out _) ||
            !NtlmodVersionRange.TryParse(range, out var required, out _))
            return new(false, new("RT-API-UNKNOWN", null, "api", false));
        return required.Allows(version)
            ? new(true, null)
            : new(false, new("RT-API-INCOMPATIBLE", null, "api", false));
    }

    // api/ntl_api_version_check.gml compares the major component, including legacy "1" and "1.0".
    // Validate both inputs and never substitute the Builder API for a missing game version.
    public static RuntimeResult<bool> CheckLegacy(string? declared, string? gameApi)
    {
        if (!NtlmodSemVer.TryParse(gameApi, out var current, out _) ||
            string.IsNullOrEmpty(declared) || declared.Length > 128)
            return new(false, new("RT-API-UNKNOWN", null, "legacy-api", false));
        if (declared.All(c => char.IsAsciiDigit(c) || c == '.'))
            declared += declared.Count(c => c == '.') switch { 0 => ".0.0", 1 => ".0", _ => "" };
        if (!NtlmodSemVer.TryParse(declared, out var requested, out _))
            return new(false, new("RT-API-UNKNOWN", null, "legacy-api", false));
        return current.Major == requested.Major
            ? new(true, null)
            : new(false, new("RT-API-INCOMPATIBLE", null, "legacy-api", false));
    }
}

/// <summary>No game chapter or game state is inferred by the detached host.</summary>
public sealed record RuntimeSession(Guid Id, string Platform, string ProductVersion, string HostApi)
{
    public string? GameChapter => null;
}

public sealed record RuntimeModInfo(string ModId, string Version, int ManifestVersion, RuntimeState State);
public sealed record RuntimeResource(string ModId, string Path, string? Kind, long Length, string Sha256);
public sealed record RuntimeLanguageBinding(string UnitPath, string Language, string FingerprintFormula,
    string? IrPath = null);
public sealed record RuntimeUnit(string ModId, string UnitId, string UnitPath, NlsLanguage Language,
    string SchemaVersion, int IrVersion, string Fingerprint, string SourceLocale, string SourceText);

/// <summary>Trusted application registration, independent of opaque NTLMOD extra and unknown fields.</summary>
public sealed record RuntimeRegistration(string ModId, string Version, string RequiredApi,
    RuntimeCapability Requested = RuntimeCapability.None, IRuntimeModule? Module = null,
    IReadOnlyList<RuntimeLanguageBinding>? LanguageUnits = null);

public interface IRuntimeModule
{
    void Initialize(RuntimeModContext context);
    void Activate();
    void Stop();
}

/// <summary>Adapters are explicitly supplied by the trusted host, one instance per Mod and language.</summary>
public interface IRuntimeAdapter : IDisposable
{
    NlsLanguage Language { get; }
    void Execute(RuntimeModContext context, RuntimeUnit unit, NlsIrDocument document);
}

internal sealed class RuntimeRejection(string code, string stage, string? modId = null) : Exception(code)
{
    internal RuntimeDiagnostic Diagnostic(bool fatal) => new(Message, modId, stage, fatal);
}
