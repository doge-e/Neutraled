using System.Text.Json;
using UndertaleModLib;
using UndertaleModLib.Models;
using static Neutraled.Builder.Lang;

namespace Neutraled.Builder;

/// <summary>One shader inside a shader asset pack (shaders/&lt;name&gt;.json).
/// The raw shader bytes (HLSL11 / PSSL / Cg_*) are stored in the JSON as base64: a shader has no external dependencies,
/// unlike sprites that need texture pages or sounds that need embedded audio, so "one self-contained JSON" is enough.</summary>
public sealed class ShaderDef
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "";
    public string GLSL_ES_Fragment { get; set; } = "";
    public string GLSL_ES_Vertex { get; set; } = "";
    public string GLSL_Fragment { get; set; } = "";
    public string GLSL_Vertex { get; set; } = "";
    public string HLSL9_Fragment { get; set; } = "";
    public string HLSL9_Vertex { get; set; } = "";
    public string[] VertexShaderAttributes { get; set; } = Array.Empty<string>();

    /// <summary>Raw bytes (base64). null = no data for this platform (IsNull=true); empty string = data present but zero length.</summary>
    public string? HLSL11_VertexData { get; set; }
    public string? HLSL11_PixelData { get; set; }
    public string? PSSL_VertexData { get; set; }
    public string? PSSL_PixelData { get; set; }
    public string? Cg_PSVita_VertexData { get; set; }
    public string? Cg_PSVita_PixelData { get; set; }
    public string? Cg_PS3_VertexData { get; set; }
    public string? Cg_PS3_PixelData { get; set; }
}

/// <summary>**Shader asset pack** (shaders/*.json).
///
/// ★ Why it exists: a layer (extracted by --layer-from-base) carries code only, not assets. Sprites/sounds/fonts have
///   the --export-packs channel, **shaders originally had none** — so asset_get_index("sh_color_filter") in the code
///   never resolves anything in the output (silently -1 at runtime, the whole filter stops working, and not a single word appears in the log).
///   That is exactly how the percentage [color] filter failed silently.
///
/// Usage:
///   1) Export the shaders in some mod's data.win into an asset pack (diffing against the official baseline):
///        ntl-gui.exe --export-shaders &lt;mod's ref/data.win&gt; &lt;mod chapter directory&gt; --base &lt;official baseline data.win&gt;
///      Output: &lt;mod chapter directory&gt;/shaders/&lt;name&gt;.json
///   2) Imported automatically on deploy (Injector section 2.42): same-named ones are replaced, new names appended, indexes kept at the end.</summary>
public static class ShaderPack
{
    /// <summary>Directory name of the exported asset pack (under the mod chapter directory).</summary>
    public const string DirName = "shaders";

    /// <summary>Options for writing JSON: the same set as the reading side, plus indentation.</summary>
    private static readonly JsonSerializerOptions JsonOut = new(Paths.Json) { WriteIndented = true };

    // ------------------------------------------------------------------ Import

    /// <summary>Imports shaders/*.json into data (same-named ones are replaced, new names appended). Returns the number of shaders imported.</summary>
    public static int Import(UndertaleData data, string shaderDir)
    {
        if (!Directory.Exists(shaderDir)) return 0;
        var jsonFiles = Directory.GetFiles(shaderDir, "*.json", SearchOption.TopDirectoryOnly);
        if (jsonFiles.Length == 0) return 0;

        int added = 0, replaced = 0, skipped = 0;
        foreach (var jf in jsonFiles)
        {
            ShaderDef? def;
            try { def = JsonSerializer.Deserialize<ShaderDef>(File.ReadAllText(jf), Paths.Json); }
            catch (Exception ex) { Paths.Log(L("    [警告] 着色器解析失败 {0}: {1}", Path.GetFileName(jf), ex.Message)); skipped++; continue; }
            if (def == null || string.IsNullOrEmpty(def.Name)) { skipped++; continue; }

            try
            {
                var existing = data.Shaders.FirstOrDefault(s => s.Name?.Content == def.Name);
                if (existing != null) { Apply(existing, def, data); replaced++; }
                else
                {
                    var sh = new UndertaleShader();
                    Apply(sh, def, data);
                    data.Shaders.Add(sh);
                    added++;
                }
            }
            catch (Exception ex)
            {
                Paths.Log(L("    [警告] 着色器导入失败 {0}: {1}: {2}", def.Name, ex.GetType().Name, ex.Message));
                skipped++;
            }
        }
        Paths.Log(L("    着色器导入: 新增 {0} / 替换 {1} / 跳过 {2}", added, replaced, skipped));
        return added + replaced;
    }

    private static void Apply(UndertaleShader sh, ShaderDef def, UndertaleData data)
    {
        sh.Name = data.Strings.MakeString(def.Name);
        if (!string.IsNullOrEmpty(def.Type) && Enum.TryParse<UndertaleShader.ShaderType>(def.Type, out var t)) sh.Type = t;
        sh.GLSL_ES_Fragment = data.Strings.MakeString(def.GLSL_ES_Fragment ?? "");
        sh.GLSL_ES_Vertex = data.Strings.MakeString(def.GLSL_ES_Vertex ?? "");
        sh.GLSL_Fragment = data.Strings.MakeString(def.GLSL_Fragment ?? "");
        sh.GLSL_Vertex = data.Strings.MakeString(def.GLSL_Vertex ?? "");
        sh.HLSL9_Fragment = data.Strings.MakeString(def.HLSL9_Fragment ?? "");
        sh.HLSL9_Vertex = data.Strings.MakeString(def.HLSL9_Vertex ?? "");

        sh.VertexShaderAttributes.Clear();
        foreach (var a in def.VertexShaderAttributes ?? Array.Empty<string>())
            sh.VertexShaderAttributes.Add(new UndertaleShader.VertexShaderAttribute { Name = data.Strings.MakeString(a ?? "") });

        sh.HLSL11_VertexData = Raw(def.HLSL11_VertexData);
        sh.HLSL11_PixelData = Raw(def.HLSL11_PixelData);
        sh.PSSL_VertexData = Raw(def.PSSL_VertexData);
        sh.PSSL_PixelData = Raw(def.PSSL_PixelData);
        sh.Cg_PSVita_VertexData = Raw(def.Cg_PSVita_VertexData);
        sh.Cg_PSVita_PixelData = Raw(def.Cg_PSVita_PixelData);
        sh.Cg_PS3_VertexData = Raw(def.Cg_PS3_VertexData);
        sh.Cg_PS3_PixelData = Raw(def.Cg_PS3_PixelData);
    }

