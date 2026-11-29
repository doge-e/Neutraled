-- Frostveil load example
-- Note: this is a real Kristal mod (mods/chapter5wr_windows) running inside the Neutraled Lua runtime
print("=== loading Frostveil ===")
local modDef = require("mods.chapter5wr_windows.mod")
Mod.info = { name = "Frostveil", id = "chapter_5_weird" }
Mod.name = "Frostveil"
local ok1 = pcall(function() Mod:init() end)
print("Mod:init() = " .. tostring(ok1))
local ok2 = pcall(function() Mod:postInit() end)
print("Mod:postInit() = " .. tostring(ok2))
print("flag wr_set = " .. tostring(Game:getFlag("wr_set")))
print("=== Frostveil ready ===")
