/// ntl_kristal_battle_init() -- bridge to Kristal's battle/dialogue system
///
/// Kristal's battle API:
///   Game.battle                     current battle
///   Game.battle:getEnemy(name)      fetch an enemy
///   Game.battle.enemies             enemy list
///   Game.battle:addWave(wave)       add a wave
///   Game.battle:setState(state)
///   Game:startEncounter(encounter)  start an encounter
///   Game.world:startCutscene(fn)    start a cutscene
///
/// dialogue API:
///   Text(text, x, y)                create a text object
///   Game.world:say(...)             show dialogue
///   Textbox                         text box
if (!variable_global_exists("ntl_lua_globals")) return 0;
var _g = global.ntl_lua_globals;

// ---------- Game.battle ----------
var _game = ntl_lua_table_get(_g, "Game");
if (_game == undefined || !is_real(_game)) return 0;

var _battle = ntl_lua_table_new();
ntl_lua_table_set(_battle, "enemies", ntl_lua_table_new());
ntl_lua_table_set(_battle, "party", ntl_lua_table_new());
ntl_lua_table_set(_battle, "turn", 0);
ntl_lua_table_set(_battle, "state", "NONE");
ntl_lua_table_set(_battle, "waves", ntl_lua_table_new());

// getEnemy
var _ge = ntl_lua_table_new();
ntl_lua_table_set(_ge, "_ntlfn", 1);
ntl_lua_table_set(_ge, "_ntlctrl", "__krfn");
ntl_lua_table_set(_ge, "_krname", "__kr_battle_getEnemy");
ntl_lua_index_set(_battle, "getEnemy", _ge);

// addWave
var _aw = ntl_lua_table_new();
ntl_lua_table_set(_aw, "_ntlfn", 1);
ntl_lua_table_set(_aw, "_ntlctrl", "__krfn");
ntl_lua_table_set(_aw, "_krname", "__kr_battle_addWave");
ntl_lua_index_set(_battle, "addWave", _aw);

ntl_lua_index_set(_game, "battle", _battle);

// ---------- Game:startEncounter ----------
var _se = ntl_lua_table_new();
ntl_lua_table_set(_se, "_ntlfn", 1);
ntl_lua_table_set(_se, "_ntlctrl", "__krfn");
ntl_lua_table_set(_se, "_krname", "__kr_startEncounter");
ntl_lua_index_set(_game, "startEncounter", _se);

// ---------- Game.world:startCutscene ----------
var _world = ntl_lua_index_get(_game, "world");
if (_world != undefined && is_real(_world))
{
    var _sc = ntl_lua_table_new();
    ntl_lua_table_set(_sc, "_ntlfn", 1);
    ntl_lua_table_set(_sc, "_ntlctrl", "__krfn");
    ntl_lua_table_set(_sc, "_krname", "__kr_startCutscene");
    ntl_lua_index_set(_world, "startCutscene", _sc);

    // say: show dialogue (using our console + on-screen text)
    var _say = ntl_lua_table_new();
    ntl_lua_table_set(_say, "_ntlfn", 1);
    ntl_lua_table_set(_say, "_ntlctrl", "__krfn");
    ntl_lua_table_set(_say, "_krname", "__kr_world_say");
    ntl_lua_index_set(_world, "say", _say);
}

ntl_log("kristal", "Battle/dialogue system bridged (Game.battle / startEncounter / world:say / startCutscene)");
return 1;
