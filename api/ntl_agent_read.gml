/// ntl_agent_read(path) -- read the whole file (BOM stripped). Returns an empty string when it does not exist.
/// Reuses ntl_live_file_read: it already handles the BOM (the trap of 23 out of 74 mods shipping a mod.json with a BOM).
return ntl_live_file_read(argument[0]);
