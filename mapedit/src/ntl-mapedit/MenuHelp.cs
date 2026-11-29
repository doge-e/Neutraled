using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace NtlMapEdit;

/// <summary>
/// P1-12: a one-line description for each menu item (what it does + when to use it).
/// Kept in one table instead of adding a parameter to every <see cref="Theme.Item"/> call: there are over a hundred menu items,
/// and scattered ToolTipText assignments make it hard both to spot gaps and to revise the wording. BuildMenu calls <see cref="Apply"/> once at the end, which spreads them recursively.
/// Items not in the table (dynamic text: undo/redo with the command name, the recently opened path, Chapter N) are set where they are created;
/// <see cref="Apply"/> does not overwrite an existing description.
/// </summary>
public static class MenuHelp
{
    /// <summary>Text -> description. The key is the menu text with the &amp; mnemonic removed.</summary>
    private static readonly Dictionary<string, string> Tips = new(StringComparer.Ordinal)
    {
        // ---- Menu header ------------------------------------------------
        ["File(F)"] = "Open / save data.win, switch the game chapter, recent files and exit.",
        ["Edit(E)"] = "Undo/redo, selection and clipboard, plus shortcut and undo-limit settings.",
        ["Room(R)"] = "Create / duplicate / rename / delete rooms, layer management and room image export.",
        ["View(V)"] = "Zoom, grid and snapping, helper objects, autotile, bulk layer show/hide and layer lock.",
        ["Battle(B)"] = "Attach battle / dialogue / story to entities, plus Mod settings, generation and export.",
        ["Help(H)"] = "Full shortcut and operation reference, and version info.",

        // ---- File -------------------------------------------------------
        ["Open data.win..."] = "Pick a data.win (or any .win) to open. Before editing, confirm it belongs to the chapter you want to change: game files are savable, the vanilla baseline under backup is read-only.",
        ["Open Recent"] = "Files opened successfully (up to 8). Entries that fail to open are removed from the list automatically, without a popup.",
        ["Save"] = "Write the current changes back to the open data.win (auto backup first; saving again within 5 minutes does not stack another backup). Baseline files are refused.",
        ["Save As..."] = "Write the current data to another file, leaving the original untouched. Use it to make a copy of your changes.",
        ["Reload"] = "Discard unsaved changes and re-read the current file from disk. Asks for confirmation when there are unsaved changes.",
        ["Exit"] = "Close the editor. Warns when there are unsaved changes; unsaved work is never dropped silently.",

        // ---- Edit -------------------------------------------------------
        ["Undo"] = "Revert the previous edit (the command is shown, e.g. undo place 12 tiles). Opening a room does not clear the undo history.",
        ["Redo"] = "Restore the step that was just undone. Making a new edit clears the redo history.",
        ["Delete Selection"] = "Delete the selected instances (or selected tile cells) on the canvas. Undo can bring them back.",
        ["Select All Instances"] = "Select every instance in the current room (hidden and locked layers are skipped); a common starting point for bulk property edits.",
        ["Invert Instance Selection"] = "Select every visible instance outside the current selection; select what you want to keep first, then invert, for bulk exclusions.",
        ["Deselect"] = "Clear the current instance / tile selection. Esc does the same.",
        ["Cut"] = "Copy the selected instances to the clipboard and delete them from the room; pasting creates them with new IDs.",
        ["Copy"] = "Copy the selected instances to the internal clipboard (the system clipboard is not touched); paste works across rooms.",
        ["Paste"] = "Paste the internal clipboard's instances into the current room, assigning new instance IDs automatically.",
        ["Duplicate"] = "Copy the selected instances in place (slightly offset, with the copies selected); the easiest way to lay out repeated decoration.",
        ["Edit This Room's Vanilla Dialogue (text overrides)..."] = "Replace this room's vanilla dialogue text (the story structure is not changed); commonly used to fix typos or localize.",
    ["Search Entities by Dialogue Line (vanilla reverse lookup)..."] = "Type a line you saw in the game to find which object and which event it comes from, jump to the room that places it and select that entity.",
        ["View Dialogue Flow by Script (cross-object)..."] = "Expand the command streams (c_speaker / c_msgsetloc / c_walk…) in this room's object events into cards in code order: with portraits, so a stretch of story reads straight through; the top-left dropdown switches object, double-clicking a card returns to the dialogue editor.",
        ["Keyboard Shortcuts..."] = "Change the key bound to each editor command (applies immediately, written to %APPDATA%\\Neutraled\\mapedit-keys.json); the same entry in the Help menu opens the full shortcut and operation reference (selection, tiles, layers, battle, etc.).",
        ["Undo Limit..."] = "Set how many undo steps to keep (10–1000, default 100). Lowering it discards the extra old history immediately.",

        // ---- Room -------------------------------------------------------
        ["New Room (copy current)..."] = "Create a room using the current room as a template (layers and instances are copied). Use it when the layout should be close to an existing room.",
        ["New Empty Room..."] = "Create an empty room with only the base layers and the room size, and build it from scratch.",
        ["Copy Current Room"] = "Duplicate the current room and append it to the room list (no dialog); the quick way to make a variant.",
        ["Rename Room..."] = "Change the room's resource name in data.win. Note: after renaming, other places (doors, door chains, code that refers to the room) still point at the old name and will not find the room — do not rename if you only want a different display.",
        ["Delete Room"] = "Deleting the room also removes it from the player's flow order (saved into the Mod as removeFromOrder). Other rooms' doorRoom may still point at it, so check the door chain first.",
        ["Restore Room to Flow Order"] = "Put a removed room back into the player's flow order at its original position.",
        ["Export Room Image..."] = "Export the current room as a PNG at 1× full size (a clean image by default; grid and helper markers can be included when needed).",
        ["Layer"] = "Create / rename / reorder / delete layers. Layer depth decides what draws on top.",
        ["New Instance Layer"] = "Add an instance layer (holds object instances). New entities go into the target layer by default.",
        ["New Tile Layer"] = "Add a native GMS2 tile layer (paint tiles directly, participates in autotile).",
        ["Rename Layer..."] = "Change the layer's name in data.win; flows that refer to that layer name are affected.",
        ["Move Layer Up"] = "Move the current layer one step forward (closer to the surface the player sees).",
        ["Move Layer Down"] = "Move the current layer one step back (closer to the background).",
        ["Delete Layer"] = "Delete the current layer and everything on it. Check first that it holds no instance or tile you still need.",

        // ---- View -------------------------------------------------------
        ["Fit to Window"] = "Zoom so the room content just fits (based on the content bounding box when entities extend beyond the room). F does the same.",
        ["Actual Size"] = "Zoom back to 100% (1 screen pixel = 1 room pixel); use it to check pixel-exact positions.",
        ["Zoom In"] = "Zoom the view in (the mouse wheel works too).",
        ["Zoom Out"] = "Zoom the view out (the mouse wheel works too).",
        ["Show Grid"] = "Overlay grid lines to help alignment; they are never written to exported images.",
        ["Snap to Grid"] = "Round to the grid size while dragging / placing; turn it on for tidy layouts.",
        ["Show Helpers"] = "Show the helper instances marked invisible in their object definition (triggers, colliders, etc.); use it when debugging interactions.",
        ["Autotile (fill neighboring empty cells by rule after a stroke)"] = "When on, painting (including dragging and the paint bucket) fills empty cells in the 8-neighborhood by rule. Off by default, and existing tiles are never overwritten; rules are configured in Tile palette → Set as autotile…",
        ["Learn Autotile Rules from Selection..."] = "Infer adjacency rules from the current room's native tile layout: select an area (no selection = the whole layer), turn frequent adjacencies into constraints and save them into the tileset rules JSON.",
        ["Show All Tile Layers"] = "Toggle every tile layer of the current room between all shown / all hidden (lock state is not affected).",
        ["Show All Instance Layers"] = "Toggle every instance layer of the current room between all shown / all hidden (lock state is not affected).",
        ["Lock All Layers"] = "Lock every layer of the current room: the canvas no longer responds to select / drag / erase / place. Session state only — nothing is written to data.win and it is not part of undo.",
        ["Unlock All Layers"] = "Unlock every layer of the current room (selections dropped while locked are not restored automatically).",
        ["Re-render"] = "Clear the room render cache and redraw. Click it when the view lags behind your edits.",
        ["Sort Rooms by Story Flow"] = "Group the room list by the player's flow order (main + side); when off, the resource order in data.win is used.",
        ["Resource Browser (read-only)..."] = "Browse the object / sprite / room and other resources in data.win (read-only); use it to look up resource names and IDs.",
        ["Code Workspace (live scripts)"] = "F8: switch the center area to the code workspace and edit Neutraled live scripts (syntax highlighting, line numbers, completion, live dr-api.log). Ctrl+S saves the script, not data.win. Vanilla code (read-only) at the top of the left tree is the vanilla logic decompiled from the current data.win: click Export vanilla to generate it (in the background, cached per chapter to %APPDATA%\\Neutraled\\mapedit\\vanilla), double-click opens it read-only and Ctrl+S never writes to disk; the filter box filters by file name, and Search vanilla searches full text and jumps to the line on double-click.",

        // ---- Battle -----------------------------------------------------
        ["Edit Selected Entity's Battle..."] = "Attach a battle to the selected entity (enemy group, turn setup, etc.). If no entity is selected it asks you to select one first.",
        ["Edit Selected Entity's Dialogue..."] = "Attach dialogue to the selected entity (text, speaker, options).",
        ["Edit Selected Entity's Cutscene..."] = "Attach a story script (event sequence) to the selected entity.",
        ["Edit This Room's Vanilla Dialogue..."] = "Replace this room's vanilla dialogue text (the story structure is not changed).",
        ["All Battles..."] = "List every configured battle for central review and editing.",
        ["All Dialogues..."] = "List every configured dialogue.",
        ["All Cutscenes..."] = "List every configured cutscene (story script).",
        ["Mod Settings..."] = "Edit the Mod metadata (name, author, version, etc.); it is written into the manifest when the Mod is generated.",
        ["Auto-generate Mod on Save"] = "When checked, every save of data.win also regenerates the Mod package, saving a manual step.",
        ["Regenerate Mod Now..."] = "Regenerate the Mod package from the current configuration right away (data.win is not saved).",
        ["Mods Manifest (mods.json)..."] = "View / edit which Mods are registered in mods.json and their load order.",
        ["Save Battle Config (sidecar only)"] = "Write only the battle / dialogue / story configuration into sidecar files, not into data.win.",
        ["Export .ntlmod..."] = "Package the current configuration into an .ntlmod file for distribution or installation on another machine.",
        ["Install .ntlmod into mods/..."] = "Unpack the .ntlmod package into the game's mods/ directory and register it in mods.json.",

        // ---- Help -------------------------------------------------------
        ["About"] = "Version and implementation notes.",
    };

