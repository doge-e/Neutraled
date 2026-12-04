using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>
/// Task 61: the resource families a stable identity can be built for. The names line up with
/// <see cref="ResourceCatalog.Categories"/> keys where a catalogue category exists, so the identity
/// layer and the read-only browser stay one vocabulary.
/// </summary>
public enum ResourceFamily
{
    Room = 0,
    Object = 1,
    Sprite = 2,
    Background = 3,
    Font = 4,
    Sound = 5,
    Script = 6,
    Code = 7,
    Shader = 8,
    Sequence = 9,
    Timeline = 10,
    Texture = 11,
    Path = 12,
}

/// <summary>
/// Which layer a resource came from. This mirrors the deploy order of <see cref="DataSourceKind"/>
/// (vanilla -> baseline/mod -> live), but stays a separate type: a data source answers "which data.win",
/// a resource layer answers "which copy of this resource wins". Override/Workspace are reserved for the
/// editor's own copies; Task 61 only builds an index from one parsed model and records the layer it was built for.
/// </summary>
public enum ResourceLayer
{
    Vanilla = 0,
    Mod = 1,
    Override = 2,
    Workspace = 3,
}

/// <summary>
/// Stable, index-free identity of one resource: family + source + exact model name.
///
/// Why not the array index: indexes shift on every reload/insert/delete and differ between a vanilla
/// snapshot and a deployed data.win, so an index is a view position, never an identity. Why the name and
/// not the object reference: a reference only lives as long as one <see cref="UndertaleData"/> instance,
/// while "the sprite named spr_face_susie_alt in this layer" survives a reload.
///
/// Consequence worth stating: two resources of the same family with the same name are the same identity
/// (the model cannot tell them apart semantically). <see cref="ResourceCatalogIndex.Duplicates"/> exposes
/// the colliding positions instead of silently hiding one of them.
///
/// <see cref="Source"/> is an open string on purpose. Today it is "game" or "mod:&lt;id&gt;"; a future
/// multi-runtime build can use "runtime:&lt;id&gt;" without changing the type or the Id format.
/// </summary>
public sealed class ResourceIdentity : IEquatable<ResourceIdentity>
{
    public const string GameSource = "game";

    public ResourceIdentity(ResourceFamily family, string? source, string? name)
    {
        Family = family;
        Source = string.IsNullOrWhiteSpace(source) ? GameSource : source.Trim().ToLowerInvariant();
        Name = name ?? string.Empty;
        FamilyKey = ResourceFamilies.CatalogKey(family);
        DisplayName = Name.Length == 0 ? "(unnamed)" : Name;
        Id = FamilyKey + "/" + Source + "/" + Name;
    }

    public ResourceFamily Family { get; }

    /// <summary>Layer/source identity, e.g. "game", "mod:demo", future "runtime:ut". Compared case-insensitively.</summary>
    public string Source { get; }

    /// <summary>The exact name in the model; empty for an unnamed resource (embedded texture pages).</summary>
    public string Name { get; }

    /// <summary>Stable textual id: family/source/name. Readable, sortable, and not an array index.</summary>
    public string Id { get; }

    /// <summary>Catalogue category key this family maps to (see <see cref="ResourceCatalog"/>).</summary>
    public string FamilyKey { get; }

    /// <summary>Name to show a person; unnamed resources are not hidden behind an empty string.</summary>
    public string DisplayName { get; }

    public bool Equals(ResourceIdentity? other) =>
        other is not null &&
        Family == other.Family &&
        string.Equals(Source, other.Source, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Name, other.Name, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as ResourceIdentity);

    public override int GetHashCode() =>
        HashCode.Combine(Family, StringComparer.OrdinalIgnoreCase.GetHashCode(Source), StringComparer.Ordinal.GetHashCode(Name));

    public override string ToString() => Id;
}

