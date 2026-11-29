/// ntl_agent_dir() —— Agent channel directory (absolute path, lands in the game root)
/// ★ Why program_directory instead of a relative path: relative paths get redirected by the sandbox to game_save_id
///   (hard pitfall 16), while the agent side reads <game root>\Neutraled\agent\ —— both sides must agree.
return program_directory + "Neutraled/agent/";
