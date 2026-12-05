using UndertaleModLib;
using UndertaleModLib.Models;

namespace NtlMapEdit;

/// <summary>Resource families a sequence keyframe can name.</summary>
internal enum SequenceReferenceKind
{
    Sprite,
    Object,
    Sound,
    Sequence,
}

/// <summary>
/// One resource reference found inside a sequence track. <paramref name="TrackPath"/> is a human-readable
/// track path, and <paramref name="Nested"/> marks a sequence -> sequence reference (composition, therefore
/// indirect). Nothing here invents room coordinates.
/// </summary>
internal sealed record SequenceReference(
    string SequenceName,
    SequenceReferenceKind Kind,
    string TargetName,
    string TrackPath,
    int KeyframeIndex,
    int ChannelIndex,
    bool Nested);

/// <summary>
/// One place a sequence is used by a room. A room-level sequence has no stored position and therefore keeps
/// null coordinates; an asset-layer sequence keeps its stored X/Y.
/// </summary>
internal sealed record SequencePlacement(
    string RoomName,
    string LayerName,
    int LayerIndex,
    int PlacementIndex,
    bool AssetLayer,
    string SequenceName,
    float? X,
    float? Y);

/// <summary>Read-only sequence scan result, including cycles observed between nested sequences.</summary>
internal sealed class SequenceScanReport
{
    public SequenceScanReport(
        IReadOnlyList<SequenceReference> references,
        IReadOnlyList<SequencePlacement> placements,
        int sequences,
        int tracks,
        int unresolved,
        int unresolvedPlacements,
        IReadOnlyList<string> cycles)
    {
        References = references;
        Placements = placements;
        Sequences = sequences;
        Tracks = tracks;
        Unresolved = unresolved;
        UnresolvedPlacements = unresolvedPlacements;
        Cycles = cycles;
    }

    public IReadOnlyList<SequenceReference> References { get; }
    public IReadOnlyList<SequencePlacement> Placements { get; }
    public int Sequences { get; }
    public int Tracks { get; }
    public int Unresolved { get; }
    public int UnresolvedPlacements { get; }
    public IReadOnlyList<string> Cycles { get; }
}

/// <summary>
/// Task 65 sequence scan. It walks the parsed sequence tracks and keyframes, maps graphic / instance / audio
/// / sequence keyframes back to resource identities, and records sequence placements on rooms. Nested
/// sequences are followed once (a visited set protects against cycles), and a cycle is reported rather than
/// rejected. This is a model scan: it neither plays a sequence nor modifies data.win.
/// </summary>
internal static class SequenceScanner
{
    public static SequenceScanReport Scan(UndertaleData? data)
        => Scan(data?.Sequences, data?.Sprites, data?.GameObjects, data?.Sounds, data?.Rooms);

    public static SequenceScanReport Scan(
        IEnumerable<UndertaleSequence>? sequences,
        IEnumerable<UndertaleSprite>? sprites,
        IEnumerable<UndertaleGameObject>? objects,
        IEnumerable<UndertaleSound>? sounds,
        IEnumerable<UndertaleRoom>? rooms)
    {
        var sequenceList = sequences?.Where(s => s != null).ToList() ?? new List<UndertaleSequence>();
        var sequenceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var sequence in sequenceList)
        {
            string name = GameData.Name(sequence.Name);
            if (name.Length > 0) sequenceNames.Add(name);
        }
        var spriteNames = NamesOf(sprites, s => s?.Name);
        var objectNames = NamesOf(objects, o => o?.Name);
        var soundNames = NamesOf(sounds, s => s?.Name);

        var references = new List<SequenceReference>();
        var adjacency = new Dictionary<UndertaleSequence, List<UndertaleSequence>>();
        int tracks = 0;
        int unresolved = 0;

