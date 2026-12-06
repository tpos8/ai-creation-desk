using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WorkflowDesk;

internal record Detail(Workflow Workflow, Parameter[] Parameters, string[] MissingNodes, Dictionary<string,JsonObject> Presets, string? Error = null);

internal sealed class Desk : IDisposable
{
    public Desk(Library library, Comfy comfy)
    {
        Library=library;
        Comfy=comfy;
        Media=new MediaLibrary(library.Home);
        Models=new ModelLibrary(library);
        archive=new OutputArchive(Media.Invalidate);
        clientId="workflow-desk-"+J.Id(library.Home.ToUpperInvariant());
        _=Task.Run(()=>MonitorJobs(shutdown.Token));
    }
    public Library Library { get; }
    public Comfy Comfy { get; }
    public MediaLibrary Media { get; }
    public ModelLibrary Models { get; }
    public Func<string,JsonObject,Task<JsonObject>>? CompileCanvas { get; set; }
    private readonly ConcurrentDictionary<string,(string Source, DateTime Stamp, long Size, JsonObject Prompt)> cache = new();
    private readonly ComfyProgress progress=new();
    private readonly OutputArchive archive;
    private readonly CancellationTokenSource shutdown=new();
    private readonly ConcurrentDictionary<string,JobState> finished=new();
    private readonly ConcurrentDictionary<string,byte> active=new();
    private readonly string clientId;
    private volatile JobState[] dashboardJobs=[];
    private readonly SemaphoreSlim discoveryGate=new(1,1);
    private DiscoverySummary? discovery;

    public JobState[] DashboardJobs => dashboardJobs;

    public async Task<DiscoverySummary> Discover(bool refresh=false)
    {
        await discoveryGate.WaitAsync(shutdown.Token);
        try
        {
            if(discovery!=null&&!refresh)return discovery;
            var sources=await Task.Run(()=>new LocalDiscovery().Find(shutdown.Token),shutdown.Token);
            await Task.Run(()=>
            {
                Library.AddDiscoveredSources(sources.Workflows);
                Media.AddDiscoveredSources(sources.Inputs,sources.Outputs);
                Models.UseDiscoveredSources(sources.Models);
                Refresh();
            },shutdown.Token);
            var current=Library.Server;
            var verified=await Task.WhenAll(sources.Servers.Append(current).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(server=>Comfy.Check(server,shutdown.Token)));
            var engines=verified.Where(h=>h.Online&&(h.Version!=null||h.Device!=null)).ToArray();
            if(discovery==null&&!Library.HadSettings&&engines.Length>0&&!engines.Any(h=>h.Server==current)&&Library.Server==current)
                Library.SetServer(engines[0].Server);
            return discovery=new(sources.InstallRoots.Length,sources.Workflows.Length,sources.Models.Length,
                sources.Inputs.Length,sources.Outputs.Length,engines,sources.Limited);
        }
        finally {discoveryGate.Release();}
    }

    public string? SetOutputDirectory(string? path)
    {
        var folder=string.IsNullOrWhiteSpace(path)?null:OutputArchive.Folder(path);
        if(folder!=null)Media.AddFolder(folder,"output");
        Library.SetOutputDirectory(folder);
        return folder;
    }

    public void Refresh()
    {
        Library.Scan();
        cache.Clear();
    }

    public async Task<string> UseMedia(string id,CancellationToken ct=default)
    {
        var item=await Task.Run(()=>Media.Get(id),ct);
        await using var data=File.OpenRead(item.Path);
        return await Comfy.Upload(Library.Server,data,item.Name,ct);
    }

    public async Task<MediaItem> KeepResult(string id,int index,CancellationToken ct=default)
    {
        var job=await Status(id,ct);
        if(index<0 || index>=job.Files.Length || MediaLibrary.Mime(job.Files[index].Name)==null)
            throw new ArgumentException("找不到可收录的媒体产物。");
        var file=job.Files[index];
        using var response=await Comfy.OpenResult(file,null);
        response.EnsureSuccessStatusCode();
        await using var data=await response.Content.ReadAsStreamAsync(ct);
        return await Media.Import(file.Name,data,J.Id($"{job.Id}:{index}:{file.Url}"),ct:ct);
    }

