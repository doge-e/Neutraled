/// ntl_agent_tick() -- the Agent mode main loop (every frame, called at the very start of Step_1)
/// Design points:
///  - mode.flag exists = the agent has taken over; deleting it exits (checked every 15 frames to avoid a file_exists call on every frame)
///  - exclusive by default: every real key is swallowed and only virtual keys take effect (the player cannot operate the game)
///  - F12 hands control back / takes it again manually (edge detection uses keyboard_check_direct to bypass the console guard)
///  - heartbeat: the agent rewrites heartbeat.txt every 500ms; 30 seconds without a change lifts exclusivity automatically (so an agent crash cannot lock the player out)
///  - inbox is polled every 3 frames (20Hz); state is written every 60 frames (1Hz)

if (!variable_global_exists("ntl_agent_frame"))
{
    global.ntl_agent_frame = 0;
    global.ntl_agent_boot = string(floor(random(1) * 100000000));
    global.ntl_agent_on = 0;
    global.ntl_agent_exclusive = 0;
    global.ntl_agent_in_seq = 0;
    global.ntl_agent_hb_data = "<none>";
    global.ntl_agent_hb_time = date_current_datetime();
    global.ntl_agent_f12_last = 0;
    global.ntl_agent_f12_hold = 0;   // 1 = the player pressed F12 to hand control back (a heartbeat recovery does not take it back automatically)
    global.ntl_agent_inbox_last = "<init>";
    global.ntl_guard_calls = 0;   // diagnostics: how many times the game called the guard
    global.ntl_guard_hits = 0;    // diagnostics: of those, how many hit a virtual key (returned true)
    global.ntl_vk_rep_vk = -1;    // input repeat: the key being auto-repeated (-1 = disabled)
    global.ntl_vk_rep_until = 0;
    global.ntl_vk_rep_hold = 4;
    global.ntl_vk_rep_gap = 12;
}
if (!variable_global_exists("ntl_vk_down"))
{
    global.ntl_vk_down = ds_map_create();
    global.ntl_vk_press = ds_map_create();
    global.ntl_vk_release = ds_map_create();
    global.ntl_vk_autoup = ds_map_create();
}
global.ntl_agent_frame += 1;
var _f = global.ntl_agent_frame;
var _dir = ntl_agent_dir();

// ---------- on/off switch (checked every 15 frames) ----------
if ((_f mod 15) == 1)
{
    var _want = file_exists(_dir + "mode.flag") ? 1 : 0;
    if (_want != global.ntl_agent_on)
    {
        global.ntl_agent_on = _want;
        if (_want == 1)
        {
            global.ntl_agent_exclusive = 1;
            global.ntl_agent_hb_time = date_current_datetime();
            global.ntl_agent_hb_data = "<none>";
            // ★ Crucial: set inbox_last to "the current inbox contents" rather than an empty string -- otherwise after a restart
            //   the commands left over from the previous run are replayed by the new process (measured: after a crash the restart immediately replays the old warp
            //   -> another Code Error at once, and it never starts again). Only content added afterwards is executed.
            global.ntl_agent_inbox_last = ntl_agent_read(_dir + "inbox.txt");
            ntl_agent_append(_dir + "event.log", "on @" + string(_f) + " boot=" + global.ntl_agent_boot);
        }
        else
        {
            global.ntl_agent_exclusive = 0;
            ntl_agent_append(_dir + "event.log", "off @" + string(_f));
        }
    }
}

// ---------- F12 hand back / take back (every frame) ----------
if (global.ntl_agent_on == 1)
{
    var _f12 = keyboard_check_direct(vk_f12) ? 1 : 0;
    if (_f12 == 1 && global.ntl_agent_f12_last == 0)
    {
        global.ntl_agent_exclusive = (global.ntl_agent_exclusive == 1) ? 0 : 1;
        global.ntl_agent_f12_hold = (global.ntl_agent_exclusive == 1) ? 0 : 1;
        ntl_agent_append(_dir + "event.log", "f12 -> exclusive=" + string(global.ntl_agent_exclusive) + " @" + string(_f));
        keyboard_clear(vk_f12);
    }
    global.ntl_agent_f12_last = _f12;
}

