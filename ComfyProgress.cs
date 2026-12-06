using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WorkflowDesk;

internal record RunProgress(string? Node=null,string? Label=null,double? Value=null,double? Max=null,
    int? CompletedNodes=null,DateTimeOffset? Started=null);

internal sealed class ComfyProgress : IDisposable
{
    private sealed class Link
    {
        public TaskCompletionSource Connected { get; }=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<string,RunProgress> Jobs { get; }=new();
    }
    private readonly ConcurrentDictionary<string,Lazy<Link>> links=new();
    private readonly CancellationTokenSource shutdown=new();

    public void Watch(string server,string clientId) => _=WatchLink(server,clientId);

    public async Task ConnectBriefly(string server,string clientId,CancellationToken ct)
    {
        try { await WatchLink(server,clientId).Connected.Task.WaitAsync(TimeSpan.FromSeconds(1.5),ct); }
        catch(TimeoutException) { }
    }

    public RunProgress? Get(string server,string id) =>
        links.TryGetValue(server,out var link)?link.Value.Jobs.GetValueOrDefault(id):null;

    public void Forget(string server,string id)
    {
        if(links.TryGetValue(server,out var link))link.Value.Jobs.TryRemove(id,out _);
    }

    private Link WatchLink(string server,string clientId) => links.GetOrAdd(server,value=>new Lazy<Link>(()=>
    {
        var link=new Link();
        var endpoint=new UriBuilder(Comfy.LocalAddress(value)){Scheme="ws",Path="/ws",Query="clientId="+clientId}.Uri;
        _=Task.Run(()=>Receive(link,endpoint,shutdown.Token));
        return link;
    })).Value;

    private static async Task Receive(Link link,Uri endpoint,CancellationToken ct)
    {
        while(!ct.IsCancellationRequested)
        {
            using var socket=new ClientWebSocket();
            socket.Options.Proxy=null;
            try
            {
                using var connecting=CancellationTokenSource.CreateLinkedTokenSource(ct);
                connecting.CancelAfter(TimeSpan.FromSeconds(5));
                await socket.ConnectAsync(endpoint,connecting.Token);
                await ReadMessages(socket,link,ct);
            }
            catch(Exception ex) when(ex is WebSocketException or HttpRequestException or OperationCanceledException or IOException) { }
            try { await Task.Delay(1800,ct); }
            catch(OperationCanceledException) { return; }
        }
    }

    private static async Task ReadMessages(ClientWebSocket socket,Link link,CancellationToken ct)
    {
        var buffer=new byte[16 * 1024];
        using var frame=new MemoryStream();
        string? active=null;
        while(socket.State==WebSocketState.Open)
        {
            var result=await socket.ReceiveAsync(buffer.AsMemory(),ct);
            if(result.MessageType==WebSocketMessageType.Close)return;
            if(result.MessageType==WebSocketMessageType.Text&&frame.Length<=4 * 1024 * 1024)
                frame.Write(buffer,0,result.Count);
            if(!result.EndOfMessage)continue;
            try
            {
                if(result.MessageType!=WebSocketMessageType.Text||frame.Length is 0 or >4 * 1024 * 1024)continue;
                var msg=J.Obj(JsonNode.Parse(frame.GetBuffer().AsSpan(0,(int)frame.Length)));
                var type=J.Str(msg["type"]);
                if(type=="status")link.Connected.TrySetResult();
                var data=J.Obj(msg["data"]);
                var id=J.Str(data["prompt_id"])??active;
                if(id==null)continue;
                if(type=="execution_start")active=id;
                if(type is "execution_success" or "execution_error" or "execution_interrupted")
                {
                    if(active==id)active=null;
                    continue;
                }
                if(type is not ("execution_start" or "executing" or "execution_cached" or "progress" or "progress_state"))continue;
                if(link.Jobs.Count>256)
                    foreach(var stale in link.Jobs.Keys.Where(x=>x!=id).Take(64))link.Jobs.TryRemove(stale,out _);
                link.Jobs.AddOrUpdate(id,_=>Update(new(),type,data),(_,before)=>Update(before,type,data));
            }
            catch(JsonException) { }
            finally {frame.SetLength(0);}
        }
    }

    private static RunProgress Update(RunProgress before,string? type,JsonObject data)
    {
        var node=J.Str(data["node"]);
        return type switch
        {
            "execution_start"=>new(Started:ReadTime(data["timestamp"])??DateTimeOffset.Now),
            "executing" when node!=null && node!=before.Node=>before with {Node=node,Value=null,Max=null},
            "progress"=>Numbers(before,node??before.Node,data),
            "progress_state"=>ProgressState(before,J.Obj(data["nodes"])),
            "execution_cached"=>before with {CompletedNodes=J.Arr(data["nodes"]).Count},
            _=>before
        };
    }

    private static RunProgress ProgressState(RunProgress before,JsonObject nodes)
    {
        var completed=nodes.Count(x=>J.Str(J.Obj(x.Value)["state"])=="finished");
        var entry=nodes.FirstOrDefault(x=>J.Str(J.Obj(x.Value)["state"])=="running");
        if(entry.Key!=null)
        {
            var row=J.Obj(entry.Value);
            return Numbers(before,entry.Key,row) with {CompletedNodes=Math.Max(before.CompletedNodes??0,completed)};
        }
        return before with {CompletedNodes=Math.Max(before.CompletedNodes??0,completed)};
    }

    private static RunProgress Numbers(RunProgress before,string? node,JsonObject data)
    {
        var value=J.Num(data["value"]);
        var max=J.Num(data["max"]);
        var known=max>0&&value>=0;
        return before with {Node=node,Value=known?Math.Min(value!.Value,max!.Value):null,Max=known?max:null};
    }

    internal static DateTimeOffset? ReadTime(JsonNode? node)
    {
        if(node is JsonValue v&&v.TryGetValue<long>(out var time)&&time is >0 and <=253402300799999)
            return DateTimeOffset.FromUnixTimeMilliseconds(time);
        return null;
    }

    public void Dispose() => shutdown.Cancel();
}
