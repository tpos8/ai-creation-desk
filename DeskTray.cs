namespace WorkflowDesk;

internal sealed class DeskTray : IDisposable
{
    private sealed record Notice(string JobId,string Title,string Text,ToolTipIcon Icon,bool Started=false);
    private readonly NotifyIcon icon;
    private readonly ContextMenuStrip menu=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=1000};
    private readonly Func<JobState[]> readJobs;
    private readonly Action<string?> openJobs;
    private readonly List<Notice> pending=[];
    private Dictionary<string,JobState> previous=[];
    private DateTimeOffset? hiddenSince;
    private DateTimeOffset shownAt;
    private Notice? displayed;
    private string? lastNotifiedJob;
    private bool disposed;

    public DeskTray(Icon appIcon,Func<JobState[]> readJobs,Action restore,Action<string?> openJobs,Action exit)
    {
        this.readJobs=readJobs;
        this.openJobs=openJobs;
        menu.Items.Add("打开 "+Program.DisplayName,null,(_,_)=>restore());
        menu.Items.Add("运行记录",null,(_,_)=>openJobs(null));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出 "+Program.DisplayName,null,(_,_)=>exit());
        icon=new NotifyIcon {Icon=appIcon,Text=Program.WindowTitle,ContextMenuStrip=menu,Visible=true};
        icon.MouseDoubleClick+=(_,e)=>{if(e.Button==MouseButtons.Left)restore();};
        icon.BalloonTipClicked+=(_,_)=>OnNotificationClick(restore);
        icon.BalloonTipClosed+=(_,_)=>displayed=null;
        timer.Tick+=(_,_)=>CheckJobs();
    }

    public void Enter()
    {
        if(hiddenSince.HasValue)return;
        previous=readJobs().ToDictionary(x=>x.Id);
        hiddenSince=DateTimeOffset.Now;
        timer.Start();
    }

    public void Restore()
    {
        hiddenSince=null;
        timer.Stop();
        pending.Clear();
        previous.Clear();
    }

    private void OnNotificationClick(Action restore)
    {
        if(lastNotifiedJob is { } job)openJobs(job);
        else restore();
    }

    private void CheckJobs()
    {
        if(hiddenSince is not { } since)return;
        var next=readJobs().ToDictionary(x=>x.Id);
        foreach(var job in next.Values.Reverse())
        {
            var prior=previous.GetValueOrDefault(job.Id);
            if(prior?.State!=job.State)
            {
                var observed=prior?.State is "queued" or "running";
                var fresh=job.Finished>=since||job.Created>=since||observed;
                if(fresh)
                {
                    var notice=job.State switch
                    {
                        "running"=>new Notice(job.Id,"工作流开始运行",job.Name,ToolTipIcon.Info,Started:true),
                        "success"=>new Notice(job.Id,"工作流已完成",job.Name,ToolTipIcon.Info),
                        "error"=>new Notice(job.Id,"工作流执行失败",Detail(job.Name,job.Error),ToolTipIcon.Error),
                        "cancelled"=>new Notice(job.Id,"工作流已取消",job.Name,ToolTipIcon.Info),
                        _=>null
                    };
                    if(notice!=null)Enqueue(notice);
                }
            }
            if(job.Output?.State=="error"&&prior?.Output?.State!="error"&&
                (job.Created>=since||job.Finished>=since||prior?.Output?.State is "saving" or "configured"))
                Enqueue(new(job.Id,"生成文件另存失败",Detail(job.Name,job.Output.Error),ToolTipIcon.Warning));
        }
        previous=next;
        if(pending.Count==0)return;
        var now=DateTimeOffset.Now;
        if(displayed!=null&&now-shownAt<TimeSpan.FromSeconds(8))return;
        var current=pending[0];
        pending.RemoveAt(0);
        displayed=current;
        shownAt=now;
        lastNotifiedJob=current.JobId;
        icon.ShowBalloonTip(6000,current.Title,current.Text,current.Icon);
    }

    private void Enqueue(Notice notice)
    {
        pending.RemoveAll(x=>x.JobId==notice.JobId&&x.Started);
        if(notice.Icon is ToolTipIcon.Error or ToolTipIcon.Warning)pending.Insert(0,notice);
        else pending.Add(notice);
    }

    private static string Detail(string name,string? details) => string.IsNullOrWhiteSpace(details)?name:name+"\n"+details;

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        timer.Dispose();
        icon.Visible=false;
        icon.Dispose();
        menu.Dispose();
    }
}
