using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace WorkflowDesk;

internal record Parameter(string Key, string Node, string ClassType, string Group, string Name, string Label, string Kind, JsonNode? Value,
    string[] Options, double? Min, double? Max, double? Step, string? Hint, bool Required, bool Primary);
internal record ResultFile(string Node, string Name, string Folder, string Type, string Url, string Kind);
internal record JobState(string Id, string Name, string WorkflowId, string State, string? Error, DateTimeOffset Created,
    ResultFile[] Files,int? Position=null,RunProgress? Progress=null,OutputStatus? Output=null,DateTimeOffset? Finished=null);
internal record Health(bool Online, string Server, string? Version, int Running, int Pending, string? Device, string? Error);

internal sealed class Comfy
{
    private static readonly HttpClient http = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    { Timeout = TimeSpan.FromSeconds(20) };
    private readonly ConcurrentDictionary<string, (DateTime Until, JsonObject Value)> schemas = new();

    public static Uri LocalAddress(string value)
    {
        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != "http" ||
            !(uri.Host is "127.0.0.1" or "localhost" or "[::1]") || uri.UserInfo != "" ||
            uri.AbsolutePath != "/" || uri.Query != "" || uri.Fragment != "")
            throw new ArgumentException("请输入本机 ComfyUI 地址，例如 http://127.0.0.1:8188。");
        return uri;
    }

    private static Uri Endpoint(string server, string path) => new(LocalAddress(server), path);
    private static async Task<JsonObject> Send(string server, string path, HttpMethod? method = null, HttpContent? body = null, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(method ?? HttpMethod.Get, Endpoint(server, path)) { Content = body };
        using var response = await http.SendAsync(req, ct);
        string content = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            JsonObject? why = null;
            try { why = JsonNode.Parse(content) as JsonObject; } catch (System.Text.Json.JsonException) { }
            var message = why == null ? "" : J.Str(J.Obj(why["error"])["message"]) ?? J.Str(why["error"]) ?? "";
            var errors = why?["node_errors"]?.ToJsonString();
            if (errors is "{}" or "null") errors = null;
            throw new InvalidOperationException($"ComfyUI {(int)response.StatusCode} {message}{(errors is null ? "" : "\n" + errors)}");
        }
        return string.IsNullOrWhiteSpace(content) ? new() : J.Obj(JsonNode.Parse(content));
    }

    public async Task<Health> Check(string server, CancellationToken ct = default)
    {
        using var quick = CancellationTokenSource.CreateLinkedTokenSource(ct);
        quick.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            var a = Send(server, "/system_stats", ct: quick.Token);
            var b = Queue(server, quick.Token);
            await Task.WhenAll(a, b);
            var stats = await a;
            var q = await b;
            return new(true, server, J.Str(J.Obj(stats["system"])["comfyui_version"]),
                J.Arr(q["queue_running"]).Count, J.Arr(q["queue_pending"]).Count,
                J.Str(J.Obj(J.Arr(stats["devices"]).FirstOrDefault())["name"]), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return new(false, server, null, 0, 0, null, "无法连接 ComfyUI。");
        }
    }

    public async Task<JsonObject> Schema(string server, bool refresh = false, CancellationToken ct = default)
    {
        if (!refresh && schemas.TryGetValue(server, out var hit) && hit.Until > DateTime.UtcNow) return hit.Value;
        var values = await Send(server, "/object_info", ct: ct);
        schemas[server] = (DateTime.UtcNow.AddMinutes(2), values);
        return values;
    }

    public Task<JsonObject> Queue(string server, CancellationToken ct = default) => Send(server, "/queue", ct: ct);
    private Task<JsonObject> History(string server, string id, CancellationToken ct) =>
        Send(server, $"/history/{Uri.EscapeDataString(id)}", ct: ct);

    public async Task<string> Enqueue(string server, JsonObject prompt,string clientId,CancellationToken ct)
    {
        var payload = new JsonObject { ["prompt"] = prompt, ["client_id"] = clientId };
        var data = await Send(server, "/prompt", HttpMethod.Post, JsonContent.Create(payload), ct);
        return J.Str(data["prompt_id"]) ?? throw new InvalidOperationException("ComfyUI 未返回任务 ID。");
    }

    public Task RemovePending(string server, string id, CancellationToken ct) =>
        Send(server, "/queue", HttpMethod.Post, JsonContent.Create(new { delete = new[] { id } }), ct);

    public Task Interrupt(string server,string id,CancellationToken ct) =>
        Send(server,"/interrupt",HttpMethod.Post,JsonContent.Create(new {prompt_id=id}),ct);

    public async Task<string> Upload(string server, Stream data, string filename, CancellationToken ct)
    {
        const long limit = 192L * 1024 * 1024;
        if (data.CanSeek && data.Length > limit) throw new ArgumentException("单个素材须在 192 MB 以内。");
        filename = Path.GetFileName(filename);
        if (filename.Length == 0 || !MediaExtensions.Contains(Path.GetExtension(filename)))
            throw new ArgumentException("请选择受支持的图片、音频或视频文件。");
        using var form = new MultipartFormDataContent();
        var media = new StreamContent(data);
        media.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(media, "image", filename);
        form.Add(new StringContent("input"), "type");
        var result = await Send(server, "/upload/image", HttpMethod.Post, form, ct);
        schemas.TryRemove(server, out _);
        var returned = J.Str(result["name"]) ?? throw new InvalidOperationException("ComfyUI 未返回输入素材名称。");
        var subfolder = J.Str(result["subfolder"]);
        return string.IsNullOrWhiteSpace(subfolder) ? returned : $"{subfolder}/{returned}";
    }

    public static async Task<HttpResponseMessage> OpenResult(ResultFile file,string? range,CancellationToken ct=default)
    {
        var uri=new Uri(file.Url);
        LocalAddress(uri.GetLeftPart(UriPartial.Authority));
        if (uri.AbsolutePath!="/view") throw new InvalidOperationException("ComfyUI 产物地址无效。");
        using var request=new HttpRequestMessage(HttpMethod.Get,uri);
        if (RangeHeaderValue.TryParse(range,out var header)) request.Headers.Range=header;
        return await http.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,ct);
    }

    public static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png",".jpg",".jpeg",".webp",".gif",".bmp",".tiff",".mp4",".mov",".webm",".mkv",".avi",
        ".wav",".mp3",".flac",".ogg",".opus",".m4a",".aac"
    };

    public async Task<JobState> Job(RunRecord run,JsonObject? queue=null,CancellationToken ct=default,RunProgress? progress=null)
    {
        if (run.Cancelled) return Make(run,"cancelled");
        var h = await History(run.Server, run.Id, ct);
        if (h[run.Id] is JsonObject record)
        {
            var s = J.Obj(record["status"]);
            var status = J.Str(s["status_str"]);
            var time=FinishTime(s);
            if (J.Arr(s["messages"]).Any(m=>m is JsonArray { Count: > 0 } row && J.Str(row[0])=="execution_interrupted"))
                return Make(run,"cancelled") with {Finished=time};
            return status == "success"
                ? Make(run, "success", files: Results(run.Server, J.Obj(record["outputs"]))) with {Finished=time}
                : Make(run, status == "error" ? "error" : "unknown", Error(s)) with {Finished=time};
        }
        queue ??= await Queue(run.Server, ct);
        if(J.Arr(queue["queue_running"]).FirstOrDefault(x=>QueueId(x)==run.Id) is JsonArray running)
        {
            if(progress?.Node is { } node&&running.Count>2)
                progress=progress with {Label=NodeLabel(J.Obj(running[2]),node)};
            return Make(run,"running") with {Progress=progress};
        }
        var pending = J.Arr(queue["queue_pending"]).OrderBy(x=>x is JsonArray {Count:>0} row?J.Num(row[0]):null).ToArray();
        for (var i=0; i<pending.Length; i++)
            if (QueueId(pending[i]) == run.Id) return Make(run, "queued", position: i+1);
        return Make(run, "unknown", "ComfyUI 当前未返回该任务记录。");
    }

    private static JobState Make(RunRecord r, string state, string? error = null, ResultFile[]? files = null, int? position = null) =>
        new(r.Id,r.Name,r.WorkflowId,state,error,r.Created,files ?? [],position);

    public static string? QueueId(JsonNode? value) => value is JsonArray arr && arr.Count > 1 ? J.Str(arr[1]) : null;

    public static string? NodeLabel(JsonObject prompt,string node)
    {
        var spec=J.Obj(prompt[node]);
        return J.Str(J.Obj(spec["_meta"])["title"])??J.Str(spec["class_type"]);
    }

    private static DateTimeOffset? FinishTime(JsonObject status)
    {
        foreach(var msg in J.Arr(status["messages"]).Reverse())
            if(msg is JsonArray {Count:>=2} row && J.Str(row[0]) is ("execution_success" or "execution_error" or "execution_interrupted"))
                return ComfyProgress.ReadTime(J.Obj(row[1])["timestamp"]);
        return null;
    }

    private static string? Error(JsonObject status)
    {
        foreach (var msg in J.Arr(status["messages"]))
            if (msg is JsonArray { Count: >= 2 } row && J.Str(row[0]) == "execution_error")
            {
                var obj = J.Obj(row[1]);
                return $"{J.Str(obj["node_type"])} {J.Str(obj["exception_message"])}".Trim();
            }
        return null;
    }

    private static ResultFile[] Results(string server, JsonObject outputs)
    {
        var files = new List<ResultFile>();
        foreach (var (node,outNode) in outputs)
        foreach (var (_, value) in J.Obj(outNode))
        foreach (var result in J.Arr(value))
        {
            var item = J.Obj(result);
            if (J.Str(item["filename"]) is not { } name) continue;
            var folder = J.Str(item["subfolder"]) ?? "";
            var type = J.Str(item["type"]) ?? "output";
            if (type is not ("output" or "temp")) continue;
            string esc(string s) => Uri.EscapeDataString(s);
            var url = Endpoint(server, $"/view?filename={esc(name)}&subfolder={esc(folder)}&type={esc(type)}").AbsoluteUri;
            var kind = MediaLibrary.Mime(name)?.Split('/')[0]??"file";
            files.Add(new(node,name,folder,type,url,kind));
        }
        return [.. files.DistinctBy(x=>x.Url)];
    }
}
