using CUE4Parse.UE4.Assets;

internal sealed record OptionSource(string text,string file,string location,string hash);

internal static class OptionTextReader
{
    internal static IEnumerable<OptionSource> Read(IPackage package,string file,string hash)
    {
        if (!package.CanDeserialize || package.ExportMapLength is <=0 or >4096) yield break;
        for (int i=0;i<package.ExportMapLength;i++)
        {
            string? name=null;
            string[] options=[];
            string selected="";
            try
            {
                var obj=package.GetExport(i);
                if (obj?.ExportType!="ComboBoxString") continue;
                name=obj.Name;
                options=obj.GetOrDefault<string[]>("DefaultOptions",[]);
                selected=obj.GetOrDefault("SelectedOption","");
            }
            catch (Exception) { continue; } // A custom export cannot supply typed options.
            for (int j=0;j<Math.Min(256,options.Length);j++)
                if (Usable(options[j])) yield return new(options[j],file,$"{name}.DefaultOptions[{j}]",hash);
            if (Usable(selected)) yield return new(selected,file,name+".SelectedOption",hash);
        }
    }

    private static bool Usable(string? text)=>text is {Length:>0 and <=256} && text.Any(char.IsLetter) &&
        !text.Any(char.IsControl) && !text.Contains('/') && !text.Contains('\\');
}