/// <summary>Family -> catalogue key mapping, in one place so the two vocabularies cannot drift.</summary>
public static class ResourceFamilies
{
    /// <summary>All families in declaration order (stable for CLI output and tests).</summary>
    public static readonly IReadOnlyList<ResourceFamily> All = Enum.GetValues<ResourceFamily>();

    /// <summary>Script and Code share the catalogue's "code" category, because that is how the browser lists them.</summary>
    public static string CatalogKey(ResourceFamily family) => family switch
    {
        ResourceFamily.Room => "rooms",
        ResourceFamily.Object => "objects",
        ResourceFamily.Sprite => "sprites",
        ResourceFamily.Background => "backgrounds",
        ResourceFamily.Font => "fonts",
        ResourceFamily.Sound => "sounds",
        ResourceFamily.Script => "code",
        ResourceFamily.Code => "code",
        ResourceFamily.Shader => "shaders",
        ResourceFamily.Sequence => "sequences",
        ResourceFamily.Timeline => "timelines",
        ResourceFamily.Texture => "textures",
        ResourceFamily.Path => "paths",
        _ => "unknown",
    };

    /// <summary>Members of one family, in model order, with the name the model stores (empty when unnamed).</summary>
    public static IEnumerable<(int Index, string Name)> Members(UndertaleData data, ResourceFamily family)
    {
        switch (family)
        {
            case ResourceFamily.Room:
                return Named(data.Rooms, r => r?.Name);
            case ResourceFamily.Object:
                return Named(data.GameObjects, o => o?.Name);
            case ResourceFamily.Sprite:
                return Named(data.Sprites, s => s?.Name);
            case ResourceFamily.Background:
                return Named(data.Backgrounds, b => b?.Name);
            case ResourceFamily.Font:
                return Named(data.Fonts, f => f?.Name);
            case ResourceFamily.Sound:
                return Named(data.Sounds, s => s?.Name);
            case ResourceFamily.Script:
                return Named(data.Scripts, s => s?.Name);
            case ResourceFamily.Code:
                return Named(data.Code, c => c?.Name);
            case ResourceFamily.Shader:
                return Named(data.Shaders, s => s?.Name);
            case ResourceFamily.Sequence:
                return Named(data.Sequences, q => q?.Name);
            case ResourceFamily.Timeline:
                return Named(data.Timelines, t => t?.Name);
            case ResourceFamily.Texture:
                return Named(data.EmbeddedTextures, t => t?.Name);
            case ResourceFamily.Path:
                return Named(data.Paths, p => p?.Name);
            default:
                return Array.Empty<(int, string)>();
        }
    }

    private static IEnumerable<(int Index, string Name)> Named<T>(IList<T>? list, Func<T, UndertaleString?> name)
    {
        if (list == null) yield break;
        for (int i = 0; i < list.Count; i++) yield return (i, name(list[i])?.Content ?? string.Empty);
    }
}

/// <summary>A name used by more than one resource position inside one family (a data defect the index reports, never hides).</summary>
public sealed record ResourceDuplicate(ResourceFamily Family, string Name, IReadOnlyList<int> Indexes);

/// <summary>One suspected rename found while comparing two indexes: same family and same position, different name.</summary>
public sealed record ResourceRename(ResourceIdentity Before, ResourceIdentity After, bool SameIndex);

/// <summary>
/// Index of every resource identity in one parsed model. Read-only and side-effect free: it never mutates
/// the model, never touches disk and holds no cache across data objects, so its lifetime is exactly the
/// <see cref="UndertaleData"/> it was built from.
///
/// Reload policy: identity is recovered by family + source + name. The index is a snapshot, so after a
/// reload the caller builds a new index and compares (<see cref="Compare"/>); positions are used only to
/// hint at renames, never to decide identity.
/// </summary>
public sealed class ResourceCatalogIndex
{
    private readonly List<ResourceIdentity>[] _byFamily;
    private readonly Dictionary<ResourceIdentity, List<int>> _byIdentity;
    private readonly List<ResourceDuplicate> _duplicates = new();
    private int _count;

