using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace WorkflowDesk;

internal static class Program
{
    public const string DisplayName="AI 创作台";
    public const string WindowTitle=DisplayName+" · ComfyUI";

    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        try
        {
            var instance="Local\\WorkflowDesk-"+J.Id(Library.StateFolder.ToUpperInvariant());
            using var wake=new EventWaitHandle(false,EventResetMode.AutoReset,instance+"-restore");
            using var guard=new Mutex(true,instance,out var first);
            if(!first) {wake.Set();return;}
            var library = new Library();
            using var desk = new Desk(library, new Comfy());
            var mcp = new McpHost(desk);
            using var frame = new MainWindow(desk,mcp);
            var restore=ThreadPool.RegisterWaitForSingleObject(wake,(_,_)=>frame.RequestRestore(),null,Timeout.Infinite,false);
            try { Application.Run(frame); }
            finally { restore.Unregister(null); }
            Task.Run(async ()=>await mcp.DisposeAsync()).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message,DisplayName,MessageBoxButtons.OK,MessageBoxIcon.Error);
        }
    }
}

internal sealed class MainWindow : Form
{
    private const string BoardUrl="https://workflowdesk.local/";
    private readonly Desk desk;
    private readonly McpHost mcp;
    private readonly Icon? productIcon;
    private readonly DeskTray tray;
    private readonly MediaPreview mediaPreview;
    private readonly WebView2 dashboard = new() { Dock=DockStyle.Fill };
    private readonly WebView2 compiler = new() { Dock=DockStyle.Fill, Visible=false };
    private readonly SemaphoreSlim buildLock = new(1,1);
    private CoreWebView2Environment? environment;
    private string? compilerServer;
    private int activeDialogs;
    private bool exitRequested;

    public MainWindow(Desk desk,McpHost mcp)
    {
        this.desk=desk;
        this.mcp=mcp;
        mediaPreview=new MediaPreview(desk.Library.Home);
        Text=Program.WindowTitle;
        using var iconFile=Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkflowDesk.Guangxu.ico");
        if(iconFile!=null)productIcon=new Icon(iconFile);
        var visibleIcon=productIcon??SystemIcons.Application;
        Icon=visibleIcon;
        tray=new DeskTray(visibleIcon,()=>desk.DashboardJobs,RestoreWindow,OpenTrayJobs,ExitFromTray);
        StartPosition=FormStartPosition.CenterScreen;
        Width=1340;
        Height=900;
        MinimumSize=new Size(930,640);
        BackColor=Color.FromArgb(239,244,239);
        Controls.Add(compiler);
        Controls.Add(dashboard);
        desk.CompileCanvas= (server, workflow) => OnUi(()=>Compile(server,workflow));
        Shown+=async (_,_)=>await LoadView();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if(e.CloseReason==CloseReason.UserClosing&&!exitRequested)
        {
            e.Cancel=true;
            Hide();
            tray.Enter();
        }
        base.OnFormClosing(e);
    }

    private void RestoreWindow()
    {
        if(IsDisposed||Disposing||exitRequested)return;
        tray.Restore();
        Show();
        if(WindowState==FormWindowState.Minimized)WindowState=FormWindowState.Normal;
        Activate();
    }

    public void RequestRestore()
    {
        if(!IsHandleCreated||IsDisposed)return;
        try {BeginInvoke((Action)RestoreWindow);}
        catch(InvalidOperationException) { }
    }

    private async void OpenTrayJobs(string? id)
    {
        RestoreWindow();
        if(dashboard.CoreWebView2 is not { } core)return;
        try {await core.ExecuteScriptAsync($"void openTrayJobs({JsonSerializer.Serialize(id)})");}
        catch(InvalidOperationException) { }
    }