    /// <summary>Number of entries in the table (for the self-test: ensures coverage was not accidentally deleted).</summary>
    public static int Count => Tips.Count;

    public static IReadOnlyDictionary<string, string> All => Tips;

    /// <summary>Strips the &amp; mnemonic to get text matching the table keys.</summary>
    public static string Normalize(string? text) => (text ?? string.Empty).Replace("&", string.Empty);

    public static bool TryTip(string? text, out string tip) => Tips.TryGetValue(Normalize(text), out tip!);

    /// <summary>
    /// Recursively spreads descriptions over menu items: written only when the item is in the table and has no description yet (never overwrites the more specific wording set where the item was created).
    /// Returns how many items were filled in, so callers can chase "a menu was added but the table forgot it".
    /// </summary>
    public static int Apply(ToolStripItemCollection? items)
    {
        if (items == null) return 0;
        int applied = 0;
        foreach (ToolStripItem item in items)
        {
            if (item is ToolStripSeparator) continue;
            if (string.IsNullOrEmpty(item.ToolTipText) && TryTip(item.Text, out var tip))
            {
                item.ToolTipText = tip;
                applied++;
            }
            if (item is ToolStripMenuItem mi && mi.DropDownItems.Count > 0)
                applied += Apply(mi.DropDownItems);
        }
        return applied;
    }
}
