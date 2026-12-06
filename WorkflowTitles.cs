using System.Reflection;
using System.Text.Json;

namespace WorkflowDesk;

internal static class WorkflowTitles
{
    private sealed record Names(Dictionary<string,string> Titles,Dictionary<string,string> SourceSuffixes,HashSet<string> ShowSourceFor);

    private static readonly Names names=Read();

    public static string Display(string original,string source)
    {
        if(names.Titles.TryGetValue(source+"/"+original,out var scopedTitle))return scopedTitle;
        if(!names.Titles.TryGetValue(original,out var title))return original;
        if(names.ShowSourceFor.Contains(original))
            return title+" · "+names.SourceSuffixes.GetValueOrDefault(source,source);
        return title;
    }

    private static Names Read()
    {
        using var data=Assembly.GetExecutingAssembly().GetManifestResourceStream("WorkflowDesk.WorkflowNames.json")
            ?? throw new InvalidOperationException("缺少工作流中文名称资源。");
        return JsonSerializer.Deserialize<Names>(data,J.Options)
            ?? throw new InvalidOperationException("无法读取工作流中文名称。");
    }
}
