/// ntl_agent_dir() —— Agent 通道目录（绝对路径，落在游戏根）
/// ★ 为什么用 program_directory 而不是相对路径：相对路径会被沙箱重定向到 game_save_id
///   （硬坑 16），而 agent 侧读的是 <游戏根>\Neutraled\agent\ —— 两边必须一致。
return program_directory + "Neutraled/agent/";