    private static UndertaleShader.UndertaleRawShaderData Raw(string? b64)
    {
        if (b64 == null) return new UndertaleShader.UndertaleRawShaderData { IsNull = true };
        byte[] bytes;
        try { bytes = Convert.FromBase64String(b64); }
        catch { bytes = Array.Empty<byte>(); }
        return new UndertaleShader.UndertaleRawShaderData { IsNull = false, Data = bytes };
    }

    // ------------------------------------------------------------------ Export

    /// <summary>Exports the shaders in src as an asset pack (written into outDir/shaders/).
    /// When baseline is not null, only shaders that are "missing from the baseline / different from the baseline" are exported; returns the exported count; returns -1 on failure.</summary>
    public static int Export(UndertaleData src, UndertaleData? baseline, string outDir)
    {
        try
        {
            var dir = Path.Combine(outDir, DirName);
            Directory.CreateDirectory(dir);
            int written = 0, same = 0;
            foreach (var sh in src.Shaders)
            {
                var name = sh.Name?.Content ?? "";
                if (name.Length == 0) continue;
                if (baseline != null)
                {
                    var b = baseline.Shaders.FirstOrDefault(x => x.Name?.Content == name);
                    if (b != null && Same(b, sh)) { same++; continue; }
                }
                var def = ToDef(sh);
                File.WriteAllText(Path.Combine(dir, SafeName(name) + ".json"),
                    JsonSerializer.Serialize(def, JsonOut), new System.Text.UTF8Encoding(false));
                written++;
                Paths.Log(L("    导出着色器: {0}（{1}，原始字节约 {2}）", name, def.Type, RawBytes(def)));
            }
            Paths.Log(L("  着色器导出: {0} 个（与基线相同跳过 {1} 个）-> {2}", written, same, dir));
            return written;
        }
        catch (Exception ex)
        {
            Paths.Log(L("  [错误] 着色器导出失败: {0}: {1}", ex.GetType().Name, ex.Message));
            return -1;
        }
    }

    private static int RawBytes(ShaderDef d)
    {
        int n = 0;
        foreach (var s in new[] { d.HLSL11_VertexData, d.HLSL11_PixelData, d.PSSL_VertexData, d.PSSL_PixelData,
                                  d.Cg_PSVita_VertexData, d.Cg_PSVita_PixelData, d.Cg_PS3_VertexData, d.Cg_PS3_PixelData })
            if (!string.IsNullOrEmpty(s)) n += (s!.Length / 4) * 3;
        return n;
    }

    private static ShaderDef ToDef(UndertaleShader sh) => new()
    {
        Name = sh.Name?.Content ?? "",
        Type = sh.Type.ToString(),
        GLSL_ES_Fragment = sh.GLSL_ES_Fragment?.Content ?? "",
        GLSL_ES_Vertex = sh.GLSL_ES_Vertex?.Content ?? "",
        GLSL_Fragment = sh.GLSL_Fragment?.Content ?? "",
        GLSL_Vertex = sh.GLSL_Vertex?.Content ?? "",
        HLSL9_Fragment = sh.HLSL9_Fragment?.Content ?? "",
        HLSL9_Vertex = sh.HLSL9_Vertex?.Content ?? "",
        VertexShaderAttributes = sh.VertexShaderAttributes == null
            ? Array.Empty<string>()
            : sh.VertexShaderAttributes.Select(a => a.Name?.Content ?? "").ToArray(),
        HLSL11_VertexData = B64(sh.HLSL11_VertexData),
        HLSL11_PixelData = B64(sh.HLSL11_PixelData),
        PSSL_VertexData = B64(sh.PSSL_VertexData),
        PSSL_PixelData = B64(sh.PSSL_PixelData),
        Cg_PSVita_VertexData = B64(sh.Cg_PSVita_VertexData),
        Cg_PSVita_PixelData = B64(sh.Cg_PSVita_PixelData),
        Cg_PS3_VertexData = B64(sh.Cg_PS3_VertexData),
        Cg_PS3_PixelData = B64(sh.Cg_PS3_PixelData),
    };

    private static string? B64(UndertaleShader.UndertaleRawShaderData? d)
    {
        if (d == null || d.IsNull || d.Data == null) return null;
        return Convert.ToBase64String(d.Data);
    }

    /// <summary>Whether two shaders are exactly identical (Type / six source strings / vertex attributes / eight raw byte blobs).</summary>
    public static bool Same(UndertaleShader a, UndertaleShader b) =>
        JsonSerializer.Serialize(ToDef(a), Paths.Json) == JsonSerializer.Serialize(ToDef(b), Paths.Json);

    private static string SafeName(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(Path.GetInvalidFileNameChars(), c) >= 0 ? '_' : c);
        return sb.ToString();
    }
}
