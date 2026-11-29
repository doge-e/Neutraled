-- Report the frame number every 600 frames (demonstrates the on_frame event and the arg parameter)
local f = arg
if f == nil then f = 0 end
if f > 0 and f % 600 == 0 then
    print("[LuaDemo] frame " .. f)
end
