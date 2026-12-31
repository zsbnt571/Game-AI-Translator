using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class RpgAuxiliaryFiles
{
    private static readonly Regex DraftName=new(@"^(Map[0-9]{3,6})(?:[ _-]+(?:working|copy)(?:[ _-]*[0-9]{1,4})?)\.json$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    internal static string? Draft(string file)
    {
        var match=DraftName.Match(file);
        return match.Success?match.Groups[1].Value+".json":null;
    }

    internal static bool IsFileIndex(string contents,string dataRoot,WebGameArchive? archive,string prefix,int limit)
    {
        // Do not skip valid JSON, a plugin's arbitrary Stamp.json, or files
        // that only resemble an index by name. No plugin code is run.
        if(!contents.StartsWith("N4",StringComparison.Ordinal) || contents.Length<16 ||
           contents.Length%4!=0 || !contents.All(c=>char.IsAsciiLetterOrDigit(c)||c is '+' or '/' or '='))return false;
        const string relative="js/plugins/DKTools.js";
        string script;
        if(archive!=null)
        {
            string key=prefix+relative;
            if(!archive.Contains(key)||archive.Size(key)>limit)return false;
            script=archive.Text(key,limit);
        }
        else
        {
            string file=Path.Combine(dataRoot,relative);
            if(!File.Exists(file)||new FileInfo(file).Length>limit)return false;
            for(string? path=file;path!=null && path!=dataRoot;path=Path.GetDirectoryName(path))
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
            script=File.ReadAllText(file);
        }
        return script.Contains("data/Stamp.json",StringComparison.Ordinal)&&
            script.Contains("DKTools.IO.File",StringComparison.Ordinal)&&script.Contains("decompressFromBase64",StringComparison.Ordinal);
    }
}