    private async Task<JsonObject> Prompt(Workflow workflow, string server)
    {
        var info = new FileInfo(workflow.Path);
        if (!info.Exists) throw new InvalidOperationException("源文件已移走，请刷新工作流库。");
        var raw = Library.ReadJson(workflow.Path);
        if (Library.ExtractApi(raw) is { } rawApi) return (JsonObject)rawApi.DeepClone();
        if (cache.TryGetValue(workflow.Id,out var cached) && cached.Source == server &&
            cached.Stamp == info.LastWriteTimeUtc && cached.Size == info.Length)
            return (JsonObject)cached.Prompt.DeepClone();
        var bridge = CompileCanvas ?? throw new InvalidOperationException("桌面画布尚未就绪。");
        var converted = await bridge(server,raw);
        if (Library.ExtractApi(converted) == null) throw new InvalidOperationException("这张画布没有可执行的节点。请在原生画布检查输出节点。");
        cache[workflow.Id] = (server,info.LastWriteTimeUtc,info.Length,converted);
        return (JsonObject)converted.DeepClone();
    }

    public async Task<Detail> Details(string id, CancellationToken ct = default)
    {
        var entry = Library.Get(id);
        var server = Library.Server;
        var presets = Library.Presets(id);
        try
        {
            var defs = await Comfy.Schema(server, ct:ct);
            var prompt = await Prompt(entry,server);
            var missing = Missing(prompt,defs);
            return new(entry, Fields(prompt,defs), missing, presets);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or OperationCanceledException or IOException or JsonException)
        {
            return new(entry,[],[],presets,ex is HttpRequestException ? "请先连接本机 ComfyUI，再读取参数。" : ex.Message);
        }
    }

    public async Task<JobState> Run(string id,JsonObject? values,CancellationToken ct=default,string? outputDirectory=null)
    {
        var entry = Library.Get(id);
        var server = Library.Server;
        var folder=outputDirectory switch {null=>Library.OutputDirectory,""=>null,_=>OutputArchive.Folder(outputDirectory)};
        if(outputDirectory is {Length:>0}&&folder!=null)Media.AddFolder(folder,"output");
        var defs = await Comfy.Schema(server, ct:ct);
        var prompt = await Prompt(entry, server);
        var missing = Missing(prompt,defs);
        if (missing.Length > 0) throw new InvalidOperationException("当前实例缺少节点\n" + string.Join("\n", missing));
        Apply(prompt, Fields(prompt,defs),values);
        await progress.ConnectBriefly(server,clientId,ct);
        var taskId = await Comfy.Enqueue(server,prompt,clientId,ct);
        var run = new RunRecord(taskId,id,entry.Name,server,DateTimeOffset.Now,OutputDirectory:folder);
        Library.Record(run);
        active.TryAdd(run.Id,0);
        var queued=new JobState(run.Id,run.Name,run.WorkflowId,"queued",null,run.Created,[]);
        return queued with {Output=archive.Track(run,queued)};
    }

    public async Task<JobState> Status(string id, CancellationToken ct = default)
    {
        var run = Library.Runs().FirstOrDefault(x=>x.Id==id) ?? throw new InvalidOperationException("未找到此工作台的任务。");
        return await Observe(run,null,ct);
    }

    public async Task<JobState> RetryOutput(string id,CancellationToken ct=default)
    {
        archive.Retry(id);
        return await Status(id,ct);
    }

    private async Task<JobState> Observe(RunRecord run,JsonObject? queue,CancellationToken ct)
    {
        progress.Watch(run.Server,clientId);
        if(!finished.TryGetValue(run.Id,out var job))
        {
            job=await Comfy.Job(run,queue,ct,progress.Get(run.Server,run.Id));
            if(job.State is "success" or "error" or "cancelled")
            {
                finished[run.Id]=job;
                progress.Forget(run.Server,run.Id);
                active.TryRemove(run.Id,out _);
            }
            else if(job.State is "running" or "queued")active.TryAdd(run.Id,0);
        }
        return job with {Output=archive.Track(run,job)};
    }

