using System.Text.Json;
using System.Text.Json.Nodes;

namespace WorkflowDesk;

internal record ModelSource(string Id,string Path,string Label,bool Added);
internal record LocalModel(string Id,string Revision,string Name,string Path,string Relative,string Kind,string SourceId,
    string Source,long Bytes,DateTime Modified);
internal record ModelInventory(ModelSource[] Sources,LocalModel[] Models);

internal sealed class ModelLibrary(Library library)
{
    private static readonly HashSet<string> extensions=new(StringComparer.OrdinalIgnoreCase)
    {
        ".safetensors",".ckpt",".gguf",".pt",".pt2",".pth",".pkl",".sft",".bin",".onnx",".engine",".tflite",".npz"
    };
    private static readonly Dictionary<string,string> kinds=new(StringComparer.OrdinalIgnoreCase)
    {
        ["checkpoints"]="基础模型",["diffusion_models"]="扩散模型",["unet"]="扩散模型",["diffusers"]="扩散模型",
        ["loras"]="LoRA",["vae"]="VAE",["vae_approx"]="VAE",["text_encoders"]="文本编码器",["clip"]="文本编码器",
        ["clip_vision"]="视觉编码器",["audio_encoders"]="音频编码器",["embeddings"]="嵌入模型",
        ["controlnet"]="控制模型",["t2i_adapter"]="控制模型",["upscale_models"]="超分模型",
        ["latent_upscale_models"]="超分模型",["frame_interpolation"]="插帧模型",["detection"]="检测模型",
        ["background_removal"]="去背景模型",["geometry_estimation"]="几何模型",["optical_flow"]="光流模型"
    };
    private static readonly EnumerationOptions scan=new()
    {
        RecurseSubdirectories=true,IgnoreInaccessible=true,MaxRecursionDepth=12,
        AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden
    };
    private readonly object gate=new();
    private ModelInventory? last;
    private Source[] discovered=[];

    public void UseDiscoveredSources(Source[] sources)
    {
        lock(gate)
        {
            discovered=sources;
            last=null;
        }
    }

