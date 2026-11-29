-- Neutraled demo
print("=== Neutraled ===")
local ok = pcall(function() return require("mods.chapter5wr_windows.mod") end)
print("Kristal mod: " .. tostring(ok))
if Mod then
    Mod.info = { name = "Frostveil" }
    Mod.name = "Frostveil"
    pcall(function() Mod:init() end)
    pcall(function() Mod:postInit() end)
end
-- WARNING: do not auto-load the demo map here: it would shadow the **chapter selector** (it takes over the root room too),

--   and the player would never see the chapter list. To try the map at runtime, run this manually in the console:

--       ntl_player_test("before_palace")

-- (verified: auto-calling it makes the game start to a black screen with a single character instead of the chapter selector)
print("=== ready ===")
