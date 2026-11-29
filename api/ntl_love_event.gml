/// ntl_love_event(op, ...) - minimal love.event compatibility
var _op = string_lower(string(argument[0]));

// love.event.quit() - does not really quit in NTL (keeps a mod from killing the game)
if (_op == "quit") { ntl_log("love", "[event] quit() 被忽略（Neutraled 不允许 mod 退出游戏）"); return undefined; }

// love.event.push / pump - no-op
if (_op == "push" || _op == "pump" || _op == "clear") return undefined;

// love.event.poll - returns nothing
if (_op == "poll") return undefined;

return undefined;
