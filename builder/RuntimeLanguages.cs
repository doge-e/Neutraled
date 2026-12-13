using System.Text;

namespace Neutraled.Builder;

internal sealed record RuntimeLoadedUnit(RuntimeUnit Descriptor, string CanonicalIr, RuntimeResource? IrFile);

/// <summary>One bounded loader per verified session. Binding metadata comes from the caller, never a
/// new on-disk record. No language is executed during loading.</summary>
internal sealed class RuntimeLanguageLoader
{
    internal const int MaxUnits = 2048;
    private const int MaxUnitBytes = 128 * 1024;
    private const int MaxIrBytes = 2 * 1024 * 1024;
    private readonly NlsFrontendRegistry _frontends = new();
    private long _remainingBytes = 16 * 1024 * 1024;
    private int _remainingUnits = MaxUnits;

    internal Dictionary<string, RuntimeLoadedUnit> Load(string root, RuntimeRegistration registration,
        Dictionary<string, RuntimeResource> resources, int readLimit)
    {
        var loaded = new Dictionary<string, RuntimeLoadedUnit>(StringComparer.Ordinal);
        var bound = new HashSet<string>(StringComparer.Ordinal);
        var id = registration.ModId;
        RuntimeRejection Reject(string code) => new(code, "language", id);
        RuntimeResource Resource(string path, string expected)
        {
            if (!resources.TryGetValue(path, out var resource))
                throw Reject("RT-UNIT-MISSING");
            if (resource.Kind != expected && resource.Kind != "json")
                throw Reject("RT-RESOURCE-TYPE");
            return resource;
        }

        string Read(RuntimeResource file, int limit)
        {
            _remainingBytes -= file.Length;
            if (_remainingBytes < 0 || file.Length > limit) throw Reject("RT-UNIT-LIMIT");
            try { return RuntimeFiles.Text(RuntimeFiles.Read(root, file, readLimit)); }
            catch (DecoderFallbackException) { throw Reject("RT-UNIT-ENCODING"); }
        }

        foreach (var binding in registration.LanguageUnits ?? [])
        {
            if (--_remainingUnits < 0) throw Reject("RT-UNIT-LIMIT");
            if (!bound.Add(binding.UnitPath) || binding.IrPath is { } companion && !bound.Add(companion))
                throw Reject("RT-UNIT-DUPLICATE");
            if (!_frontends.TryGet(binding.Language, out var frontend))
                throw Reject("RT-LANGUAGE-UNSUPPORTED");
            var text = Read(Resource(binding.UnitPath, "language-unit"), MaxUnitBytes);
            var result = LanguageUnitJson.Read(text);
            if (!result.Ok || result.DuplicateKeyPaths.Count != 0 || result.Unit is not { } unit ||
                unit.SchemaVersion != LanguageUnit.CurrentSchemaVersion ||
                unit.Context is { } origin && !NtlmodWorkspacePaths.TryNormalizeRelative(origin.File, out _, out _))
                throw Reject("RT-UNIT-INVALID");
            if (loaded.ContainsKey(unit.Id.Full)) throw Reject("RT-UNIT-DUPLICATE");
            if (unit.Fingerprint is null ||
                !SourceFingerprint.TryCompute(unit.Id.Domain, unit.Id.Key, unit.SourceText,
                    binding.FingerprintFormula, out var computed, out _) || computed?.Value != unit.Fingerprint.Value)
                throw Reject("RT-UNIT-FINGERPRINT");

            var source = new NlsSourceText(binding.UnitPath, unit.SourceText, frontend.Language);
            var parsed = frontend.Parse(source);
            if (!parsed.Ok || parsed.Tree is null) throw Reject("RT-FRONTEND-INVALID");
            // Protect the recursive mapper even on long left-associative chains. The serializer's
            // JSON depth also bounds the IR we can later give an adapter as an isolated copy.
            var pending = new Stack<(NlsSyntaxNode Node, int Depth)>();
            pending.Push((parsed.Tree, 1));
            int nodes = 0;
            while (pending.TryPop(out var item))
            {
                if (item.Depth > 28 || ++nodes > 4096) throw Reject("RT-UNIT-LIMIT");
                foreach (var child in item.Node.Children) pending.Push((child, item.Depth + 1));
            }

            var mapped = NlsIrMapper.Map(source, parsed);
            if (NlsIrValidator.Validate(mapped).Any(d => d.Severity == NlsSeverity.Error))
                throw Reject("RT-IR-INVALID");
            var canonical = NlsIrSerializer.Serialize(mapped);
            var irSize = Encoding.UTF8.GetByteCount(canonical);
            _remainingBytes -= irSize;
            if (irSize > MaxIrBytes || _remainingBytes < 0) throw Reject("RT-UNIT-LIMIT");

            RuntimeResource? irFile = null;
            if (binding.IrPath is { } irPath)
            {
                irFile = Resource(irPath, "nls-ir");
                var json = Read(irFile, MaxIrBytes);
                var tree = JsonText.Read(json);
                if (!tree.Ok || tree.DuplicateKeyPaths.Count != 0) throw Reject("RT-IR-INVALID");
                try
                {
                    var supplied = NlsIrSerializer.Deserialize(json);
                    if (supplied.IrVersion != NlsIrDocument.CurrentIrVersion ||
                        supplied.SourceFile != binding.UnitPath || supplied.SourceText != source.Text ||
                        supplied.Language != frontend.Language ||
                        NlsIrValidator.Validate(supplied).Any(d => d.Severity == NlsSeverity.Error) ||
                        NlsIrSerializer.Serialize(supplied) != canonical)
                        throw Reject("RT-IR-INVALID");
                }
                catch (Exception ex) when (ex is not (RuntimeRejection or OutOfMemoryException))
                {
                    throw Reject("RT-IR-INVALID");
                }
            }
            var descriptor = new RuntimeUnit(id, unit.Id.Full, binding.UnitPath, frontend.Language,
                unit.SchemaVersion, mapped.IrVersion, unit.Fingerprint.Value, unit.SourceLocale, unit.SourceText);
            loaded.Add(unit.Id.Full, new(descriptor, canonical, irFile));
        }
        // Explicitly typed records require an application binding. Do not silently treat a
        // declared LanguageUnit as opaque because its language or formula was omitted.
        if (resources.Values.Any(r => r.Kind is "language-unit" or "nls-ir" && !bound.Contains(r.Path)))
            throw Reject("RT-UNIT-UNBOUND");
        return loaded;
    }
}
