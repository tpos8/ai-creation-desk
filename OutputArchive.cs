using System.Collections.Concurrent;

namespace WorkflowDesk;

internal record OutputStatus(string State,string Directory,int Saved,int Total,string? Error=null);

internal sealed class OutputArchive(Action onSaved) : IDisposable
{
    private readonly ConcurrentDictionary<string,Lazy<Task<OutputStatus>>> jobs=new();
    private readonly SemaphoreSlim writers=new(2,2);
    private readonly CancellationTokenSource shutdown=new();

    public static string Folder(string value)
    {
        var path=Path.GetFullPath(value);
        if(!Path.IsPathFullyQualified(value)||!Directory.Exists(path))
            throw new ArgumentException("请选择一个存在的保存目录。");
        return Path.TrimEndingDirectorySeparator(path);
    }

    public OutputStatus? Track(RunRecord run,JobState job)
    {
        if(run.OutputDirectory is not { } root)return null;
        if(job.State!="success")return new("configured",root,0,0);
        var files=job.Files.Where(x=>x.Type=="output").ToArray();
        if(files.Length==0)return new("empty",root,0,0);
        var directory=Path.Combine(root,SafeName(run.Name,40)+"_"+SafeName(run.Id,52));
        var task=jobs.GetOrAdd(run.Id,_=>new Lazy<Task<OutputStatus>>(
            ()=>Task.Run(()=>Copy(directory,files,shutdown.Token)))).Value;
        return task.IsCompletedSuccessfully?task.Result:new("saving",directory,0,files.Length);
    }

    public void Retry(string id)
    {
        if(jobs.TryGetValue(id,out var task)&&task.IsValueCreated&&task.Value.IsCompletedSuccessfully&&
            task.Value.Result.State=="error")
            ((ICollection<KeyValuePair<string,Lazy<Task<OutputStatus>>>>)jobs).Remove(new(id,task));
    }

    private async Task<OutputStatus> Copy(string directory,ResultFile[] files,CancellationToken ct)
    {
        var written=0;
        var acquired=false;
        try
        {
            await writers.WaitAsync(ct);
            acquired=true;
            Directory.CreateDirectory(directory);
            foreach(var file in files)
            {
                var filename=$"{written+1:D2}_{SafeName(Path.GetFileName(file.Name),140)}";
                var target=Path.Combine(directory,filename);
                if(!File.Exists(target))
                    await CopyFile(file,target,ct);
                written++;
            }
            onSaved();
            return new("saved",directory,written,files.Length);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            return new("error",directory,written,files.Length,ex.Message);
        }
        finally {if(acquired)writers.Release();}
    }

    private static async Task CopyFile(ResultFile file,string target,CancellationToken ct)
    {
        var partial=target+"."+Guid.NewGuid().ToString("N")+".partial";
        try
        {
            using var response=await Comfy.OpenResult(file,null,ct);
            response.EnsureSuccessStatusCode();
            await using var content=await response.Content.ReadAsStreamAsync(ct);
            await using(var copy=new FileStream(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
                await content.CopyToAsync(copy,ct);
            File.Move(partial,target,false);
        }
        finally
        {
            if(File.Exists(partial))File.Delete(partial);
        }
    }

    private static string SafeName(string name,int length)
    {
        var invalid=Path.GetInvalidFileNameChars();
        var clean=new string(name.Select(c=>invalid.Contains(c)?'_':c).ToArray()).Trim(' ','.');
        if(clean.Length>length)
        {
            var extension=Path.GetExtension(clean);
            if(extension.Length>12)extension="";
            clean=clean[..(length-extension.Length)].TrimEnd(' ','.')+extension;
        }
        return clean.Length==0?"output":clean;
    }

    public void Dispose() => shutdown.Cancel();
}
