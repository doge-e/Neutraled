/// ntl_map_load_chunked(id) -- load a big map in chunks (avoids pushing the whole map into VRAM at once)
///
/// principle: cut the map into 1024x1024 chunks and load only the chunks near the current view.
/// little benefit for maps like 2400x1120, but essential for huge maps such as 8000x8000.
///
/// returns a ds_map (compatible with ntl_map_load, plus a "chunks" field)
var _id = string(argument[0]);
var _mp = ntl_map_load(_id);
if (ds_map_find_value(_mp, "ok") != 1) return _mp;

var _w = ds_map_find_value(_mp, "width");
var _h = ds_map_find_value(_mp, "height");
var _chunk = 1024;

// small maps load whole
if (_w <= _chunk * 2 && _h <= _chunk * 2) return _mp;

// big map: register as "chunked mode", load on demand while drawing
var _cols = ceil(_w / _chunk);
var _rows = ceil(_h / _chunk);
if (!variable_global_exists("ntl_map_chunks")) global.ntl_map_chunks = ds_map_create();

var _info = ds_map_create();
ds_map_add(_info, "id", _id);
ds_map_add(_info, "cols", _cols);
ds_map_add(_info, "rows", _rows);
ds_map_add(_info, "chunkSize", _chunk);
ds_map_add(_info, "loaded", ds_map_create());   // "c,r" -> sprite
ds_map_add(_info, "png", ds_map_find_value(_mp, "pngPath"));
ds_map_add(_info, "full", ds_map_find_value(_mp, "sprite"));

ds_map_replace(global.ntl_map_chunks, _id, _info);
ntl_log("map", "[Chunked] " + _id + " " + string(_w) + "x" + string(_h) +
        " → " + string(_cols) + "x" + string(_rows) + " chunks (" + string(_chunk) + "px/chunk)");
return _mp;
