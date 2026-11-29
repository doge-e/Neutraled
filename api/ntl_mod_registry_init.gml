/// ntl_mod_registry_init() —— mod interop registry initialization
///
/// Goal (user requirement): **a mod can fully control / freely interlink with any mod it does not conflict with**
///
/// Three kinds of capability:
///   1) cross-mod calls       ntlm("other.mod"):func(args)      —— call another mod's function directly
///   2) cross-mod events       ntl.mod_emit("event", data)       —— broadcast/listen
///   3) cross-mod shared state ntl.shared_set/get(key, value)    —— shared data bus
///
/// Safety: every cross-mod call records its origin, so when something goes wrong we can pin down "who called whom".
global.ntl_mod_reg = ds_map_create();      // modId -> ds_map (export table: name/author/version/exports/state)
global.ntl_mod_events = ds_map_create();   // eventName -> ds_list (subscribers)
global.ntl_shared = ds_map_create();       // shared key-value bus
ntl_log("mod", "mod interop registry initialized");
return 1;