// ---------- heartbeat (every 30 frames) ----------
if (global.ntl_agent_on == 1 && (_f mod 30) == 7)
{
    var _hb = ntl_agent_read(_dir + "heartbeat.txt");
    if (_hb != "" && _hb != global.ntl_agent_hb_data)
    {
        global.ntl_agent_hb_data = _hb;
        global.ntl_agent_hb_time = date_current_datetime();
        // ★ Heartbeat recovered + we are in the "timed out" state (not a manual F12 hand-back) -> take over again automatically.
        //   There used to be only one recovery path, F12, and keyboard_check_direct cannot see an injected F12 event,
        //   so under automation a timeout meant permanently losing control, with restarting the game as the only way out.
        if (global.ntl_agent_exclusive == 0 && global.ntl_agent_f12_hold == 0)
        {
            global.ntl_agent_exclusive = 1;
            ntl_agent_append(_dir + "event.log", "heartbeat resumed -> exclusive=1 @" + string(_f));
        }
    }
    else
    {
        var _idle = (date_current_datetime() - global.ntl_agent_hb_time) * 86400;
        if (_idle > 30 && global.ntl_agent_exclusive == 1)
        {
            global.ntl_agent_exclusive = 0;
            global.ntl_agent_f12_hold = 0;
            ntl_agent_append(_dir + "event.log", "heartbeat timeout 30s -> exclusive=0 @" + string(_f));
        }
    }
}

// ---------- inbox (every 3 frames; deduplicated by **content**, file_size is not used as the gate) ----------
// ★ Do not use file_size to decide "did the file change": GM's file_size may return -1 for an absolute path,
//   and the initial value is also -1 => they always compare equal => the channel silently never works (that is how the first implementation was, and outbox stayed empty).
if (global.ntl_agent_on == 1 && (_f mod 3) == 0)
{
    var _inbox = ntl_agent_read(_dir + "inbox.txt");
    if (_inbox != "" && _inbox != global.ntl_agent_inbox_last)
    {
        global.ntl_agent_inbox_last = _inbox;
        ntl_agent_consume(_inbox);
    }
}

// ---------- advance: emit one key edge automatically every period frames (fast-forwarding dialogue) ----------
if (!variable_global_exists("ntl_agent_adv_n")) global.ntl_agent_adv_n = 0;
if (!variable_global_exists("ntl_agent_adv_vk")) global.ntl_agent_adv_vk = 90;
if (!variable_global_exists("ntl_agent_adv_next")) global.ntl_agent_adv_next = 0;
if (!variable_global_exists("ntl_agent_adv_period")) global.ntl_agent_adv_period = 20;
if (!variable_global_exists("ntl_agent_adv_ticks")) global.ntl_agent_adv_ticks = 0;
if (global.ntl_agent_adv_n > 0 && _f >= global.ntl_agent_adv_next)
{
    var _advk = string(global.ntl_agent_adv_vk);
    ds_map_replace(global.ntl_vk_down, _advk, 1);
    ds_map_replace(global.ntl_vk_press, _advk, _f);
    ds_map_replace(global.ntl_vk_autoup, _advk, _f + 6);
    global.ntl_agent_adv_n -= 1;
    global.ntl_agent_adv_next = _f + global.ntl_agent_adv_period;
    global.ntl_agent_adv_ticks += 1;
}

// ---------- tap auto-release (every frame) ----------
if (global.ntl_agent_on == 1) ntl_agent_autoup_tick();

// ---------- keep the vanilla input layer inject alive (every frame, must run after obj_time clears it) ----------
if (global.ntl_agent_on == 1) ntl_agent_btn_tick();

// ---------- walk primitive (decided every frame, must come after btn_tick to be able to override the direction bits) ----------
if (global.ntl_agent_on == 1) ntl_agent_walk_tick();

// ---------- continuous fast-forward (fastfwd on): push every instance's alarm down to 1 on each frame ----------
if (!variable_global_exists("ntl_ff_auto")) global.ntl_ff_auto = 0;
if (global.ntl_agent_on == 1 && global.ntl_ff_auto == 1)
{
    with (all)
    {
        for (var _fi = 0; _fi < 12; _fi += 1)
        {
            if (alarm[_fi] > 2) alarm[_fi] = 2;
        }
    }
}

// ---------- state snapshot (every 60 frames) ----------
if (global.ntl_agent_on == 1 && (_f mod 60) == 10) ntl_agent_write_state();
return 0;