        foreach (var sequence in sequenceList)
        {
            string sequenceName = GameData.Name(sequence.Name);
            if (sequenceName.Length == 0) continue;
            if (sequence.Tracks == null) continue;
            for (int i = 0; i < sequence.Tracks.Count; i++)
                WalkTrack(sequence, sequence.Tracks[i], string.Empty, i, sequenceName,
                    spriteNames, objectNames, soundNames, sequenceNames,
                    references, adjacency, ref tracks, ref unresolved);
        }

        var placements = new List<SequencePlacement>();
        int unresolvedPlacements = 0;
        if (rooms != null)
            foreach (var room in rooms)
            {
                if (room == null) continue;
                string roomName = GameData.Name(room.Name);

                var roomSequences = room.Sequences;
                if (roomSequences != null)
                    for (int i = 0; i < roomSequences.Count; i++)
                    {
                        var sequence = roomSequences[i]?.Resource;
                        string sequenceName = GameData.Name(sequence?.Name);
                        if (roomName.Length == 0 || sequence == null || sequenceName.Length == 0 ||
                            !sequenceNames.Contains(sequenceName))
                        {
                            unresolvedPlacements++;
                            continue;
                        }
                        placements.Add(new SequencePlacement(roomName, string.Empty, -1, i, false,
                            sequenceName, null, null));
                    }

                if (room.Layers == null) continue;
                for (int l = 0; l < room.Layers.Count; l++)
                {
                    var layer = room.Layers[l];
                    var instances = layer?.AssetsData?.Sequences;
                    if (instances == null) continue;
                    string layerName = GameData.Name(layer.LayerName);
                    for (int i = 0; i < instances.Count; i++)
                    {
                        var instance = instances[i];
                        string sequenceName = GameData.Name(instance?.Sequence?.Name);
                        if (roomName.Length == 0 || instance?.Sequence == null || sequenceName.Length == 0 ||
                            !sequenceNames.Contains(sequenceName))
                        {
                            unresolvedPlacements++;
                            continue;
                        }
                        placements.Add(new SequencePlacement(roomName, layerName, l, i, true,
                            sequenceName, (float)instance.X, (float)instance.Y));
                    }
                }
            }

