using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;

namespace WorkflowDesk;

internal sealed class McpHost(Desk desk) : IAsyncDisposable
{
    private WebApplication? host;
    public string Url => $"http://127.0.0.1:{desk.Library.McpPort}/mcp";
    public string? Error { get; private set; }
    public bool Ready => host is not null && Error is null;

    public async Task Start()
    {
        try
        {
            var config = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = desk.Library.Home });
            config.Logging.ClearProviders();
            config.WebHost.UseUrls($"http://127.0.0.1:{desk.Library.McpPort}");
            config.Services.AddSingleton(desk);
            config.Services.AddMcpServer(o => o.ServerInfo = new() {Name="comfy-workflow-desk",Version="1.7.1"})
                .WithHttpTransport(o => o.Stateless = true).WithTools<DeskTools>();
            var web = config.Build();
            web.Use(async (context,next) =>
            {
                if (context.Request.Path.StartsWithSegments("/mcp"))
                {
                    var origin = context.Request.Headers.Origin.ToString();
                    var expectedOrigin = $"http://127.0.0.1:{desk.Library.McpPort}";
                    if (context.Request.Host.Value != $"127.0.0.1:{desk.Library.McpPort}" ||
                        (origin != "" && origin != expectedOrigin))
                    {
                        context.Response.StatusCode=403;
                        return;
                    }
                    var actual=Encoding.UTF8.GetBytes(context.Request.Headers.Authorization.ToString());
                    var wanted=Encoding.UTF8.GetBytes("Bearer "+desk.Library.Token);
                    if (!CryptographicOperations.FixedTimeEquals(actual,wanted))
                    {
                        context.Response.StatusCode=401;
                        context.Response.Headers.WWWAuthenticate="Bearer";
                        return;
                    }
                }
                await next(context);
            });
            web.MapMcp("/mcp");
            web.MapGet("/health",()=>new {name="WorkflowDesk",mcp=Url});
            await web.StartAsync();
            host=web;
        }
        catch (Exception ex)
        {
            Error=ex.Message;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (host==null) return;
        await host.StopAsync();
        await host.DisposeAsync();
    }
}

[McpServerToolType]
internal sealed class DeskTools
{
    [McpServerTool(Name="list_workflows"), Description("查找本机工作流库中的 ComfyUI 工作流。返回工作流 ID、类型和来源。")]
    public static object ListWorkflows(Desk desk, [Description("名称或路径关键词，可省略。")] string? query=null,
        [Description("video、image、audio 或 other，可省略。")] string? category=null, bool favorites_only=false) =>
        desk.Library.List(query,category,favorites_only).Select(w=>new {w.Id,w.Name,w.OriginalName,w.Kind,w.Category,w.Source,w.Relative,w.Nodes});

    [McpServerTool(Name="inspect_workflow"), Description("读取工作流的可编辑输入、默认值、节点兼容情况和预设。运行前通过此工具获取参数键。")]
    public static Task<Detail> InspectWorkflow(Desk desk, string workflow_id, CancellationToken cancellationToken) =>
        desk.Details(workflow_id,cancellationToken);

    [McpServerTool(Name="run_workflow"), Description("将已索引工作流提交给本机 ComfyUI。overrides 用 inspect_workflow 返回的 key 作键。返回任务 ID，任务异步执行。")]
    public static Task<JobState> RunWorkflow(Desk desk, string workflow_id, CancellationToken cancellationToken,
        Dictionary<string,JsonElement>? overrides=null) =>
        desk.Run(workflow_id,overrides is null ? new() : J.Obj(JsonSerializer.SerializeToNode(overrides)),cancellationToken);

    [McpServerTool(Name="get_job"), Description("查询任务状态、实时节点进度、错误、输出保存状态和生成文件。")]
    public static Task<JobState> GetJob(Desk desk,string job_id,CancellationToken cancellationToken) =>
        desk.Status(job_id,cancellationToken);

    [McpServerTool(Name="list_jobs"), Description("查询本工作台提交的近期任务。")]
    public static Task<JobState[]> ListJobs(Desk desk,CancellationToken cancellationToken,int limit=12) =>
        desk.Recent(limit,cancellationToken);

    [McpServerTool(Name="retry_job_output"), Description("重试把指定任务的产物保存到该任务原选的目录。")]
    public static Task<JobState> RetryJobOutput(Desk desk,string job_id,CancellationToken cancellationToken) =>
        desk.RetryOutput(job_id,cancellationToken);

