using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class ArtemisScenario
{
    // These volumes each contain a complete index. Offsets are local to that
    // volume. A suffix is not an instruction to override an earlier script.
    internal sealed record Member(string File,string Name,long Offset,int Size)
    {
        internal byte[] Read()
        {
            if(!Regular(File))throw new InvalidDataException();
            using var input=System.IO.File.OpenRead(File);
            input.Position=Offset;
            return Bytes(input,Size);
        }
    }
    internal sealed record Layout(string Format,int Volumes,int Entries,int Repeated,Member[] Scripts)
    {
        internal int Ast=>Scripts.Count(x=>x.Name.EndsWith(".ast",StringComparison.OrdinalIgnoreCase));
        internal bool Has(string name)=>Scripts.Any(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
        internal Member[] Scenarios()
        {
            var result=Scripts.Where(x=>IsScenario(x.Name,Format is "pf2" or "pf6")).ToArray();
            if(Ast!=0||result.Length is 0 or >4096||result.Sum(x=>(long)x.Size)>128L*1024*1024)
                throw new InvalidDataException();
            return result;
        }
    }
    internal static Layout Volumes(string root)
    {
        if(!Folder(root))throw new InvalidDataException();
        var files=Directory.EnumerateFileSystemEntries(root,"*.pfs*")
            .Where(f=>f.EndsWith(".pfs",StringComparison.OrdinalIgnoreCase)||
                Path.GetFileName(f).Contains(".pfs.",StringComparison.OrdinalIgnoreCase)).Take(65).ToArray();
        var main=files.Where(f=>f.EndsWith(".pfs",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(files.Length>64||main.Length!=1||files.Any(f=>!Regular(f)))throw new InvalidDataException();
        var actual=files.ToDictionary(f=>f,f=>f,StringComparer.OrdinalIgnoreCase);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var scripts=new List<Member>();
        long total=0;
        int count=0,repeats=0;
        string? format=null;
        for(int i=0;i<files.Length;i++)
        {
            string expected=i==0?main[0]:main[0]+"."+(i-1).ToString("D3",System.Globalization.CultureInfo.InvariantCulture);
            if(!actual.TryGetValue(expected,out var file))throw new InvalidDataException();
            using var stream=File.OpenRead(file);
            string version=Encoding.ASCII.GetString(Bytes(stream,3));
            format??=version;
            if(format!=version)throw new InvalidDataException();
            stream.Position=0;
            foreach(var entry in Index(stream,true))
            {
                if(++count>200000||(total+=entry.Name.Length)>16*1024*1024)throw new InvalidDataException();
                bool script=entry.Name.StartsWith("system/",StringComparison.OrdinalIgnoreCase)||
                    entry.Name.Equals("system.ini",StringComparison.OrdinalIgnoreCase)||
                    Path.GetExtension(entry.Name).ToLowerInvariant() is ".ast" or ".iet" or ".lua" or ".asb";
                // Duplicated sound or artwork is not consumed by this adapter.
                if(!names.Add(entry.Name)){if(script)throw new InvalidDataException();repeats++;}
                if(script)scripts.Add(new(file,entry.Name,entry.Offset,entry.Size));
            }
        }
        return new(format!,files.Length,count,repeats,scripts.ToArray());
    }
}
