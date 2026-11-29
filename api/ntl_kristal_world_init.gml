/// ntl_kristal_world_init() -- map Kristal's Game.world onto the Neutraled object manager
///
/// the core API of Kristal's level system:
///   Game.world:addChild(obj)          add to the scene
///   Game.world:removeChild(obj)       remove
///   Game.world:getCharacter(name)     get a party character
///   Game.world.characters             character list
///   Game.world:hasCharacter(name)
///   Game.world:getSolid(x, y)         collision query
///   Game.world:detect(x, y, w, h)     area detection
///
/// we wire it to:
///   - ntl_obj_* (the object instance manager)
///   - the map collision system (ntl_map_collide)
var _g = global.ntl_lua_globals;
if (_g == undefined) return 0;

var _world = ntl_lua_table_get(_g, "Game");
if (_world == undefined || !is_real(_world)) return 0;
var _worldTbl = ntl_lua_index_get(_world, "world");
if (_worldTbl == undefined || !is_real(_worldTbl))
{
    _worldTbl = ntl_lua_table_new();
    ntl_lua_index_set(_world, "world", _worldTbl);
}

// ---- addChild: add to the object manager ----
var _add = ntl_lua_table_new();
ntl_lua_table_set(_add, "_ntlfn", 1);
ntl_lua_table_set(_add, "_ntlctrl", "__krfn");
ntl_lua_table_set(_add, "_krname", "__kr_world_addChild");
ntl_lua_index_set(_worldTbl, "addChild", _add);

// ---- removeChild ----
var _rem = ntl_lua_table_new();
ntl_lua_table_set(_rem, "_ntlfn", 1);
ntl_lua_table_set(_rem, "_ntlctrl", "__krfn");
ntl_lua_table_set(_rem, "_krname", "__kr_world_removeChild");
ntl_lua_index_set(_worldTbl, "removeChild", _rem);

// ---- getCharacter: find the real character instance in the game ----
var _gc = ntl_lua_table_new();
ntl_lua_table_set(_gc, "_ntlfn", 1);
ntl_lua_table_set(_gc, "_ntlctrl", "__krfn");
ntl_lua_table_set(_gc, "_krname", "__kr_world_getCharacter");
ntl_lua_index_set(_worldTbl, "getCharacter", _gc);

ntl_lua_index_set(_worldTbl, "hasCharacter", _gc);

// ---- collision query ----
var _solid = ntl_lua_table_new();
ntl_lua_table_set(_solid, "_ntlfn", 1);
ntl_lua_table_set(_solid, "_ntlctrl", "__krfn");
ntl_lua_table_set(_solid, "_krname", "__kr_world_getSolid");
ntl_lua_index_set(_worldTbl, "getSolid", _solid);

// ---- character list ----
var _chars = ntl_lua_table_new();
ntl_lua_index_set(_worldTbl, "characters", _chars);

// ---- common flags ----
ntl_lua_index_set(_worldTbl, "can_open_menu", 1);
ntl_lua_index_set(_worldTbl, "isDarkWorld", 1);
ntl_lua_index_set(_worldTbl, "map", ntl_lua_table_new());

ntl_log("kristal", "Game.world mapped (addChild / removeChild / getCharacter / getSolid)");
return 1;
