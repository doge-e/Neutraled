# Neutraled lightweight index (shipped with the package)

One file per chapter, content: **room -> object -> dialogue key list** (no body text).

Uses:
- Editor (MER) quickly sees "which interactive objects this room has and what their text keys are"
- Runtime / third-party tools look up text by key (together with `ntl_set_lang_string` / `scr_84_get_lang_string`)
- Mod authors locate the text they want to override

**Body data is not in this directory** (too large). For the full data (body text in every language, condition, event positions) see the separate full data package, or generate it yourself with `ntl-gui.exe mapedit vanilla-scan` / `p4/tools/build_room_index.py`.

Fields:
- `rooms[].name/idx/w/h`
- `rooms[].objects[].name/count` (count = number of instances of that object in the room)
- `rooms[].objects[].keys[]` (dialogue keys of that object, in source order)
- `rooms[].objects[].inter` (number of entries with isInteraction=true, i.e. the ones the player can trigger)

key format: `<object or script name>_slash_<event or function>_gml_<source line>_<which string on that line>`.
See `docs/AGENT_PROTOCOL.md` and `docs/CHAPTER_DEV.md` for details.