    private void ExitFromTray()
    {
        exitRequested=true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing)tray?.Dispose();
        base.Dispose(disposing);
        if(disposing)productIcon?.Dispose();
    }

    private static Stream UiResource(string name) => Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkflowDesk.Ui."+name)
        ??throw new InvalidOperationException($"界面资源 {name} 缺失。");

    private static string Resource(string name)
    {
        using var file=UiResource(name);
        using var reader=new StreamReader(file);
        return reader.ReadToEnd();
    }

    private async Task LoadView()
    {
        try
        {
            environment=await CoreWebView2Environment.CreateAsync(userDataFolder:Path.Combine(desk.Library.Home,"WebView"));
            await dashboard.EnsureCoreWebView2Async(environment);
            var core=dashboard.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled=false;
            core.Settings.AreDevToolsEnabled=false;
            core.Settings.IsStatusBarEnabled=false;
            core.NewWindowRequested+= (_, e) => e.Handled=true;
            core.NavigationStarting+= (_, e)=> { if (e.Uri!=BoardUrl) e.Cancel=true; };
            core.WebMessageReceived+= HandleMessage;
            using var mark=UiResource("Guangxu.png");
            using var markData=new MemoryStream();
            mark.CopyTo(markData);
            var html=Resource("index.html")
                .Replace("/*__STYLE__*/",Resource("style.css")+"\n"+Resource("media.css"))
                .Replace("/*__BRAND_MARK__*/",Convert.ToBase64String(markData.ToArray()))
                .Replace("/*__MEDIA_SCRIPT__*/",Resource("media.js"))
                .Replace("/*__JOBS_SCRIPT__*/",Resource("jobs.js"))
                .Replace("/*__MODELS_SCRIPT__*/",Resource("models.js"))
                .Replace("/*__SCRIPT__*/",Resource("app.js"));
            var bytes=Encoding.UTF8.GetBytes(html);
            core.AddWebResourceRequestedFilter(BoardUrl+"*",CoreWebView2WebResourceContext.Document);
            core.AddWebResourceRequestedFilter(BoardUrl+"media/*",CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter(BoardUrl+"asset/*",CoreWebView2WebResourceContext.All);
            core.AddWebResourceRequestedFilter(BoardUrl+"assetthumb/*",CoreWebView2WebResourceContext.All);
            core.WebResourceRequested+=async(_,e)=>
            {
                if(e.Request.Uri==BoardUrl)
                    e.Response=environment.CreateWebResourceResponse(new MemoryStream(bytes,false),200,"OK",
                        "Content-Type: text/html; charset=utf-8\r\nCache-Control: no-store");
                else if(e.Request.Uri.StartsWith(BoardUrl+"media/",StringComparison.Ordinal)) await ServeResult(e);
                else if(e.Request.Uri.StartsWith(BoardUrl+"asset/",StringComparison.Ordinal)) await ServeMedia(e,false);
                else if(e.Request.Uri.StartsWith(BoardUrl+"assetthumb/",StringComparison.Ordinal)) await ServeMedia(e,true);
            };
            core.Navigate(BoardUrl);
            await mcp.Start();
        }
        catch(Exception ex)
        {
            MessageBox.Show(this,ex.Message,"工作台启动失败",MessageBoxButtons.OK,MessageBoxIcon.Error);
            ExitFromTray();
        }
    }

    private async Task ServeMedia(CoreWebView2WebResourceRequestedEventArgs e,bool thumbnail)
    {
        var env=environment!;
        using var wait=e.GetDeferral();
        try
        {
            var pieces=new Uri(e.Request.Uri).AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
            if(pieces.Length!=2 || e.Request.Method!="GET") throw new ArgumentException("媒体路径无效。");
            var item=await Task.Run(()=>desk.Media.Get(pieces[1]));
            if(thumbnail)
            {
                var thumb=await mediaPreview.Thumbnail(item) ?? throw new FileNotFoundException();
                e.Response=env.CreateWebResourceResponse(thumb.Stream,200,"OK",
                    $"Content-Type: {thumb.Mime}\r\nContent-Length: {thumb.Stream.Length}\r\nCache-Control: private, max-age=3600");
                return;
            }
            var range=e.Request.Headers.Contains("Range")?e.Request.Headers.GetHeader("Range"):null;
            var data=MediaPreview.Open(item,range);
            var reason=data.Code switch {206=>"Partial Content",416=>"Range Not Satisfiable",_=>"OK"};
            e.Response=env.CreateWebResourceResponse(data.Stream,data.Code,reason,data.Headers);
        }
        catch
        {
            e.Response=env.CreateWebResourceResponse(Stream.Null,404,"Not Found","");
        }
    }

    private async Task ServeResult(CoreWebView2WebResourceRequestedEventArgs e)
    {
        var env=environment!;
        using var wait=e.GetDeferral();
        HttpResponseMessage? response=null;
        try
        {
            var pieces=new Uri(e.Request.Uri).AbsolutePath.Split('/',StringSplitOptions.RemoveEmptyEntries);
            if(pieces.Length!=3 || !int.TryParse(pieces[2],out var number) || number<0 || e.Request.Method!="GET")
                throw new InvalidOperationException("产物路径有误。");
            var job=await desk.Status(pieces[1]);
            if(number>=job.Files.Length || job.Files[number].Kind is not ("image" or "audio" or "video"))
                throw new InvalidOperationException("该产物无预览。");
            var range=e.Request.Headers.Contains("Range")?e.Request.Headers.GetHeader("Range"):null;
            response=await Comfy.OpenResult(job.Files[number],range);
            var source=await response.Content.ReadAsStreamAsync();
            var headers=new StringBuilder();
            if(response.Content.Headers.ContentType is { } type) headers.Append("Content-Type: ").Append(type).Append("\r\n");
            if(response.Content.Headers.ContentLength is { } length) headers.Append("Content-Length: ").Append(length).Append("\r\n");
            if(response.Content.Headers.ContentRange is { } contentRange) headers.Append("Content-Range: ").Append(contentRange).Append("\r\n");
            if(response.Headers.AcceptRanges.Count>0) headers.Append("Accept-Ranges: ").AppendJoin(", ",response.Headers.AcceptRanges).Append("\r\n");
            headers.Append("Cache-Control: private, max-age=30");
            e.Response=env.CreateWebResourceResponse(new ResultStream(source,response),(int)response.StatusCode,response.ReasonPhrase??"OK",headers.ToString());
            response=null;
        }
        catch
        {
            e.Response=env.CreateWebResourceResponse(Stream.Null,404,"Not Found","");
        }
        finally { response?.Dispose(); }
    }

    private sealed class ResultStream(Stream inner,HttpResponseMessage response):Stream
    {
        public override bool CanRead=>inner.CanRead;
        public override bool CanSeek=>inner.CanSeek;
        public override bool CanWrite=>false;
        public override long Length=>response.Content.Headers.ContentLength??inner.Length;
        public override long Position { get=>inner.Position; set=>inner.Position=value; }
        public override void Flush() { }
        public override int Read(byte[] buffer,int offset,int count)=>inner.Read(buffer,offset,count);
        public override long Seek(long offset,SeekOrigin origin)=>inner.Seek(offset,origin);
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if(disposing) response.Dispose();
            base.Dispose(disposing);
        }
    }



    private void Reply(string id,object? value,string? error=null)
    {
        if (IsDisposed || dashboard.CoreWebView2==null) return;
        dashboard.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(new {id,value,error},J.Options));
    }

    private async void HandleMessage(object? _,CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != BoardUrl) return;
        string id="";
        try
        {
            var msg=J.Obj(JsonNode.Parse(e.WebMessageAsJson));
            id=J.Str(msg["id"])??"";
            var mode=J.Str(msg["method"])??"";
            var args=J.Obj(msg["args"]);
            Reply(id,await Dispatch(mode,args));
        }
        catch (Exception ex)
        {
            Reply(id,null,ex is HttpRequestException ? "无法连接 ComfyUI，请检查引擎状态。" : ex.Message);
        }
    }

    private async Task<object?> Dispatch(string mode,JsonObject args)
    {
        var library=desk.Library;
        var id=J.Str(args["id"])??"";
        switch(mode)
        {
            case "list":
                return new {workflows=library.List(),favorites=library.Favorites(),sources=library.Sources(),server=library.Server,outputDirectory=library.OutputDirectory};
            case "refresh":
                await Task.Run(desk.Refresh);
                return new {workflows=library.List(),favorites=library.Favorites(),sources=library.Sources(),server=library.Server,outputDirectory=library.OutputDirectory};
            case "discoverLocal":
                return await desk.Discover(J.Flag(args["refresh"]));
            case "health":
                return new {engine=await desk.Comfy.Check(library.Server),mcp=new {ready=mcp.Ready,url=mcp.Url,error=mcp.Error}};
            case "details":
                return await desk.Details(id);
            case "favorite":
                library.ToggleFavorite(id);
                return library.Favorites();
            case "renameWorkflow":
                return library.Rename(id,J.Str(args["name"])??"");
            case "preset":
                library.SavePreset(id,J.Str(args["name"])??"",J.Obj(args["values"]));
                return library.Presets(id);
            case "run":
                return await desk.Run(id,J.Obj(args["values"]),outputDirectory:J.Str(args["outputDirectory"]));
            case "jobs":
                return desk.DashboardJobs;
            case "job":
                return await desk.Status(id);
            case "pickOutputDirectory":
                var picked=PickDirectory("选择生成结果的保存目录",J.Str(args["path"])??library.OutputDirectory);
                return picked==null?null:OutputArchive.Folder(picked);
            case "setOutputDirectory":
                return await Task.Run(()=>desk.SetOutputDirectory(J.Str(args["path"])));
            case "openOutputDirectory":
                var output=id==""?library.OutputDirectory:(await desk.Status(id)).Output?.Directory;
                if(output==null||!Directory.Exists(output))throw new InvalidOperationException("保存目录暂不可用。");
                Open(output);
                return true;
            case "retryOutput":
                return await desk.RetryOutput(id);
            case "cancel":
                await desk.CancelPending(id);
                return true;
            case "stop":
                await desk.StopRunning(id);
                return true;
            case "openResult":
                var job=await desk.Status(id);
                var url=J.Str(args["url"]);
                var result=job.Files.FirstOrDefault(x=>x.Url==url) ?? throw new InvalidOperationException("结果链接已失效。");
                Open(result.Url);
                return true;
            case "reveal":
                var path=library.Get(id).Path;
                var start=new ProcessStartInfo("explorer.exe") { UseShellExecute=true };
                start.ArgumentList.Add("/select,"+path);
                Process.Start(start);
                return true;
            case "canvas":
                await OpenCanvas(id);
                return true;
            case "backend":
                await desk.StartBackend();
                return true;
            case "saveServer":
                library.SetServer(J.Str(args["url"])??"");
                return library.Server;
            case "removeSource":
                await Task.Run(()=>library.RemoveSource(J.Str(args["path"])??""));
                return true;
            case "addSource":
                return await AddFolder();
            case "import":
                return await ImportFiles();
            case "upload":
                return await ChooseMedia();
            case "mediaList":
                return await Task.Run(()=>desk.Media.List(MediaLibrary.Role(J.Str(args["role"])),J.Str(args["query"]),
                    J.Str(args["kind"]),J.Str(args["source"]),J.Flag(args["stars"]),Number(args,"page",1),
                    Number(args,"size",24),J.Str(args["sort"]),J.Flag(args["refresh"])));
            case "mediaAddFolder":
                return await AddMediaFolder(MediaLibrary.Role(J.Str(args["role"])));
            case "mediaRemoveFolder":
                await Task.Run(()=>desk.Media.RemoveFolder(id));
                return true;
            case "mediaImport":
                return await ImportMedia();
            case "mediaEdit":
                var tags=(J.Str(args["tags"])??"").Split([',','，','、'],StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                return await Task.Run(()=>desk.Media.Edit(id,J.Str(args["title"])??"",tags,J.Str(args["note"])??""));
            case "mediaFavorite":
                return await Task.Run(()=>desk.Media.Favorite(id));
            case "mediaSaveAsset":
                return await desk.Media.SaveAsset(id);
            case "mediaKeepJob":
                return await desk.KeepResult(id,Number(args,"index",-1));
            case "mediaUse":
                return new {filename=await desk.UseMedia(id)};
            case "mediaOpen":
                Open((await Task.Run(()=>desk.Media.Get(id))).Path);
                return true;
            case "mediaReveal":
                var selection=new ProcessStartInfo("explorer.exe") {UseShellExecute=true};
                selection.ArgumentList.Add("/select,"+(await Task.Run(()=>desk.Media.Get(id))).Path);
                Process.Start(selection);
                return true;
            case "mediaExport":
                return await ExportMedia(id);
            case "modelList":
                return await Task.Run(()=>desk.Models.List(J.Flag(args["refresh"])));
            case "modelAddFolder":
                var modelFolder=PickDirectory("选择存放模型文件的目录",null);
                if(modelFolder==null)return false;
                await Task.Run(()=>desk.Models.AddFolder(modelFolder));
                return true;
            case "modelRemoveFolder":
                await Task.Run(()=>desk.Models.RemoveFolder(id));
                return true;
            case "modelReveal":
                var model=await Task.Run(()=>desk.Models.Get(id));
                if(!File.Exists(model.Path))throw new FileNotFoundException("模型文件已移走，请刷新列表。");
                var modelLocation=new ProcessStartInfo("explorer.exe"){UseShellExecute=true};
                modelLocation.ArgumentList.Add("/select,"+model.Path);
                Process.Start(modelLocation);
                return true;
            case "modelRecycle":
                return desk.Models.Recycle(id,J.Str(args["revision"])??"",Handle);
            case "mcpConfig":
                var conf=new {mcpServers=new Dictionary<string,object> {
                    ["comfy-workflow-desk"]=new {type="http",url=mcp.Url,
                        headers=new Dictionary<string,string>{["Authorization"]="Bearer "+library.Token}}
                }};
                Clipboard.SetText(JsonSerializer.Serialize(conf,J.Options));
                return true;
            default: throw new ArgumentException("未知的工作台操作。");
        }
    }

    private static int Number(JsonObject args,string key,int fallback) =>
        args[key] is JsonValue value && value.TryGetValue<int>(out var number)?number:fallback;

    private string? PickDirectory(string description,string? current)
    {
        if(activeDialogs>0)return null;
        activeDialogs++;
        try
        {
            using var dialog=new FolderBrowserDialog {
                Description=description,UseDescriptionForTitle=true,ShowNewFolderButton=true,
                SelectedPath=current!=null&&Directory.Exists(current)?current:""
            };
            return dialog.ShowDialog(this)==DialogResult.OK?dialog.SelectedPath:null;
        }
        finally {activeDialogs--;}
    }

    private async Task<object?> AddMediaFolder(string role)
    {
        if(activeDialogs>0) return null;
        activeDialogs++;
        try
        {
            using var dialog=new FolderBrowserDialog {
                Description=role=="output"?"选择生成产物目录":"选择素材目录",UseDescriptionForTitle=true
            };
            if(dialog.ShowDialog(this)!=DialogResult.OK) return null;
            var path=dialog.SelectedPath;
            await Task.Run(()=>desk.Media.AddFolder(path,role));
            return true;
        }
        finally { activeDialogs--; }
    }

    private async Task<object?> ImportMedia()
    {
        if(activeDialogs>0) return null;
        activeDialogs++;
        try
        {
            using var dialog=new OpenFileDialog {
                Title="导入素材库",Multiselect=true,CheckFileExists=true,
                Filter="媒体文件|"+string.Join(";",Comfy.MediaExtensions.Select(x=>"*"+x))+"|所有文件|*.*"
            };
            if(dialog.ShowDialog(this)!=DialogResult.OK) return null;
            var added=new List<MediaItem>();
            var errors=new List<string>();
            foreach(var path in dialog.FileNames)
            {
                try
                {
                    await using var file=File.OpenRead(path);
                    var revision=J.Id($"{Path.GetFullPath(path).ToUpperInvariant()}:{file.Length}:{File.GetLastWriteTimeUtc(path).Ticks}");
                    added.Add(await desk.Media.Import(Path.GetFileName(path),file,revision));
                }
                catch(Exception ex) { errors.Add($"{Path.GetFileName(path)}：{ex.Message}"); }
            }
            return new {added,errors};
        }
        finally { activeDialogs--; }
    }

    private async Task<bool> ExportMedia(string id)
    {
        if(activeDialogs>0) return false;
        activeDialogs++;
        try
        {
            var item=await Task.Run(()=>desk.Media.Get(id));
            using var dialog=new SaveFileDialog {
                Title="另存媒体文件",FileName=item.Name,DefaultExt=Path.GetExtension(item.Name).TrimStart('.'),
                Filter="原始格式|*"+Path.GetExtension(item.Name),OverwritePrompt=true
            };
            if(dialog.ShowDialog(this)!=DialogResult.OK) return false;
            var target=Path.GetFullPath(dialog.FileName);
            if(target.Equals(item.Path,StringComparison.OrdinalIgnoreCase)) return true;
            await Task.Run(()=>File.Copy(item.Path,target,true));
            return true;
        }
        finally { activeDialogs--; }
    }

    private async Task<object?> AddFolder()
    {
        if (activeDialogs>0) return null;
        activeDialogs++;
        try
        {
            using var dialog=new FolderBrowserDialog { Description="选择存放 ComfyUI 工作流的目录",UseDescriptionForTitle=true };
            if (dialog.ShowDialog(this)!=DialogResult.OK) return null;
            var path=dialog.SelectedPath;
            await Task.Run(()=>desk.Library.AddSource(path));
            return true;
        }
        finally { activeDialogs--; }
    }

    private async Task<object?> ImportFiles()
    {
        if (activeDialogs>0) return null;
        activeDialogs++;
        try
        {
            using var d=new OpenFileDialog { Title="导入 ComfyUI 工作流",Filter="工作流 JSON|*.json",Multiselect=true,CheckFileExists=true };
            if (d.ShowDialog(this)!=DialogResult.OK) return null;
            var files=d.FileNames;
            return await Task.Run(() =>
            {
                var added=new List<Workflow>();
                var errors=new List<string>();
                foreach(var file in files)
                    try { added.Add(desk.Library.Import(file)); }
                    catch(Exception ex) { errors.Add($"{Path.GetFileName(file)}：{ex.Message}"); }
                return new {added,errors};
            });
        }
        finally { activeDialogs--; }
    }

    private async Task<object?> ChooseMedia()
    {
        if(activeDialogs>0) return null;
        activeDialogs++;
        try
        {
            using var dialog=new OpenFileDialog {
                Title="选择 ComfyUI 输入素材",CheckFileExists=true,
                Filter="媒体素材|"+string.Join(";",Comfy.MediaExtensions.Select(x=>"*"+x))
            };
            if (dialog.ShowDialog(this)!=DialogResult.OK) return null;
            await using var data=File.OpenRead(dialog.FileName);
            var name=await desk.Comfy.Upload(desk.Library.Server,data,Path.GetFileName(dialog.FileName),default);
            return new {filename=name};
        }
        finally { activeDialogs--; }
    }

    private static void Open(string url) =>
        Process.Start(new ProcessStartInfo(url){ UseShellExecute=true });

    private Task<T> OnUi<T>(Func<Task<T>> call)
    {
        if (!InvokeRequired) return call();
        var completion=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            BeginInvoke((Action)(async ()=>
            {
                try { completion.TrySetResult(await call()); }
                catch(Exception ex) { completion.TrySetException(ex); }
            }));
        }
        catch(Exception ex) { completion.TrySetException(ex); }
        return completion.Task;
    }

    private static string AppJs => "(window.app ?? window.comfyAPI?.app?.app)";

    private async Task<JsonObject> Compile(string server,JsonObject graph)
    {
        await buildLock.WaitAsync();
        try
        {
            if (environment==null) throw new InvalidOperationException("工作台画布引擎尚未准备好。");
            await compiler.EnsureCoreWebView2Async(environment);
            var core=compiler.CoreWebView2;
            if (compilerServer!=server)
            {
                compilerServer=null;
                await Navigate(core,server);
                await AwaitApp(core);
                compilerServer=server;
            }
            var token=Guid.NewGuid().ToString("N");
            var done=new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Data(object? s,CoreWebView2WebMessageReceivedEventArgs e)
            {
                if (!SameSite(e.Source,server)) return;
                try
                {
                    var msg=J.Obj(JsonNode.Parse(e.WebMessageAsJson));
                    if(J.Str(msg["workbenchCompile"])!=token) return;
                    if (J.Str(msg["error"]) is { } bad) done.TrySetException(new InvalidOperationException(bad));
                    else if (msg["output"] is JsonObject result) done.TrySetResult(result);
                    else done.TrySetException(new InvalidOperationException("画布未返回可执行 JSON。"));
                }
                catch(JsonException ex) { done.TrySetException(ex); }
            }
            core.WebMessageReceived+=Data;
            try
            {
                var json=JsonSerializer.Serialize(graph);
                var literal=JsonSerializer.Serialize(token);
                await core.ExecuteScriptAsync(
                    $"(()=>{{(async()=>{{try{{const app={AppJs};const graph={json};let result;"+
                    $"for(let attempt=0;attempt<3;attempt++){{await app.loadGraphData(graph,true,false,null,{{skipAssetScans:true,deferWarnings:true}});"+
                    $"await new Promise(r=>setTimeout(r,attempt===0?180:350));result=await app.graphToPrompt();"+
                    $"if(Object.keys(result.output??{{}}).length)break;await new Promise(r=>setTimeout(r,900));}}"+
                    $"chrome.webview.postMessage({{workbenchCompile:{literal},output:result.output}});"+
                    $"}}catch(e){{chrome.webview.postMessage({{workbenchCompile:{literal},error:String(e.message||e)}});}}}})();}})()");
                return await done.Task.WaitAsync(TimeSpan.FromSeconds(27));
            }
            catch(TimeoutException)
            {
                compilerServer=null;
                throw new InvalidOperationException("转换工作流超时，请用原生画布检查是否缺少节点或模型。");
            }
            finally { core.WebMessageReceived-=Data; }
        }
        finally { buildLock.Release(); }
    }

    private async Task OpenCanvas(string id)
    {
        if(environment==null) throw new InvalidOperationException("画布引擎还未就绪。");
        var graph=Library.ReadJson(desk.Library.Get(id).Path);
        var server=desk.Library.Server;
        var form=new Form { Text=desk.Library.Get(id).Name+" · ComfyUI 原生画布",Width=1260,Height=830,StartPosition=FormStartPosition.CenterParent };
        var view=new WebView2 { Dock=DockStyle.Fill };
        form.Controls.Add(view);
        form.Show(this);
        try
        {
            await view.EnsureCoreWebView2Async(environment);
            await Navigate(view.CoreWebView2,server);
            await AwaitApp(view.CoreWebView2);
            var api=Library.ExtractApi(graph);
            var js=api!=null
                ? $"()=>{AppJs}.loadApiJson({JsonSerializer.Serialize(api)})"
                : $"()=>{AppJs}.loadGraphData({JsonSerializer.Serialize(graph)},true,true)";
            await view.CoreWebView2.ExecuteScriptAsync($"({js})()");
        }
        catch { form.Close(); throw; }
    }

    private static bool SameSite(string url,string server) =>
        Uri.TryCreate(url,UriKind.Absolute,out var link) &&
        link.GetLeftPart(UriPartial.Authority).Equals(Comfy.LocalAddress(server).GetLeftPart(UriPartial.Authority),StringComparison.OrdinalIgnoreCase);

    private static async Task Navigate(CoreWebView2 view,string server)
    {
        var finish=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Ready(object? s,CoreWebView2NavigationCompletedEventArgs e) { finish.TrySetResult(e.IsSuccess); }
        view.NavigationCompleted+=Ready;
        try
        {
            view.Navigate(Comfy.LocalAddress(server).AbsoluteUri);
            if(!await finish.Task.WaitAsync(TimeSpan.FromSeconds(20)) || !SameSite(view.Source,server))
                throw new InvalidOperationException("无法加载本机 ComfyUI 画布。");
        }
        catch(TimeoutException) { throw new InvalidOperationException("等待 ComfyUI 页面超时。"); }
        finally { view.NavigationCompleted-=Ready; }
    }

    private static async Task AwaitApp(CoreWebView2 core)
    {
        for(var i=0;i<48;i++)
        {
            if(await core.ExecuteScriptAsync("(()=>{const s=document.querySelector('#splash-loader');return Boolean(window.app?.canvas && window.app?.graphToPrompt && (!s || s.hidden || getComputedStyle(s).display==='none'));})()")=="true") return;
            await Task.Delay(300);
        }
        throw new InvalidOperationException("当前 ComfyUI 前端的画布接口尚未就绪。");
    }
}