    public ModelInventory List(bool refresh=false)
    {
        lock(gate)
        {
            if(!refresh&&last!=null)return last;
            var sources=Sources();
            var found=new Dictionary<string,LocalModel>();
            foreach(var source in sources)
            {
                try
                {
                    foreach(var path in Directory.EnumerateFiles(source.Path,"*",scan))
                    {
                        if(!extensions.Contains(Path.GetExtension(path)))continue;
                        try
                        {
                            var file=new FileInfo(path);
                            var relative=Path.GetRelativePath(source.Path,file.FullName);
                            if(relative.Split(Path.DirectorySeparatorChar).Any(part=>part.StartsWith('.')))continue;
                            var id=J.Id(file.FullName.ToUpperInvariant());
                            found.TryAdd(id,new(id,Revision(file),file.Name,file.FullName,relative,Kind(source.Path,relative),
                                source.Id,source.Label,file.Length,file.LastWriteTimeUtc));
                        }
                        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
                    }
                }
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { }
            }
            return last=new(sources,[..found.Values.OrderBy(x=>x.Name,StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(x=>x.Path,StringComparer.OrdinalIgnoreCase)]);
        }
    }

    public void AddFolder(string path)
    {
        var real=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if(!Directory.Exists(real))throw new ArgumentException("模型目录不存在。");
        CheckLinkChain(real);
        lock(gate)
        {
            if(last?.Sources.Any(x=>x.Path.Equals(real,StringComparison.OrdinalIgnoreCase))==true)return;
            library.AddModelFolder(real);
            last=null;
        }
    }

    public void RemoveFolder(string id)
    {
        lock(gate)
        {
            var source=Sources().SingleOrDefault(s=>s.Id==id&&s.Added);
            if(source==null)return;
            library.RemoveModelFolder(source.Path);
            last=null;
        }
    }

    public LocalModel Get(string id)
    {
        lock(gate)return (last??List()).Models.FirstOrDefault(x=>x.Id==id)
            ??throw new InvalidOperationException("模型已移走或目录已取消索引，请刷新列表。");
    }

    public LocalModel Recycle(string id,string expected,nint owner)
    {
        lock(gate)
        {
            var model=Get(id);
            var source=Sources().FirstOrDefault(s=>s.Id==model.SourceId);
            if(source==null||!Under(source.Path,model.Path))throw new InvalidOperationException("模型目录已变更，请刷新列表。");
            var file=new FileInfo(model.Path);
            if(!file.Exists||model.Revision!=expected||Revision(file)!=expected)
                throw new InvalidOperationException("模型文件已变更，请刷新后重新确认。");
            CheckLinkChain(file.FullName);
            ModelRecycle.Send(file.FullName,owner);
            if(File.Exists(file.FullName))throw new IOException("模型未移入回收站。");
            var snapshot=last!;
            last=snapshot with {Models=[..snapshot.Models.Where(x=>x.Id!=id)]};
            return model;
        }
    }

    private ModelSource[] Sources()
    {
        var result=new Dictionary<string,ModelSource>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path,string label,bool added=false)
        {
            if(string.IsNullOrWhiteSpace(path)||!Path.IsPathFullyQualified(path)||!Directory.Exists(path))return;
            try
            {
                var real=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
                CheckLinkChain(real);
                result.TryAdd(real,new(J.Id(real.ToUpperInvariant()),real,label,added));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        foreach(var disk in new[]{"C","E"})
        {
            Add($@"{disk}:\Comfy-Desktop\ComfyUI-Shared\models",$"{disk} 盘共享模型");
            Add($@"{disk}:\Comfy-Desktop\ComfyUI-Installs\ComfyUI\ComfyUI\models",$"{disk} 盘 ComfyUI");
            Add($@"{disk}:\Comfy-Desktop\ComfyUI-Installs\ai novel\ComfyUI\models",$"{disk} 盘 AI Novel");
        }
        var desktop=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Comfy Desktop");
        var config=J.Obj(ReadConfig(Path.Combine(desktop,"settings.json")));
        var shared=J.Str(config["modelsDirs"]);
        Add(shared,"Comfy Desktop 共享模型");
        foreach(var item in J.Arr(config["modelsDirs"]))Add(J.Str(item),"Comfy Desktop 共享模型");
        foreach(var item in J.Arr(ReadConfig(Path.Combine(desktop,"installations.json"))))
        {
            if(J.Str(J.Obj(item)["installPath"]) is not { } install)continue;
            var name=new DirectoryInfo(install).Name;
            Add(Path.Combine(install,"ComfyUI","models"),name);
            Add(Path.Combine(install,"models"),name);
        }
        foreach(var source in discovered.OrderBy(x=>x.Path.Length))
            if(!result.Values.Any(s=>Under(s.Path,source.Path)))Add(source.Path,source.Label);
        foreach(var path in library.ModelFolders())Add(path,new DirectoryInfo(path).Name,true);
        return [..result.Values];
    }

    private static JsonNode? ReadConfig(string path)
    {
        try {return File.Exists(path)?JsonNode.Parse(File.ReadAllText(path)):null;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) {return null;}
    }

    private static string Kind(string source,string relative)
    {
        var first=relative.Split(Path.DirectorySeparatorChar,2)[0];
        return kinds.GetValueOrDefault(first)??kinds.GetValueOrDefault(new DirectoryInfo(source).Name)??"其他模型";
    }

    private static string Revision(FileInfo file)=>J.Id($"{file.Length}:{file.LastWriteTimeUtc.Ticks}:{file.CreationTimeUtc.Ticks}");
    private static bool Under(string root,string file)=>file.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar)+
        Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    private static void CheckLinkChain(string path)
    {
        for(string? folder=path;folder!=null;folder=Path.GetDirectoryName(folder))
            if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)
                throw new IOException("模型目录或文件是链接，请选择实际文件所在的目录。");
    }
}