    public ResourceCatalogIndex(UndertaleData data, ResourceLayer layer = ResourceLayer.Vanilla, string source = ResourceIdentity.GameSource)
    {
        Layer = layer;
        Source = string.IsNullOrWhiteSpace(source) ? ResourceIdentity.GameSource : source.Trim().ToLowerInvariant();
        _byFamily = NewFamilyLists();
        _byIdentity = new Dictionary<ResourceIdentity, List<int>>();
        var members = new List<(ResourceFamily Family, string Name)>();
        foreach (var family in ResourceFamilies.All)
            foreach (var (_, name) in ResourceFamilies.Members(data, family))
                members.Add((family, name));
        Build(members);
    }

    private ResourceCatalogIndex(ResourceLayer layer, string source, IEnumerable<(ResourceFamily Family, string Name)> members)
    {
        Layer = layer;
        Source = string.IsNullOrWhiteSpace(source) ? ResourceIdentity.GameSource : source.Trim().ToLowerInvariant();
        _byFamily = NewFamilyLists();
        _byIdentity = new Dictionary<ResourceIdentity, List<int>>();
        Build(members);
    }

    /// <summary>Builds an index from explicit members (tests and future multi-source merging; no UndertaleData needed).</summary>
    public static ResourceCatalogIndex FromMembers(ResourceLayer layer, string source, IEnumerable<(ResourceFamily Family, string Name)> members) =>
        new(layer, source, members);

    public ResourceLayer Layer { get; }

    public string Source { get; }

    /// <summary>Total number of resource positions in the index (duplicates count separately).</summary>
    public int Count => _count;

    /// <summary>Names shared by more than one position, ordered by family then name.</summary>
    public IReadOnlyList<ResourceDuplicate> Duplicates => _duplicates;

    private static List<ResourceIdentity>[] NewFamilyLists()
    {
        var lists = new List<ResourceIdentity>[ResourceFamilies.All.Count];
        for (int i = 0; i < lists.Length; i++) lists[i] = new List<ResourceIdentity>();
        return lists;
    }

    private void Build(IEnumerable<(ResourceFamily Family, string Name)> members)
    {
        foreach (var (family, name) in members)
        {
            if ((int)family < 0 || (int)family >= _byFamily.Length) continue;
            var identity = new ResourceIdentity(family, Source, name);
            var list = _byFamily[(int)family];
            int index = list.Count;
            list.Add(identity);
            if (!_byIdentity.TryGetValue(identity, out var positions))
                _byIdentity[identity] = positions = new List<int>();
            positions.Add(index);
            _count++;
        }
        foreach (var pair in _byIdentity.Where(p => p.Value.Count > 1)
                     .OrderBy(p => (int)p.Key.Family).ThenBy(p => p.Key.Name, StringComparer.Ordinal))
            _duplicates.Add(new ResourceDuplicate(pair.Key.Family, pair.Key.Name, pair.Value.ToArray()));
    }

    public int CountOf(ResourceFamily family) =>
        (int)family >= 0 && (int)family < _byFamily.Length ? _byFamily[(int)family].Count : 0;

    /// <summary>Identities of one family in model order (positions are the list indexes).</summary>
    public IReadOnlyList<ResourceIdentity> Members(ResourceFamily family) =>
        (int)family >= 0 && (int)family < _byFamily.Length ? _byFamily[(int)family] : Array.Empty<ResourceIdentity>();

