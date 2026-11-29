/// ntl_lua_chunk_reg() -- get (creating if necessary) the chunk registry produced by load
if (!variable_global_exists("ntl_lua_chunks"))
{
    global.ntl_lua_chunks = ds_map_create();
    global.ntl_lua_chunk_seq = 0;
}
return global.ntl_lua_chunks;