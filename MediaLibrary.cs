using System.Text.Json;

namespace WorkflowDesk;

internal record MediaSource(string Id,string Label,string Path,string Role,bool Managed=false);
internal record MediaNote(string Title,string[] Tags,string Note,bool Favorite,string? Origin=null);
internal record MediaItem(string Id,string Role,string Kind,string Name,string SourceId,string Source,string Path,string Relative,
    string Mime,long Bytes,DateTime Updated,MediaNote Details);
internal record MediaPage(MediaItem[] Items,MediaSource[] Sources,int Total,int Page,int PageSize,int All);

internal sealed class MediaLibrary
{
    private sealed class Settings
    {
        public List<MediaSource> Sources {get;set;}=[];
        public HashSet<string> IgnoredDiscoverySources {get;set;}=[];
        public Dictionary<string,MediaNote> Notes {get;set;}=[];
    }
    private static readonly EnumerationOptions scanOptions=new()
    {
        RecurseSubdirectories=true,IgnoreInaccessible=true,MaxRecursionDepth=12,
        AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System
    };
    private static readonly MediaNote empty=new("",[],"",false);
    private readonly object gate=new(), scanner=new();
    private readonly SemaphoreSlim imports=new(1,1);
    private readonly string settings, managed;
    private readonly Settings prefs;
    private Dictionary<string,MediaItem> catalog=[];
    private DateTime scanned=DateTime.MinValue;

