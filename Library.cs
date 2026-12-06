using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WorkflowDesk;

internal static class J
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    public static JsonNode? Copy(JsonNode? n) => n?.DeepClone();
    public static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
    public static JsonObject Obj(JsonNode? n) => n as JsonObject ?? new();
    public static JsonArray Arr(JsonNode? n) => n as JsonArray ?? new();
    public static bool Flag(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    public static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : null;
    public static string Id(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..20].ToLowerInvariant();
}

internal record Source(string Label, string Path);
internal record Workflow(string Id,string Name,string Kind,string Category,string Source,string Relative,string Path,
    DateTime Updated,int Nodes,string OriginalName);
internal record RunRecord(string Id, string WorkflowId, string Name, string Server, DateTimeOffset Created,
    bool Cancelled = false,string? OutputDirectory=null);
internal class Preferences
{
    public string Server { get; set; } = "http://127.0.0.1:8188";
    public string? OutputDirectory { get; set; }
    public int McpPort { get; set; } = 8765;
    public string Token { get; set; } = "";
    public List<Source> Sources { get; set; } = [];
    public List<string> IgnoredDiscoverySources { get; set; } = [];
    public HashSet<string> Favorites { get; set; } = [];
    public Dictionary<string,string> WorkflowNames { get; set; } = [];
    public List<string> ModelFolders { get; set; } = [];
    public Dictionary<string, Dictionary<string, JsonObject>> Presets { get; set; } = [];
    public List<RunRecord> Runs { get; set; } = [];
}

internal sealed class Library
{
    private readonly object gate = new();
    private readonly string settings;
    private readonly Preferences prefs;
    private Workflow[] index = [];
    public static string StateFolder => Path.GetFullPath(Environment.GetEnvironmentVariable("WORKFLOWDESK_HOME") ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WorkflowDesk"));

    public Library()
    {
        Home = StateFolder;
        Directory.CreateDirectory(Home);
        settings = Path.Combine(Home, "settings.json");
        HadSettings=File.Exists(settings);
        prefs = HadSettings ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(settings), J.Options) ?? new() : new();
        var generatedToken=string.IsNullOrWhiteSpace(prefs.Token);
        if(generatedToken)prefs.Token=RandomNumberGenerator.GetHexString(48).ToLowerInvariant();
        if (!HadSettings)
        {
            var rootC = @"C:\Comfy-Desktop\ComfyUI-Installs";
            var rootE = @"E:\Comfy-Desktop\ComfyUI-Installs";
            prefs.Sources = [
                new("ComfyUI · C 盘", Path.Combine(rootC, @"ComfyUI\ComfyUI\user\default\workflows")),
                new("ComfyUI · E 盘", Path.Combine(rootE, @"ComfyUI\ComfyUI\user\default\workflows")),
                new("AI Novel · C 盘", Path.Combine(rootC, @"ai novel\ComfyUI\user\default\workflows")),
                new("AI Novel · E 盘", Path.Combine(rootE, @"ai novel\ComfyUI\user\default\workflows")),
                new("H3 Video Studio", @"C:\AI-Video\H3-Video-Studio\workflows"),
                new("MiniMax H3 项目", @"C:\AI-Video\projects\MiniMax_H3_20261110\workflows")
            ];
            prefs.Sources.RemoveAll(x => !Directory.Exists(x.Path));
            Write();
        }
        else if(generatedToken)Write();
        Scan();
    }

    public string Home { get; }
    public bool HadSettings { get; }
    public string Server { get { lock (gate) return prefs.Server; } }
    public string? OutputDirectory { get { lock (gate) return prefs.OutputDirectory; } }
    public int McpPort { get { lock (gate) return prefs.McpPort; } }
    public string Token { get { lock (gate) return prefs.Token; } }
    public Source[] Sources() { lock (gate) return [.. prefs.Sources]; }
    public string[] Favorites() { lock (gate) return [.. prefs.Favorites]; }
    public RunRecord[] Runs() { lock (gate) return [.. prefs.Runs]; }
    public string[] ModelFolders() { lock(gate)return [..prefs.ModelFolders]; }

    public void AddModelFolder(string path)
    {
        lock(gate)
        {
            if(prefs.ModelFolders.Contains(path,StringComparer.OrdinalIgnoreCase))return;
            prefs.ModelFolders.Add(path);
            Write();
        }
    }

    public void RemoveModelFolder(string path)
    {
        lock(gate)
        {
            if(prefs.ModelFolders.RemoveAll(x=>x.Equals(path,StringComparison.OrdinalIgnoreCase))>0)Write();
        }
    }