    [McpServerTool(Name="cancel_queued_job"), Description("取消仍在排队的本工作台任务。")]
    public static async Task<object> CancelQueuedJob(Desk desk,string job_id,CancellationToken cancellationToken)
    {
        await desk.CancelPending(job_id,cancellationToken);
        return new {job_id,status="cancelled"};
    }

    [McpServerTool(Name="stop_running_job"), Description("在支持定向停止的 ComfyUI 实例中停止本工作台提交的指定任务。")]
    public static async Task<object> StopRunningJob(Desk desk,string job_id,CancellationToken cancellationToken)
    {
        await desk.StopRunning(job_id,cancellationToken);
        return new {job_id,status="stop_requested"};
    }

    [McpServerTool(Name="upload_input"), Description("把 Base64 编码的图片、视频或音频上传为 ComfyUI 输入素材（最大 16 MB）；返回可写入工作流参数的素材文件名。")]
    public static async Task<object> UploadInput(Desk desk,string filename,string content_base64,CancellationToken cancellationToken)
    {
        if(content_base64.Length>23_000_000) throw new ArgumentException("MCP 单次素材上传最大 16 MB。");
        byte[] bytes=Convert.FromBase64String(content_base64);
        if(bytes.Length>16 * 1024 * 1024) throw new ArgumentException("MCP 单次素材上传最大 16 MB。");
        using var input=new MemoryStream(bytes,false);
        string name=await desk.Comfy.Upload(desk.Library.Server,input,filename,cancellationToken);
        return new {filename=name};
    }

    [McpServerTool(Name="get_comfy_status"), Description("检查本机 ComfyUI 连接、版本和当前排队数量。")]
    public static Task<Health> GetComfyStatus(Desk desk,CancellationToken cancellationToken) =>
        desk.Comfy.Check(desk.Library.Server,cancellationToken);

    [McpServerTool(Name="list_local_models"), Description("只读查询本地 ComfyUI 模型文件、大小、类型及来源目录。")]
    public static ModelInventory ListLocalModels(Desk desk,string? query=null,bool refresh=false)
    {
        var inventory=desk.Models.List(refresh);
        return string.IsNullOrWhiteSpace(query)?inventory:inventory with {
            Models=[..inventory.Models.Where(x=>$"{x.Name} {x.Kind} {x.Path}".Contains(query.Trim(),StringComparison.OrdinalIgnoreCase))]
        };
    }

    [McpServerTool(Name="list_media"), Description("分页搜索本机媒体。role 为 output（生成产物）或 asset（素材库），kind 可选 image、video、audio。返回媒体 ID 和已有索引来源。")]
    public static MediaPage ListMedia(Desk desk,string role="output",string? query=null,string? kind=null,string? source_id=null,
        bool favorites_only=false,int page=1,int page_size=24,bool refresh=false) =>
        desk.Media.List(role,query,kind,source_id,favorites_only,page,page_size,refresh:refresh);

    [McpServerTool(Name="get_media"), Description("使用本机媒体 ID 读取文件路径、类型、来源、收藏、标签与备注。")]
    public static MediaItem GetMedia(Desk desk,string media_id) => desk.Media.Get(media_id);

    [McpServerTool(Name="edit_media"), Description("更新指定媒体的名称、标签与备注。传入完整的元数据字段。")]
    public static MediaItem EditMedia(Desk desk,string media_id,string title,string[] tags,string note) =>
        desk.Media.Edit(media_id,title,tags,note);

    [McpServerTool(Name="save_media_as_asset"), Description("将已索引的产物复制到受管理的素材库，返回素材 ID。")]
    public static Task<MediaItem> SaveMediaAsAsset(Desk desk,string media_id,CancellationToken cancellationToken) =>
        desk.Media.SaveAsset(media_id,cancellationToken);

    [McpServerTool(Name="save_job_media_as_asset"), Description("将本工作台任务的某个产物加入素材库。file_index 使用 get_job 返回的 files 顺序，从 0 开始。")]
    public static Task<MediaItem> SaveJobMediaAsAsset(Desk desk,string job_id,int file_index,CancellationToken cancellationToken) =>
        desk.KeepResult(job_id,file_index,cancellationToken);

    [McpServerTool(Name="prepare_media_input"), Description("把已索引的媒体上传给当前 ComfyUI，并返回可以写入工作流参数的 filename。")]
    public static async Task<object> PrepareMediaInput(Desk desk,string media_id,CancellationToken cancellationToken) =>
        new {filename=await desk.UseMedia(media_id,cancellationToken)};
}