    public MediaLibrary(string home)
    {
        settings=Path.Combine(home,"media.json");
        managed=Path.Combine(home,"Assets");
        Directory.CreateDirectory(managed);
        prefs=File.Exists(settings)?JsonSerializer.Deserialize<Settings>(File.ReadAllText(settings),J.Options)??new():new();
        if (!File.Exists(settings))
        {
            prefs.Sources.Add(MakeSource("工作台素材",managed,"asset",true));
            foreach(var disk in new[]{"C","E"})
            {
                var root=$@"{disk}:\Comfy-Desktop\ComfyUI-Installs";
                foreach(var name in new[]{"ComfyUI","ai novel"})
                foreach(var (folder,role) in new[]{("input","asset"),("output","output")})
                {
                    var path=Path.Combine(root,name,"ComfyUI",folder);
                    if(Directory.Exists(path))prefs.Sources.Add(MakeSource($"{name} · {disk} 盘",path,role));
                }
            }
            var documents=new[]{
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Documents"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            };
            foreach(var directory in documents.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var project=Path.Combine(directory,"Codex","2026-12-05","wo","outputs");
                if(Directory.Exists(project))prefs.Sources.Add(MakeSource("本次工作区成品",project,"output"));
            }
            Write();
        }
    }

    public static string Role(string? role)=>role is "output" or "asset"?role:throw new ArgumentException("请选择生成产物或素材库。");

    private static MediaSource MakeSource(string title,string path,string role,bool managed=false) =>
        new(J.Id(role+Path.GetFullPath(path).ToUpperInvariant()),title,path,role,managed);

    private MediaSource[] Sources() { lock(gate)return [..prefs.Sources]; }
    public void Invalidate()
    {
        lock(scanner)
        lock(gate)
            scanned=DateTime.MinValue;
    }
    private static string AssetId(string role,string path)=>J.Id(role+Path.GetFullPath(path).ToUpperInvariant());

    public void AddFolder(string path,string role)
    {
        var real=Path.GetFullPath(path);
        if(!Directory.Exists(real))throw new ArgumentException("找不到这个目录。");
        var source=MakeSource(new DirectoryInfo(real).Name,real,Role(role));
        lock(scanner)
        lock(gate)
        {
            if(prefs.Sources.Any(s=>s.Id==source.Id))return;
            prefs.IgnoredDiscoverySources.Remove(source.Id);
            prefs.Sources.Add(source);
            Write();
            scanned=DateTime.MinValue;
        }
    }

    public void RemoveFolder(string sourceId)
    {
        lock(scanner)
        lock(gate)
        {
            if(prefs.Sources.RemoveAll(x=>x.Id==sourceId&&!x.Managed)==0)return;
            prefs.IgnoredDiscoverySources.Add(sourceId);
            Write();
            foreach(var id in catalog.Values.Where(x=>x.SourceId==sourceId).Select(x=>x.Id).ToArray())
                catalog.Remove(id);
            scanned=DateTime.MinValue;
        }
    }

    public void AddDiscoveredSources(IEnumerable<Source> inputs,IEnumerable<Source> outputs)
    {
        lock(scanner)
        lock(gate)
        {
            var known=prefs.Sources.Select(x=>x.Id).Concat(prefs.IgnoredDiscoverySources).ToHashSet();
            var entries=inputs.Select(x=>MakeSource(x.Label,x.Path,"asset"))
                .Concat(outputs.Select(x=>MakeSource(x.Label,x.Path,"output"))).Where(x=>known.Add(x.Id)).ToArray();
            if(entries.Length==0)return;
            prefs.Sources.AddRange(entries);
            Write();
            scanned=DateTime.MinValue;
        }
    }

    private void Scan(bool force=false)
    {
        lock(scanner)
        {
            lock(gate) if(!force&&DateTime.UtcNow-scanned<TimeSpan.FromSeconds(15))return;
            var rows=new Dictionary<string,MediaItem>();
            foreach(var source in Sources())
            {
                if(!Directory.Exists(source.Path))continue;
                try
                {
                    foreach(var path in Directory.EnumerateFiles(source.Path,"*",scanOptions))
                    {
                        var type=Mime(path);
                        if(type is null)continue;
                        try
                        {
                            var file=new FileInfo(path);
                            if(file.Length==0)continue;
                            var id=AssetId(source.Role,file.FullName);
                            rows.TryAdd(id,new(id,source.Role,type.Split('/')[0],file.Name,source.Id,source.Label,file.FullName,
                                Path.GetRelativePath(source.Path,file.FullName),type,file.Length,file.LastWriteTimeUtc,empty));
                        }
                        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
            }
            lock(gate){catalog=rows;scanned=DateTime.UtcNow;}
        }
    }

    public MediaPage List(string role,string? query,string? kind,string? source,bool stars,int page,int size,string? sort=null,bool refresh=false)
    {
        role=Role(role);
        size=Math.Clamp(size,1,75);
        Scan(refresh);
        MediaItem[] all, matches;
        var terms=(query??"").Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Take(12).ToArray();
        lock(gate) all=[..catalog.Values.Where(x=>x.Role==role).Select(AddNote)];
        var filtered=all.Where(x=>
        {
            if((stars&&!x.Details.Favorite) || (!string.IsNullOrEmpty(kind)&&x.Kind!=kind) ||
                (!string.IsNullOrEmpty(source)&&x.SourceId!=source)) return false;
            if(terms.Length==0)return true;
            var searchable=$"{x.Name} {x.Relative} {x.Source} {x.Details.Title} {x.Details.Note} {string.Join(' ',x.Details.Tags)}";
            return terms.All(term=>searchable.Contains(term,StringComparison.OrdinalIgnoreCase));
        });
        matches=sort switch
        {
            "name"=>[..filtered.OrderBy(x=>x.Details.Title==""?x.Name:x.Details.Title,StringComparer.CurrentCultureIgnoreCase).ThenByDescending(x=>x.Updated)],
            "size"=>[..filtered.OrderByDescending(x=>x.Bytes).ThenByDescending(x=>x.Updated)],
            _=>[..filtered.OrderByDescending(x=>x.Updated).ThenBy(x=>x.Name)]
        };
        page=Math.Clamp(page,1,Math.Max(1,(matches.Length+size-1)/size));
        return new([..matches.Skip((page-1)*size).Take(size)],[..Sources().Where(x=>x.Role==role)],matches.Length,page,size,all.Length);
    }

    private MediaItem AddNote(MediaItem row)=>row with {Details=prefs.Notes.GetValueOrDefault(row.Id,empty)};

    public MediaItem Get(string id)
    {
        MediaItem? existing;
        lock(gate)catalog.TryGetValue(id,out existing);
        if(existing is null) Scan();
        lock(gate) return catalog.TryGetValue(id,out var row)&&File.Exists(row.Path)
            ? AddNote(row):throw new InvalidOperationException("文件已移走，或所在目录已离线。请刷新列表。");
    }

    public MediaItem Edit(string id,string title,IEnumerable<string> tags,string note)
    {
        var item=Get(id);
        title=title.Trim();note=note.Trim();
        if(title.Length>100||note.Length>1500)throw new ArgumentException("名称最多 100 个字符，备注最多 1500 个字符。");
        var labels=tags.Select(t=>t.Trim()).Where(t=>t.Length>0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(labels.Length>20||labels.Any(t=>t.Length>40))throw new ArgumentException("最多 20 个标签，每个标签最多 40 个字符。");
        lock(gate)
        {
            var detail=prefs.Notes.GetValueOrDefault(id,empty) with {Title=title,Tags=labels,Note=note};
            prefs.Notes[id]=detail;
            Write();
            return item with {Details=detail};
        }
    }

    public MediaItem Favorite(string id)
    {
        var item=Get(id);
        lock(gate)
        {
            var detail=prefs.Notes.GetValueOrDefault(id,empty);
            prefs.Notes[id]=detail with {Favorite=!detail.Favorite};
            Write();
            return AddNote(item);
        }
    }

    public async Task<MediaItem> SaveAsset(string id,CancellationToken ct=default)
    {
        var item=Get(id);
        if(item.Role=="asset")return item;
        await using var content=File.Open(item.Path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var revision=J.Id($"{id}:{item.Bytes}:{item.Updated.Ticks}");
        return await Import(item.Name,content,revision,item.Details,ct);
    }

    public async Task<MediaItem> Import(string name,Stream content,string? origin=null,MediaNote? about=null,CancellationToken ct=default)
    {
        name=Path.GetFileName(name);
        if(Mime(name)==null)throw new ArgumentException("请选择受支持的图片、视频或音频。");
        await imports.WaitAsync(ct);
        try
        {
            if(origin!=null)
            {
                Scan();
                lock(gate)
                {
                    var found=catalog.Values.FirstOrDefault(x=>x.Role=="asset"&&
                        prefs.Notes.GetValueOrDefault(x.Id)?.Origin==origin&&File.Exists(x.Path));
                    if(found!=null)return AddNote(found);
                }
            }
            var target=Path.Combine(managed,name);
            for(var n=2;File.Exists(target);n++)
                target=Path.Combine(managed,$"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
            var partial=Path.Combine(managed,Path.GetRandomFileName()+".partial");
            try
            {
                await using(var file=File.Open(partial,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                {
                    await content.CopyToAsync(file,81920,ct);
                    if(file.Length==0)throw new InvalidOperationException("这个素材文件是空的。");
                }
                File.Move(partial,target,false);
            }
            finally {if(File.Exists(partial))File.Delete(partial);}
            var id=AssetId("asset",target);
            var info=new FileInfo(target);
            var source=Sources().Single(s=>s.Managed);
            var entry=new MediaItem(id,"asset",Mime(target)!.Split('/')[0],info.Name,source.Id,source.Label,
                target,info.Name,Mime(target)!,info.Length,info.LastWriteTimeUtc,empty);
            lock(scanner)
            lock(gate)
            {
                catalog[id]=entry;
                if(origin!=null)
                {
                    prefs.Notes[id]=(about??empty) with {Origin=origin};
                    Write();
                }
                scanned=DateTime.MinValue;
                return AddNote(entry);
            }
        }
        finally {imports.Release();}
    }

    public static string? Mime(string filename)=>Path.GetExtension(filename).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg"=>"image/jpeg", ".png"=>"image/png", ".webp"=>"image/webp", ".gif"=>"image/gif",
        ".bmp"=>"image/bmp", ".tiff"=>"image/tiff", ".mp4"=>"video/mp4", ".mov"=>"video/quicktime", ".mkv"=>"video/x-matroska",
        ".webm"=>"video/webm", ".avi"=>"video/x-msvideo", ".wav"=>"audio/wav", ".flac"=>"audio/flac",
        ".mp3"=>"audio/mpeg", ".ogg" or ".opus"=>"audio/ogg", ".m4a"=>"audio/mp4", ".aac"=>"audio/aac", _=>null
    };

    private void Write()
    {
        var temp=settings+".tmp";
        File.WriteAllText(temp,JsonSerializer.Serialize(prefs,J.Options));
        File.Move(temp,settings,true);
    }
}