    public async Task<JobState[]> Recent(int limit,CancellationToken ct=default,bool includeActive=false)
    {
        var all=Library.Runs();
        var count=Math.Clamp(limit,1,30);
        var recent=all.Take(count).Select(x=>x.Id).ToHashSet();
        var candidates=includeActive?all:all.Take(count).ToArray();
        var queueTasks=candidates.Where(x=>!x.Cancelled&&!finished.ContainsKey(x.Id)).Select(x=>x.Server).Distinct().Select(async server=>
        {
            progress.Watch(server,clientId);
            try {return (server,Queue:(JsonObject?)await Comfy.Queue(server,ct));}
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException)
            {return (server,Queue:(JsonObject?)null);}
        });
        var queues=(await Task.WhenAll(queueTasks)).ToDictionary(x=>x.server,x=>x.Queue);
        var queued=queues.Values.Where(x=>x!=null)
            .SelectMany(x=>J.Arr(x!["queue_running"]).Concat(J.Arr(x["queue_pending"]))).Select(Comfy.QueueId).ToHashSet();
        var recentlyFinished=DateTimeOffset.Now.AddMinutes(-5);
        var entries=candidates.Where(run=>recent.Contains(run.Id)||active.ContainsKey(run.Id)||queued.Contains(run.Id)||
            (run.OutputDirectory!=null&&!finished.ContainsKey(run.Id))||
            (includeActive&&finished.GetValueOrDefault(run.Id)?.Finished>=recentlyFinished)).ToArray();
        var jobs=await Task.WhenAll(entries.Select(async run=>
        {
            var queue=queues.GetValueOrDefault(run.Server);
            try
            {
                if(queue!=null||run.Cancelled||finished.ContainsKey(run.Id))return await Observe(run,queue,ct);
            }
            catch(Exception ex) when(ex is HttpRequestException or InvalidOperationException or TaskCanceledException) { }
            var offline=new JobState(run.Id,run.Name,run.WorkflowId,"offline",null,run.Created,[]);
            return offline with {Output=archive.Track(run,offline)};
        }));
        return jobs;
    }

    private async Task MonitorJobs(CancellationToken ct)
    {
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(4));
                try { dashboardJobs=await Recent(20,timeout.Token,true); }
                catch(Exception ex) when(ex is HttpRequestException or InvalidOperationException or OperationCanceledException or JsonException) { }
            } while(await timer.WaitForNextTickAsync(ct));
        }
        catch(OperationCanceledException) { }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        progress.Dispose();
        archive.Dispose();
    }

    public async Task CancelPending(string id, CancellationToken ct = default)
    {
        var rec = Library.Runs().FirstOrDefault(x=>x.Id==id) ?? throw new InvalidOperationException("未找到此工作台的任务。");
        var q = await Comfy.Queue(rec.Server,ct);
        if (!J.Arr(q["queue_pending"]).Any(x=>Comfy.QueueId(x)==id)) throw new InvalidOperationException("任务已开始或结束。");
        await Comfy.RemovePending(rec.Server,id,ct);
        var state = await Comfy.Job(rec,ct:ct);
        if (state.State == "unknown") Library.MarkCancelled(id);
        else throw new InvalidOperationException("任务在取消前已开始运行。");
    }

    public async Task StopRunning(string id,CancellationToken ct=default)
    {
        var run=Library.Runs().FirstOrDefault(x=>x.Id==id) ?? throw new InvalidOperationException("未找到此工作台的任务。");
        var health=await Comfy.Check(run.Server,ct);
        if (!Version.TryParse(health.Version,out var version) || version < new Version(0,33,1))
            throw new InvalidOperationException("这个实例未通过定向停止兼容性检查，请在其原生画布上管理任务。");
        var q=await Comfy.Queue(run.Server,ct);
        if(!J.Arr(q["queue_running"]).Any(x=>Comfy.QueueId(x)==id)) throw new InvalidOperationException("任务已不在运行。");
        await Comfy.Interrupt(run.Server,id,ct);
    }

    public async Task StartBackend()
    {
        const string script = @"C:\AI-Video\START_COMFYUI_SSD.ps1";
        var server = Comfy.LocalAddress(Library.Server);
        if (server.Port != 8188 || !File.Exists(script))
            throw new InvalidOperationException("该实例没有配置启动脚本。请在 ComfyUI Launcher 启动后重新连接。");
        if ((await Comfy.Check(Library.Server)).Online) return;
        var info = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] {"-NoProfile","-NonInteractive","-File",script}) info.ArgumentList.Add(arg);
        using var proc = Process.Start(info) ?? throw new InvalidOperationException("未能启动 ComfyUI 脚本。");
        var errTask = proc.StandardError.ReadToEndAsync();
        var outTask = proc.StandardOutput.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        await proc.WaitForExitAsync(timeout.Token);
        await outTask;
        var error = await errTask;
        if (proc.ExitCode != 0) throw new InvalidOperationException(error.Length > 1000 ? error[..1000] : error.Trim());
    }

    private static string[] Missing(JsonObject prompt, JsonObject defs) =>
        [.. prompt.Select(n=>J.Str(n.Value?["class_type"])).Where(x=>x!=null&&!defs.ContainsKey(x)).Select(x=>x!).Distinct().Order()];

    internal static Parameter[] Fields(JsonObject prompt, JsonObject defs)
    {
        var fields = new List<Parameter>();
        foreach (var (id, raw) in prompt)
        {
            var node = J.Obj(raw);
            var type = J.Str(node["class_type"]) ?? "";
            var schema = J.Obj(defs[type]);
            var inputs = J.Obj(node["inputs"]);
            var possible = J.Obj(schema["input"]);
            var required = J.Obj(possible["required"]);
            var titles = J.Obj(node["_meta"]);
            var group = J.Str(titles["title"]) ?? J.Str(schema["display_name"]) ?? type;
            foreach (var name in inputs.Select(x=>x.Key).Concat(required.Select(x=>x.Key)).Distinct())
            {
                var (spec,needed) = InputSpec(possible,name);
                var descriptor = J.Arr(spec);
                var metadata = descriptor.Count>1 ? J.Obj(descriptor[1]) : new();
                var value = inputs[name] ?? metadata["default"];
                if (value is JsonArray link && link.Count == 2 && J.Str(link[0]) is { } upstream && prompt.ContainsKey(upstream)) continue;
                if (value is JsonArray legacyLink && legacyLink.Count==2 && legacyLink[0] is JsonValue legacy &&
                    legacy.TryGetValue<int>(out var legacyId) && prompt.ContainsKey(legacyId.ToString())) continue;
                var types = descriptor.FirstOrDefault();
                var declared = J.Str(types);
                var options = types as JsonArray ?? metadata["options"] as JsonArray;
                var choices = options == null ? Array.Empty<string>() : options.Select(x =>
                    J.Str(x) ?? J.Str(J.Obj(x)["key"]) ?? (x is JsonValue ? x.ToJsonString() : null)).OfType<string>().ToArray();
                if (declared is "COMFY_DYNAMICCOMBO_V3") choices = []; // Its dependent fields are edited in the native canvas.
                var kind = declared switch
                {
                    "INT" => "int", "FLOAT" => "float", "BOOLEAN" => "bool",
                    "STRING" when J.Flag(metadata["multiline"]) => "textarea",
                    "STRING" => "text",
                    _ when choices.Length>0 => "select",
                    _ => Primitive(value)
                };
                var media = type.StartsWith("Load",StringComparison.OrdinalIgnoreCase) &&
                    (name is "image" or "video" or "audio" or "file") &&
                    (type.Contains("Image",StringComparison.OrdinalIgnoreCase) || type.Contains("Video",StringComparison.OrdinalIgnoreCase) || type.Contains("Audio",StringComparison.OrdinalIgnoreCase));
                if(media) kind="media";
                if (kind=="skip" || (declared is "COMFY_DYNAMICCOMBO_V3" or "COMFY_AUTOGROW_V3")) continue;
                if (value is null && choices.Length>0) value=JsonValue.Create(choices[0]);
                var primary = media || name is "text" or "prompt" or "positive_prompt" or "negative_prompt" or "seed" or "noise_seed"
                    or "width" or "height" or "length" or "duration" or "steps" or "fps" or "cfg" or "denoise";
                var hint = J.Str(metadata["tooltip"]);
                fields.Add(new($"{id}.{name}",id,type,group,name,J.Str(metadata["display_name"])??Label(name),
                    kind,J.Copy(value),choices,Num(metadata["min"]),Num(metadata["max"]),Num(metadata["step"]),hint,needed,primary));
            }
        }
        return [..fields.OrderByDescending(x=>x.Primary)];
    }

    private static (JsonNode?,bool) InputSpec(JsonObject input, string name)
    {
        foreach (var section in new[]{"required","optional"})
            if (J.Obj(input[section]).TryGetPropertyValue(name,out var val)) return (val,section=="required");
        return (null,false);
    }

    private static string Primitive(JsonNode? n) => n switch
    {
        JsonValue v when v.TryGetValue<bool>(out _) => "bool",
        JsonValue v when v.TryGetValue<string>(out var s) => s.Contains('\n') ? "textarea" : "text",
        JsonValue v when v.GetValueKind()==JsonValueKind.Number => "float",
        _ => "skip"
    };

    private static double? Num(JsonNode? n) =>
        n is JsonValue v && double.TryParse(v.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var d) ? d : null;

    private static string Label(string s) => s switch
    {
        "text" or "prompt" or "positive_prompt" => "提示词",
        "negative_prompt" => "负面提示词",
        "image" => "输入图片", "audio" => "输入音频", "video" => "输入视频",
        "width" => "宽度", "height" => "高度", "length" => "帧数", "duration" => "时长", "fps" => "帧率",
        "seed" or "noise_seed" => "种子", "steps" => "采样步数", "cfg" => "CFG", "denoise" => "降噪强度",
        "filename_prefix" => "输出文件名前缀", "ckpt_name" or "unet_name" => "模型", "sampler_name" => "采样器",
        "scheduler" => "调度器", "lora_name" => "LoRA", "batch_size" => "批量大小", _ => s
    };

    private static void Apply(JsonObject prompt,Parameter[] fields,JsonObject? changes)
    {
        if (changes==null) return;
        var byKey=fields.ToDictionary(x=>x.Key);
        foreach (var (key,value) in changes)
        {
            if (!byKey.TryGetValue(key,out var p)) throw new ArgumentException($"参数 {key} 不可编辑或已失效。");
            JsonNode output = p.Kind switch {
                "int" => Number(p,value,true),
                "float" => Number(p,value,false),
                "bool" when value?.GetValueKind() is JsonValueKind.False or JsonValueKind.True => value.DeepClone(),
                "select" or "media" or "text" or "textarea" when J.Str(value) is { } str && str.Length <= 100_000
                    => JsonValue.Create(str)!,
                _ => throw new ArgumentException($"参数 {p.Label} 类型不符合要求。")
            };
            if (p.Kind=="select" && p.Options.Length>0 && !p.Options.Contains(J.Str(output), StringComparer.Ordinal)
                && J.Str(output)!=J.Str(p.Value))
                throw new ArgumentException($"{p.Label} 不在当前模型或节点的可选列表内。");
            if (p.Kind=="media" && J.Str(output) is { } path && (Path.IsPathRooted(path)
                || path.Replace('\\','/').Split('/').Any(x=>x=="..") || path.Contains(':')))
                throw new ArgumentException("素材请通过上传选择，或使用 ComfyUI 输入目录中的相对文件名。");
            J.Obj(prompt[p.Node]?["inputs"])[p.Name]=output;
        }
    }

    private static JsonNode Number(Parameter p, JsonNode? value, bool integer)
    {
        var s=J.Str(value)??value?.ToJsonString();
        if (string.IsNullOrEmpty(s) || !double.TryParse(s,NumberStyles.Float,CultureInfo.InvariantCulture,out var v) ||
            !double.IsFinite(v) || (p.Min.HasValue && v<p.Min.Value) || (p.Max.HasValue && v>p.Max.Value))
            throw new ArgumentException($"{p.Label} 超出可用范围。");
        if (!integer) return JsonValue.Create(v)!;
        if (long.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out var signed)) return JsonValue.Create(signed)!;
        if (ulong.TryParse(s,NumberStyles.Integer,CultureInfo.InvariantCulture,out var unsigned)) return JsonValue.Create(unsigned)!;
        throw new ArgumentException($"{p.Label} 需要整数。");
    }
}