    public void SetServer(string input)
    {
        var server = Comfy.LocalAddress(input).GetLeftPart(UriPartial.Authority);
        lock (gate)
        {
            prefs.Server = server;
            Write();
        }
    }

    public void SetOutputDirectory(string? path)
    {
        lock(gate)
        {
            prefs.OutputDirectory=path;
            Write();
        }
    }

    public void AddSource(string path)
    {
        var real = Path.GetFullPath(path);
        if (!Directory.Exists(real)) throw new ArgumentException("该目录不存在。");
        lock (gate)
        {
            if (prefs.Sources.Any(x => x.Path.Equals(real, StringComparison.OrdinalIgnoreCase))) return;
            prefs.IgnoredDiscoverySources.RemoveAll(x=>x.Equals(real,StringComparison.OrdinalIgnoreCase));
            prefs.Sources.Add(new(new DirectoryInfo(real).Name, real));
            Write();
        }
        Scan();
    }

    public void RemoveSource(string path)
    {
        lock (gate)
        {
            if(prefs.Sources.RemoveAll(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase))==0)return;
            if(!prefs.IgnoredDiscoverySources.Contains(path,StringComparer.OrdinalIgnoreCase))prefs.IgnoredDiscoverySources.Add(path);
            Write();
        }
        Scan();
    }

    public void AddDiscoveredSources(IEnumerable<Source> sources)
    {
        lock(gate)
        {
            var known=prefs.Sources.Select(x=>x.Path).Concat(prefs.IgnoredDiscoverySources).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var added=sources.Where(s=>known.Add(s.Path)).ToArray();
            if(added.Length==0)return;
            prefs.Sources.AddRange(added);
            Write();
        }
    }

    public static bool HasWorkflow(string folder)
    {
        try
        {
            var options=new EnumerationOptions{IgnoreInaccessible=true,RecurseSubdirectories=true,MaxRecursionDepth=3,
                AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden};
            foreach(var file in Directory.EnumerateFiles(folder,"*.json",options))
                try
                {
                    if(new FileInfo(file).Length is >=3 and <=16_000_000&&Determine(ReadJson(file)).Kind!="")return true;
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    public Workflow Import(string path)
    {
        var root = ReadJson(path);
        if (Determine(root).Kind == "") throw new ArgumentException("这个 JSON 不包含 ComfyUI 工作流。");
        var imports = Path.Combine(Home, "Imports");
        Directory.CreateDirectory(imports);
        var baseName = Path.GetFileNameWithoutExtension(path);
        var target = Path.Combine(imports, Path.GetFileName(path));
        for (var n = 2; File.Exists(target); n++)
            target = Path.Combine(imports, $"{baseName} ({n}).json");
        File.Copy(path, target);
        AddSource(imports);
        Scan();
        return Get(J.Id(Path.GetFullPath(target).ToUpperInvariant()));
    }

    public void Scan()
    {
        var sources = Sources();
        var found = new Dictionary<string, Workflow>(StringComparer.Ordinal);
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            MaxRecursionDepth = 12
        };
        foreach (var source in sources)
        {
            if (!Directory.Exists(source.Path)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(source.Path, "*.json", options))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if (info.Length is < 3 or > 16_000_000) continue;
                        var (kind, count, types) = Determine(ReadJson(file));
                        if (kind == "") continue;
                        var id = J.Id(info.FullName.ToUpperInvariant());
                        var name = Path.GetFileNameWithoutExtension(file);
                        found.TryAdd(id,new(id,WorkflowTitles.Display(name,source.Label),kind,Bucket(name,types),source.Label,
                            Path.GetRelativePath(source.Path,file),info.FullName,info.LastWriteTimeUtc,count,name));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        lock (gate) index = [.. found.Values.OrderByDescending(x => x.Updated).ThenBy(x => x.Name)];
    }

    public Workflow[] List(string? query = null, string? category = null, bool favoritesOnly = false)
    {
        lock (gate)
        {
            var filter = query?.Trim() ?? "";
            return [.. index.Select(WithDisplayName).Where(x =>
                (!favoritesOnly || prefs.Favorites.Contains(x.Id)) &&
                (string.IsNullOrEmpty(category) || x.Category == category) &&
                (filter.Length == 0 || $"{x.Name} {x.Relative} {x.Source}".Contains(filter, StringComparison.OrdinalIgnoreCase)))];
        }
    }

    public Workflow Get(string id)
    {
        lock(gate)return WithDisplayName(Indexed(id));
    }

    private Workflow Indexed(string id) => index.FirstOrDefault(x=>x.Id==id)
        ?? throw new InvalidOperationException("工作流不存在，请刷新工作流库。");

    private Workflow WithDisplayName(Workflow workflow) =>
        prefs.WorkflowNames.TryGetValue(workflow.Id,out var title)?workflow with {Name=title}:workflow;

    public Workflow Rename(string id,string displayName)
    {
        var name=displayName.Trim();
        if(name.Length>80||name.Any(char.IsControl))
            throw new ArgumentException("工作流名称最多 80 个字符，并须在一行内。");
        lock(gate)
        {
            var workflow=Indexed(id);
            if(name.Length==0||name==workflow.Name)prefs.WorkflowNames.Remove(id);
            else prefs.WorkflowNames[id]=name;
            Write();
            return WithDisplayName(workflow);
        }
    }

    public void ToggleFavorite(string id)
    {
        Get(id);
        lock (gate)
        {
            if (!prefs.Favorites.Remove(id)) prefs.Favorites.Add(id);
            Write();
        }
    }

    public Dictionary<string, JsonObject> Presets(string id)
    {
        lock (gate) return prefs.Presets.TryGetValue(id, out var saved)
            ? saved.ToDictionary(x => x.Key, x => (JsonObject)x.Value.DeepClone()) : [];
    }

    public void SavePreset(string id, string name, JsonObject values)
    {
        Get(id);
        name = name.Trim();
        if (name.Length is < 1 or > 60) throw new ArgumentException("预设名称须为 1 至 60 个字符。");
        lock (gate)
        {
            if (!prefs.Presets.TryGetValue(id, out var items)) items = prefs.Presets[id] = [];
            items[name] = (JsonObject)values.DeepClone();
            Write();
        }
    }

    public void Record(RunRecord run)
    {
        lock (gate)
        {
            prefs.Runs.RemoveAll(x => x.Id == run.Id);
            prefs.Runs.Insert(0, run);
            if (prefs.Runs.Count > 200) prefs.Runs.RemoveRange(200, prefs.Runs.Count - 200);
            Write();
        }
    }

    public void MarkCancelled(string id)
    {
        lock (gate)
        {
            var i = prefs.Runs.FindIndex(x => x.Id == id);
            if (i >= 0)
            {
                prefs.Runs[i] = prefs.Runs[i] with { Cancelled = true };
                Write();
            }
        }
    }

    public static JsonObject ReadJson(string path) =>
        JsonNode.Parse(File.ReadAllText(path)) as JsonObject ?? throw new JsonException("需要 JSON 对象。");

    internal static JsonObject? ExtractApi(JsonObject graph)
    {
        foreach (var candidate in new[] {graph["prompt"] as JsonObject, graph["graph"] as JsonObject, graph})
            if (candidate is { Count: > 0 } && candidate.All(p => p.Value is JsonObject obj && J.Str(obj["class_type"]) != null && obj["inputs"] is JsonObject))
                return candidate;
        return null;
    }

    private static (string Kind, int Count, string Types) Determine(JsonObject graph)
    {
        if (graph["nodes"] is JsonArray arr)
        {
            var root = arr.Select(x => J.Str(J.Obj(x)["type"]));
            var inner = J.Arr(J.Obj(graph["definitions"])["subgraphs"]).SelectMany(x =>
                J.Arr(J.Obj(x)["nodes"]).Select(n => J.Str(J.Obj(n)["type"])));
            return ("canvas", arr.Count, string.Join(' ', root.Concat(inner)));
        }
        var api = ExtractApi(graph);
        return api == null ? ("", 0, "") : ("api", api.Count, string.Join(' ', api.Select(x => J.Str(x.Value?["class_type"]))));
    }

    private static string Bucket(string name, string nodes)
    {
        var x = (name + " " + nodes).ToLowerInvariant();
        if (x.Contains("saveaudio") && !x.Contains("savevideo") && !x.Contains("videocombine")) return "audio";
        if (new[]{"video", "h3", "wan", "mochi", "视频", "ltx"}.Any(x.Contains)) return "video";
        if (new[]{"audio", "music", "voice", "tts", "音频", "声音"}.Any(x.Contains)) return "audio";
        if (new[]{"image", "sdxl", "flux", "图像", "图片", "krea"}.Any(x.Contains)) return "image";
        return "other";
    }

    private void Write()
    {
        var tmp = settings + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(prefs, J.Options));
        File.Move(tmp, settings, true);
    }
}