    /// <summary>Primary position for a name, or false when the family has no such name.</summary>
    public bool TryGetPrimary(ResourceFamily family, string? name, out ResourceIdentity identity, out int index)
    {
        identity = null!;
        index = -1;
        if (string.IsNullOrEmpty(name)) return false;
        var list = Members(family);
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].Name, name, StringComparison.Ordinal))
            {
                identity = list[i];
                index = i;
                return true;
            }
        }
        return false;
    }

    /// <summary>Position of this identity (the first one when the name is duplicated), or false when it is gone.</summary>
    public bool TryResolve(ResourceIdentity? identity, out int index)
    {
        index = -1;
        if (identity == null) return false;
        if (!_byIdentity.TryGetValue(identity, out var positions) || positions.Count == 0) return false;
        index = positions[0];
        return true;
    }

    /// <summary>All positions carrying this identity (more than one only for a duplicated name).</summary>
    public IReadOnlyList<int> IndexesOf(ResourceIdentity? identity) =>
        identity != null && _byIdentity.TryGetValue(identity, out var positions) ? positions : Array.Empty<int>();

    /// <summary>
    /// Compares this snapshot with a newer one. Names decide unchanged/added/removed; a name that vanished
    /// while another appeared at the same position in the same family is reported as a suspected rename
    /// (SameIndex = true) and is not counted as added+removed.
    /// </summary>
    public ResourceCatalogDiff Compare(ResourceCatalogIndex newer)
    {
        ArgumentNullException.ThrowIfNull(newer);
        var unchanged = new List<ResourceIdentity>();
        var added = new List<ResourceIdentity>();
        var removed = new List<ResourceIdentity>();
        var renamed = new List<ResourceRename>();
        // A snapshot of another layer/source is a different set of resources: identical names must not be
        // reported as unchanged (that would merge a mod copy into the vanilla one), and a same-position name
        // difference is not a rename across layers.
        bool sameSource = Layer == newer.Layer && string.Equals(Source, newer.Source, StringComparison.OrdinalIgnoreCase);

        foreach (var family in ResourceFamilies.All)
        {
            var before = Members(family);
            var after = newer.Members(family);
            var afterIds = new HashSet<ResourceIdentity>(after);
            var beforeIds = new HashSet<ResourceIdentity>(before);

            var oldOnly = new List<(int Index, ResourceIdentity Identity)>();
            for (int i = 0; i < before.Count; i++)
            {
                if (afterIds.Contains(before[i])) unchanged.Add(before[i]);
                else oldOnly.Add((i, before[i]));
            }
            var newOnly = new List<(int Index, ResourceIdentity Identity)>();
            for (int i = 0; i < after.Count; i++)
            {
                if (beforeIds.Contains(after[i])) continue;
                newOnly.Add((i, after[i]));
            }

            if (!sameSource)
            {
                foreach (var oldItem in oldOnly) removed.Add(oldItem.Identity);
                foreach (var newItem in newOnly) added.Add(newItem.Identity);
                continue;
            }

            foreach (var oldItem in oldOnly)
            {
                int match = newOnly.FindIndex(n => n.Index == oldItem.Index);
                if (match >= 0)
                {
                    renamed.Add(new ResourceRename(oldItem.Identity, newOnly[match].Identity, true));
                    newOnly.RemoveAt(match);
                }
                else removed.Add(oldItem.Identity);
            }
            foreach (var newItem in newOnly) added.Add(newItem.Identity);
        }

        return new ResourceCatalogDiff(unchanged, added, removed, renamed);
    }
}

/// <summary>The result of comparing two catalog snapshots. Lists are stable (family order, then model order).</summary>
public sealed class ResourceCatalogDiff
{
    public ResourceCatalogDiff(
        IReadOnlyList<ResourceIdentity> unchanged,
        IReadOnlyList<ResourceIdentity> added,
        IReadOnlyList<ResourceIdentity> removed,
        IReadOnlyList<ResourceRename> renamed)
    {
        Unchanged = unchanged;
        Added = added;
        Removed = removed;
        Renamed = renamed;
    }

    public IReadOnlyList<ResourceIdentity> Unchanged { get; }
    public IReadOnlyList<ResourceIdentity> Added { get; }
    public IReadOnlyList<ResourceIdentity> Removed { get; }
    public IReadOnlyList<ResourceRename> Renamed { get; }

    public bool IsEmpty => Added.Count == 0 && Removed.Count == 0 && Renamed.Count == 0;
}
