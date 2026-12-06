using System.Management;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace WorkflowDesk;

internal record DiscoveredFolders(Source[] Workflows,Source[] Inputs,Source[] Outputs,Source[] Models,
    string[] Servers,string[] InstallRoots,bool Limited);
internal record DiscoverySummary(int Installations,int WorkflowFolders,int ModelFolders,int InputFolders,int OutputFolders,
    Health[] Engines,bool Limited);

internal sealed class LocalDiscovery
{
    private const int maxFolders=18000;
    private static readonly System.IO.EnumerationOptions directoryOptions=new()
    {
        IgnoreInaccessible=true,AttributesToSkip=FileAttributes.ReparsePoint|FileAttributes.System|FileAttributes.Hidden
    };
    private static readonly HashSet<string> skip=new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows","Program Files","Program Files (x86)","ProgramData","AppData","Users","node_modules","venv","env",
        "site-packages","python_embeded","python_embedded","custom_nodes","models","input","output","temp","bin","obj",
        "WebView","Thumbnails","Cache","Caches"
    };
    private static readonly HashSet<string> modelYamlFlags=new(StringComparer.OrdinalIgnoreCase)
    {
        "base_path","is_default","all_model_folders"
    };
    private readonly Dictionary<string,Source> workflows=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Source> inputs=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Source> outputs=new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string,Source> models=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> installs=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> modelConfigs=new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> servers=new(StringComparer.OrdinalIgnoreCase) {"http://127.0.0.1:8188"};

    public async Task<DiscoveredFolders> Find(CancellationToken ct)
    {
        var drives=DriveInfo.GetDrives().Where(d=>(d.DriveType is DriveType.Fixed or DriveType.Removable)&&d.IsReady)
            .Select(d=>d.RootDirectory.FullName).ToArray();
        var processes=Collect(part=>{part.ReadProcesses(ct);return false;},TimeSpan.FromSeconds(6),ct);
        var desktop=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"Comfy Desktop");
        ReadDesktop(desktop);
        foreach(var drive in drives)
        {
            var label=drive[..1]+" 盘";
            Add(models,Path.Combine(drive,"Comfy-Desktop","ComfyUI-Shared","models"),label+"共享模型");
            foreach(var install in Directories(Path.Combine(drive,"Comfy-Desktop","ComfyUI-Installs")))
                RegisterInstall(Path.Combine(install,"ComfyUI"),InstanceTitle(install));
        }
        var home=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var documents=SelectedFolders(home,"Documents",Environment.SpecialFolder.MyDocuments);
        var personal=documents.Concat(SelectedFolders(home,"Desktop",Environment.SpecialFolder.DesktopDirectory))
            .Append(Path.Combine(home,"Downloads")).ToArray();
        var preferred=Collect(part=>part.Search(personal,ct),TimeSpan.FromSeconds(15),ct);
        var diskScans=drives.Select(disk=>Collect(part=>part.Search([disk],ct),TimeSpan.FromSeconds(11),ct));
        var results=await Task.WhenAll(new[]{processes,preferred}.Concat(diskScans));
        foreach(var result in results.OfType<DiscoveredFolders>())
        {
            Merge(workflows,result.Workflows);Merge(inputs,result.Inputs);Merge(outputs,result.Outputs);Merge(models,result.Models);
            servers.UnionWith(result.Servers);
            installs.UnionWith(result.InstallRoots);
        }
        foreach(var docs in documents)
            Add(outputs,Path.Combine(docs,"Codex","2026-12-05","wo","outputs"),"本次工作区成品");
        return Snapshot(results.Any(x=>x==null||x.Limited));
    }

    private static async Task<DiscoveredFolders?> Collect(Func<LocalDiscovery,bool> work,TimeSpan timeout,CancellationToken ct)
    {
        var part=new LocalDiscovery();
        try {return await Task.Run(()=>part.Snapshot(work(part)),ct).WaitAsync(timeout,ct);}
        catch(TimeoutException) {return null;}
    }

    private DiscoveredFolders Snapshot(bool limited) =>
        new([..workflows.Values],[..inputs.Values],[..outputs.Values],[..models.Values],[..servers],[..installs],limited);

    private static void Merge(Dictionary<string,Source> catalog,IEnumerable<Source> rows)
    {
        foreach(var row in rows)catalog.TryAdd(row.Path,row);
    }

    private static string[] SelectedFolders(string home,string name,Environment.SpecialFolder special) =>
        [Path.Combine(home,name),Environment.GetFolderPath(special)];

    private void ReadDesktop(string desktop)
    {
        var config=J.Obj(ReadJson(Path.Combine(desktop,"settings.json")));
        Add(models,J.Str(config["modelsDirs"]),"Comfy Desktop 共享模型");
        foreach(var item in J.Arr(config["modelsDirs"]))Add(models,J.Str(item),"Comfy Desktop 共享模型");
        Add(inputs,J.Str(config["inputDir"]),"Comfy Desktop 输入");
        Add(outputs,J.Str(config["outputDir"]),"Comfy Desktop 输出");
        foreach(var item in J.Arr(ReadJson(Path.Combine(desktop,"installations.json"))))
            if(NormalDirectory(J.Str(J.Obj(item)["installPath"])) is { } install)
            {
                var title=InstanceTitle(install);
                RegisterInstall(install,title);
                RegisterInstall(Path.Combine(install,"ComfyUI"),title);
            }
        foreach(var dir in new[]{desktop,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"ComfyUI")})
        {
            ReadModelPaths(Path.Combine(dir,"extra_model_paths.yaml"));
            foreach(var path in Files(Path.Combine(dir,"instance-model-paths"),"*.yaml"))ReadModelPaths(path);
        }
    }

    private bool Search(IEnumerable<string> roots,CancellationToken ct)
    {
        var queue=new Queue<(string Folder,int Depth)>();
        var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var root in roots)
            if(NormalDirectory(root) is { } path&&visited.Add(path))queue.Enqueue((path,0));
        var visitedCount=0;
        var deadline=DateTime.UtcNow.AddSeconds(8);
        while(queue.TryDequeue(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            if(++visitedCount>maxFolders||DateTime.UtcNow>=deadline)return true;
            if(IsInstall(folder.Folder))
            {
                RegisterInstall(folder.Folder,InstanceTitle(folder.Folder));
                continue;
            }
            var name=Path.GetFileName(folder.Folder);
            if(name.Equals("workflows",StringComparison.OrdinalIgnoreCase)&&Library.HasWorkflow(folder.Folder))
            {
                var project=new DirectoryInfo(folder.Folder).Parent!;
                Add(workflows,folder.Folder,project.Name);
                Add(inputs,Path.Combine(project.FullName,"input"),project.Name);
                foreach(var output in new[]{"output","outputs"})Add(outputs,Path.Combine(project.FullName,output),project.Name);
                Add(models,Path.Combine(project.FullName,"models"),project.Name);
                continue;
            }
            if(folder.Depth>=5)continue;
            foreach(var child in Directories(folder.Folder))
            {
                var childName=Path.GetFileName(child);
                if(!childName.StartsWith('.')&&!skip.Contains(childName)&&visited.Add(child))
                    queue.Enqueue((child,folder.Depth+1));
            }
        }
        return false;
    }

    private static bool IsInstall(string path) => File.Exists(Path.Combine(path,"main.py"))&&
        File.Exists(Path.Combine(path,"folder_paths.py"))&&Directory.Exists(Path.Combine(path,"comfy"));

    private static string InstanceTitle(string path)
    {
        var dir=new DirectoryInfo(path);
        if(dir.Name.Equals("ComfyUI",StringComparison.OrdinalIgnoreCase)&&
            dir.Parent?.Parent?.Name.Equals("ComfyUI-Installs",StringComparison.OrdinalIgnoreCase)==true)dir=dir.Parent;
        var title=dir.Name.Equals("ai novel",StringComparison.OrdinalIgnoreCase)?"AI Novel":dir.Name;
        var root=dir.Root.Name;
        return root.Length>1&&root[1]==':'?title+" · "+root[0]+" 盘":title;
    }

    private void RegisterInstall(string? candidate,string title)
    {
        if(NormalDirectory(candidate) is not { } home||!IsInstall(home)||!installs.Add(home))return;
        RegisterUser(Path.Combine(home,"user"),title);
        Add(workflows,Path.Combine(home,"workflows"),title);
        Add(inputs,Path.Combine(home,"input"),title);
        Add(outputs,Path.Combine(home,"output"),title);
        Add(models,Path.Combine(home,"models"),title);
        ReadModelPaths(Path.Combine(home,"extra_model_paths.yaml"));
        ReadModelPaths(Path.Combine(home,"extra_model_paths.yml"));
    }

    private void RegisterUser(string? candidate,string title)
    {
        if(NormalDirectory(candidate) is not { } user)return;
        Add(workflows,Path.Combine(user,"workflows"),title);
        foreach(var profile in Directories(user))
        {
            var name=Path.GetFileName(profile);
            Add(workflows,Path.Combine(profile,"workflows"),name.Equals("default",StringComparison.OrdinalIgnoreCase)?title:
                title+" · "+name);
        }
    }

    private void ReadProcesses(CancellationToken ct)
    {
        try
        {
            using var search=new ManagementObjectSearcher("SELECT ExecutablePath,CommandLine FROM Win32_Process WHERE "+
                "Name LIKE 'python%.exe' OR Name='ComfyUI.exe'");
            search.Options.Timeout=TimeSpan.FromSeconds(4);
            using var running=search.Get();
            foreach(ManagementObject process in running)
            {
                using(process)
                {
                    ct.ThrowIfCancellationRequested();
                    if(process["CommandLine"] is not string line||!line.Contains("main.py",StringComparison.OrdinalIgnoreCase))continue;
                    var args=SplitCommand(line);
                    var exe=process["ExecutablePath"] as string??args.FirstOrDefault();
                    var script=args.FirstOrDefault(x=>Path.GetFileName(x).Equals("main.py",StringComparison.OrdinalIgnoreCase));
                    var install=FindInstall(exe,script);
                    if(install==null&&!line.Contains("comfy",StringComparison.OrdinalIgnoreCase))continue;
                    var title=install==null?"运行中的 ComfyUI":InstanceTitle(install);
                    RegisterInstall(install,title);
                    var baseDir=Resolve(Arg(args,"--base-directory").FirstOrDefault(),install);
                    if(baseDir!=null)
                    {
                        Add(workflows,Path.Combine(baseDir,"workflows"),title);
                        Add(models,Path.Combine(baseDir,"models"),title);
                        Add(inputs,Path.Combine(baseDir,"input"),title);
                        Add(outputs,Path.Combine(baseDir,"output"),title);
                        RegisterUser(Path.Combine(baseDir,"user"),title);
                    }
                    var root=baseDir??install;
                    RegisterUser(Resolve(Arg(args,"--user-directory").FirstOrDefault(),root),title);
                    Add(inputs,Resolve(Arg(args,"--input-directory").FirstOrDefault(),root),title);
                    Add(outputs,Resolve(Arg(args,"--output-directory").FirstOrDefault(),root),title);
                    foreach(var config in Arg(args,"--extra-model-paths-config"))ReadModelPaths(Resolve(config,root));
                    if(int.TryParse(Arg(args,"--port").FirstOrDefault(),out var port)&&port is >0 and <=65535)
                        servers.Add($"http://127.0.0.1:{port}");
                }
            }
        }
        catch(Exception ex) when(ex is ManagementException or UnauthorizedAccessException or COMException or IOException) { }
    }

    private static string? FindInstall(string? exe,string? script)
    {
        if(script!=null&&Path.IsPathFullyQualified(script)&&Path.GetDirectoryName(script) is { } direct&&IsInstall(direct))
            return direct;
        if(exe==null||!Path.IsPathFullyQualified(exe))return null;
        for(var current=new FileInfo(exe).Directory;current!=null;current=current.Parent)
        {
            if(IsInstall(current.FullName))return current.FullName;
            if(script!=null&&Resolve(script,current.FullName) is { } full&&Path.GetDirectoryName(full) is { } relative&&IsInstall(relative))
                return relative;
        }
        return null;
    }

    private static IEnumerable<string> Arg(string[] args,string name)
    {
        for(var i=1;i<args.Length;i++)
        {
            if(args[i].StartsWith(name+"=",StringComparison.Ordinal))
                yield return args[i][(name.Length+1)..];
            else if(args[i]==name)
                for(var value=i+1;value<args.Length&&!args[value].StartsWith('-');value++)
                    yield return args[value];
        }
    }

    private void ReadModelPaths(string? path)
    {
        if(path==null||!modelConfigs.Add(path)||!File.Exists(path))return;
        try
        {
            using var reader=File.OpenText(path);
            var yaml=new YamlStream();
            yaml.Load(reader);
            foreach(var doc in yaml.Documents)
            {
                if(doc.RootNode is not YamlMappingNode top)continue;
                foreach(var section in top.Children.Values.OfType<YamlMappingNode>())
                {
                    var root=Path.GetDirectoryName(path)!;
                    if(section.Children.TryGetValue(new YamlScalarNode("base_path"),out var value)&&value is YamlScalarNode dir)
                        root=Resolve(dir.Value,root)??root;
                    if(section.Children.TryGetValue(new YamlScalarNode("all_model_folders"),out var all)&&
                        all is YamlScalarNode flag&&bool.TryParse(flag.Value,out var enabled)&&enabled)
                        Add(models,root,"ComfyUI 额外模型");
                    foreach(var (key,entry) in section.Children)
                        if(key is YamlScalarNode name&&name.Value is { } kind&&!modelYamlFlags.Contains(kind)&&!kind.StartsWith('.'))
                        {
                            IEnumerable<YamlScalarNode> entries=entry is YamlSequenceNode list?list.Children.OfType<YamlScalarNode>():
                                entry is YamlScalarNode scalar?[scalar]:[];
                            foreach(var item in entries)
                            foreach(var folder in (item.Value??"").Split('\n',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                                Add(models,Resolve(folder,root),"ComfyUI 额外模型 · "+kind);
                        }
                }
            }
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or YamlException or ArgumentException) { }
    }

    private static string? Resolve(string? path,string? relativeTo)
    {
        if(string.IsNullOrWhiteSpace(path))return null;
        var expanded=Environment.ExpandEnvironmentVariables(path);
        if(expanded.StartsWith("~/")||expanded.StartsWith(@"~\"))
            expanded=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),expanded[2..]);
        try {return Path.IsPathFullyQualified(expanded)?Path.GetFullPath(expanded):
            relativeTo==null?null:Path.GetFullPath(expanded,relativeTo);}
        catch(ArgumentException) {return null;}
    }

    private static void Add(Dictionary<string,Source> catalog,string? candidate,string title)
    {
        if(NormalDirectory(candidate) is { } path&&Path.GetDirectoryName(path)!=null)
            catalog.TryAdd(path,new(title,path));
    }

    private static string? NormalDirectory(string? path)
    {
        if(path==null||!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\"))return null;
        try
        {
            var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            return Directory.Exists(full)&&(File.GetAttributes(full)&FileAttributes.ReparsePoint)==0?full:null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException) {return null;}
    }

    private static string[] Directories(string path)
    {
        try {return Directory.Exists(path)?Directory.GetDirectories(path,"*",directoryOptions):[];}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {return [];}
    }

    private static string[] Files(string path,string pattern)
    {
        try {return Directory.Exists(path)?Directory.GetFiles(path,pattern,directoryOptions):[];}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {return [];}
    }

    private static JsonNode? ReadJson(string path)
    {
        try {return File.Exists(path)?JsonNode.Parse(File.ReadAllText(path)):null;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException) {return null;}
    }

    private static string[] SplitCommand(string line)
    {
        var block=CommandLineToArgvW(line,out var count);
        if(block==0)return [];
        try {return Enumerable.Range(0,count).Select(i=>Marshal.PtrToStringUni(Marshal.ReadIntPtr(block,i*IntPtr.Size))??"").ToArray();}
        finally {LocalFree(block);}
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    private static extern nint CommandLineToArgvW(string command,out int count);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    private static extern nint LocalFree(nint block);
}
