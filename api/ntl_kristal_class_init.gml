/// ntl_kristal_class_init() -- Kristal class system and base classes (Object / Sprite / Text / EnemyBattler etc.)
/// Implements Kristal's Class(include, id) convention with Neutraled's Lua metatables:
///   local MyClass, super = Class(Object)
///   function MyClass:init() super.init(self) ... end
ntl_log("kristal", "[class] 1 start");
if (!variable_global_exists("ntl_lua_globals")) { ntl_log("kristal", "[class] no globals"); return 0; }
var _g = global.ntl_lua_globals;
ntl_log("kristal", "[class] 2 globals ok");

// ---------- 1) _Class (hump-style base class) ----------
var _base = ntl_lua_table_new();
ntl_lua_table_set(_base, "init", ntl_lua_fn_host("__kr_noop"));
ntl_lua_table_set(_base, "update", ntl_lua_fn_host("__kr_noop"));
ntl_lua_table_set(_base, "draw", ntl_lua_fn_host("__kr_noop"));
ntl_lua_table_set(_base, "extend", ntl_lua_fn_host("__kr_class_extend"));
ntl_lua_table_set(_base, "__index", ntl_lua_table_new());   // Placeholder, actually set by extend
ntl_lua_table_set(_g, "_Class", _base);
ntl_log("kristal", "[class] 3 _Class ok");

// ---------- 2) Class(include, id) ----------
ntl_lua_table_set(_g, "Class", ntl_lua_fn_host("__kr_Class"));
ntl_log("kristal", "[class] 4 Class ok");

// ---------- 3) Engine base classes (all "empty shells", just need to be inheritable by Class) ----------
var _baseNames = ["Object", "Sprite", "Text", "Shape", "Actor", "Battler",
                  "EnemyBattler", "PartyBattler", "Bullet", "Arena", "Stage",
                  "World", "GameObject", "UIElement", "Frame", "Layout",
                  "Cutscene", "Wave", "Encounter", "Shop", "Light", "Shader"];
ntl_log("kristal", "[class] 5 building base classes: " + string(array_length(_baseNames)) + " total");
for (var _i = 0; _i < array_length(_baseNames); _i += 1)
{
    var _nm = _baseNames[_i];
    if (ntl_lua_table_get(_g, _nm) == undefined)
    {
        var _c = ntl_lua_table_new();
        var _ci = ntl_lua_table_new();
        ntl_lua_table_set(_ci, "init", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "update", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "draw", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "remove", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "addChild", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "setActor", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "setSprite", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "setColor", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "setText", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "getCharacter", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_ci, "addChild", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_c, "__index", _ci);
        ntl_lua_table_set(_c, "init", ntl_lua_fn_host("__kr_noop"));
        ntl_lua_table_set(_g, _nm, _c);
    }
}

// ---------- 4) Factory functions (Text(...) / Sprite(...) etc. create an instance when called directly) ----------
var _factories = ["Text", "Sprite", "Shape", "Frame", "Layout", "Object",
                  "Bullet", "Arena", "Cutscene", "Wave"];
// Note: these names are also base class tables -- in Kristal they can be inherited AND called (Class instances are callable)
// Here every base class table gets a __call metamethod so it can be used as a constructor
ntl_log("kristal", "[class] 6 base classes done, starting factories");
for (var _j = 0; _j < array_length(_factories); _j += 1)
{
    var _fn = _factories[_j];
    var _cls = ntl_lua_table_get(_g, _fn);
    if (_cls == undefined || !is_real(_cls)) continue;
    var _mt = ntl_lua_getmetatable(_cls);
    if (_mt == undefined || !is_real(_mt))
    {
        _mt = ntl_lua_table_new();
        ntl_lua_setmetatable(_cls, _mt);
    }
    ntl_lua_table_set(_mt, "__call", ntl_lua_fn_host("__kr_new_instance"));
}

ntl_log("kristal", "class system registered (Class + " + string(array_length(_baseNames)) + " base classes)");
return 1;