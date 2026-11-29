/// ntl_keynorm(s) - normalization for matching: lowercase, keep only a-z0-9 ("Deltarune 60 FPS" → "deltarune60fps")
/// Use: match mods/ directory names (ForestPatch, TimelineForest, deltarune_60_fps)
/// against the Name/Id segments in the product's mods.json ("Forest Patch", "test.timelineforest", "Deltarune 60 FPS") -
/// differences in spaces, underscores, hyphens, dots and case are all flattened. Non-ASCII (Chinese directory names) is dropped, so there are no false matches.
var _s = string_lower(string(argument[0]));
var _o = "";
for (var _i = 1; _i <= string_length(_s); _i += 1)
{
    var _c = string_char_at(_s, _i);
    if (string_pos(_c, "abcdefghijklmnopqrstuvwxyz0123456789") > 0) _o += _c;
}
return _o;