        var cycles = FindCycles(sequenceList, adjacency);
        return new SequenceScanReport(references, placements, sequenceNames.Count, tracks,
            unresolved, unresolvedPlacements, cycles);
    }

    private static HashSet<string> NamesOf<T>(IEnumerable<T>? items, Func<T, UndertaleString?> name)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (items == null) return set;
        foreach (var item in items)
        {
            if (item == null) continue;
            string value = GameData.Name(name(item));
            if (value.Length > 0) set.Add(value);
        }
        return set;
    }

    private static void WalkTrack(
        UndertaleSequence sequence,
        UndertaleSequence.Track? track,
        string parentPath,
        int index,
        string sequenceName,
        HashSet<string> spriteNames,
        HashSet<string> objectNames,
        HashSet<string> soundNames,
        HashSet<string> sequenceNames,
        List<SequenceReference> references,
        Dictionary<UndertaleSequence, List<UndertaleSequence>> adjacency,
        ref int tracks,
        ref int unresolved)
    {
        if (track == null) return;
        tracks++;
        string label = GameData.Name(track.Name);
        if (label.Length == 0) label = "track " + index;
        string path = parentPath.Length == 0 ? label : parentPath + " / " + label;

        switch (track.Keyframes)
        {
            case UndertaleSequence.GraphicKeyframes graphic:
                ScanKeyframes(graphic.List, sequenceName, path, SequenceReferenceKind.Sprite,
                    spriteNames, data => GameData.Name(data.Resource?.Resource?.Name),
                    references, ref unresolved);
                break;
            case UndertaleSequence.InstanceKeyframes instance:
                ScanKeyframes(instance.List, sequenceName, path, SequenceReferenceKind.Object,
                    objectNames, data => GameData.Name(data.Resource?.Resource?.Name),
                    references, ref unresolved);
                break;
            case UndertaleSequence.AudioKeyframes audio:
                ScanKeyframes(audio.List, sequenceName, path, SequenceReferenceKind.Sound,
                    soundNames, data => GameData.Name(data.Resource?.Resource?.Name),
                    references, ref unresolved);
                break;
            case UndertaleSequence.SequenceKeyframes nested:
                ScanKeyframes(nested.List, sequenceName, path, SequenceReferenceKind.Sequence,
                    sequenceNames, data => GameData.Name(data.Resource?.Resource?.Name),
                    references, ref unresolved, sequence, adjacency, data => data.Resource?.Resource);
                break;
        }

        if (track.Tracks == null) return;
        for (int i = 0; i < track.Tracks.Count; i++)
            WalkTrack(sequence, track.Tracks[i], path, i, sequenceName, spriteNames, objectNames, soundNames,
                sequenceNames, references, adjacency, ref tracks, ref unresolved);
    }

    private static void ScanKeyframes<T>(
        UndertaleSimpleList<UndertaleSequence.Keyframe<T>>? frames,
        string sequenceName,
        string trackPath,
        SequenceReferenceKind kind,
        HashSet<string> knownNames,
        Func<T, string> targetName,
        List<SequenceReference> references,
        ref int unresolved,
        UndertaleSequence? owner = null,
        Dictionary<UndertaleSequence, List<UndertaleSequence>>? adjacency = null,
        Func<T, UndertaleSequence?>? sequenceTarget = null)
        where T : UndertaleObject, new()
    {
        if (frames == null) return;
        for (int k = 0; k < frames.Count; k++)
        {
            var frame = frames[k];
            if (frame?.Channels == null) continue;
            for (int c = 0; c < frame.Channels.Count; c++)
            {
                var channel = frame.Channels[c];
                if (channel == null) continue;
                string name = targetName(channel.Value);
                if (name.Length == 0 || !knownNames.Contains(name))
                {
                    unresolved++;
                    continue;
                }
                references.Add(new SequenceReference(sequenceName, kind, name, trackPath, k, channel.Channel,
                    kind == SequenceReferenceKind.Sequence));
                if (kind == SequenceReferenceKind.Sequence && owner != null && adjacency != null)
                {
                    // The keyframe value is a ResourceData whose payload is the target sequence; it is not
                    // the sequence itself, so cycle detection must go through the resolver.
                    var target = sequenceTarget?.Invoke(channel.Value);
                    if (target != null)
                    {
                        if (!adjacency.TryGetValue(owner, out var next))
                            adjacency[owner] = next = new List<UndertaleSequence>();
                        next.Add(target);
                    }
                }
            }
        }
    }

    private static IReadOnlyList<string> FindCycles(
        IEnumerable<UndertaleSequence> sequences,
        Dictionary<UndertaleSequence, List<UndertaleSequence>> adjacency)
    {
        var state = new Dictionary<UndertaleSequence, int>();
        var stack = new List<UndertaleSequence>();
        var cycles = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Visit(UndertaleSequence node)
        {
            state[node] = 1;
            stack.Add(node);
            if (adjacency.TryGetValue(node, out var next))
                foreach (var target in next)
                {
                    state.TryGetValue(target, out int targetState);
                    if (targetState == 1)
                    {
                        int start = stack.IndexOf(target);
                        if (start >= 0)
                        {
                            var names = stack.Skip(start).Select(s => GameData.Name(s.Name)).ToList();
                            names.Add(GameData.Name(target.Name));
                            string text = string.Join(" -> ", names);
                            if (seen.Add(text)) cycles.Add(text);
                        }
                    }
                    else if (targetState == 0)
                    {
                        Visit(target);
                    }
                }
            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
        }

        foreach (var sequence in sequences)
        {
            state.TryGetValue(sequence, out int current);
            if (current == 0) Visit(sequence);
        }
        return cycles;
    }
}