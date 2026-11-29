/// ntl_rt_stash_clear() -- drop the pending launch request (only called when it never becomes fixable within the time limit)
global.ntl_rt_pending_txt = "";
global.ntl_rt_pending_name = "";
global.ntl_rt_retry_frame = 0;
return 1;