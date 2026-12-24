using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

// Only the map event -> page -> command path. Never scan arbitrary byte strings
// from the database (asset names, variable names and commands are not dialogue).
internal static partial class LcfScenario
{
    internal const string Engine="RPG Maker 2000/2003";
    static int Number(ReadOnlySpan<byte> data,ref int pos)
    {
        uint result=0;
        for(int i=0;i<5;i++)
        {
            if(pos>=data.Length || result>uint.MaxValue>>7)throw new InvalidDataException();
            byte b=data[pos++];
            result=result<<7 | (uint)(b&127);
            if(b<128)return unchecked((int)result);
        }
        throw new InvalidDataException();
    }
    static ReadOnlySpan<byte> Field(ReadOnlySpan<byte> data,ref int pos)
    {
        int size=Number(data,ref pos);
        if((uint)size>(uint)(data.Length-pos))throw new InvalidDataException();
        int start=pos;pos+=size;
        return data.Slice(start,size);
    }
    internal static Line[] Messages(byte[] bytes)
    {
        if(!bytes.AsSpan().StartsWith("\nLcfMapUnit"u8))throw new InvalidDataException();
        List<Line> rows=[];
        void Commands(ReadOnlySpan<byte> data,int offset)
        {
            int pos=0;
            while(pos<data.Length)
            {
                int op=Number(data,ref pos);
                Number(data,ref pos); // indentation
                var field=Field(data,ref pos);
                int begin=offset+pos-field.Length;
                int parameters=Number(data,ref pos);
                if(parameters is <0 or >65535)throw new InvalidDataException();
                for(int i=0;i<parameters;i++)Number(data,ref pos);
                if(op is not (10110 or 20110) || field.Length==0)continue;
                if(field.Length>16384 || rows.Count>=100000)throw new InvalidDataException();
                string text=Decode(field.ToArray(),out _,true);
                rows.Add(new(begin,text,op==10110 ? "lcf-message" : "lcf-continuation"));
            }
        }
        void Fields(ReadOnlySpan<byte> data,int offset,int level)
        {
            int pos=0,count=level==0 ? 1 : Number(data,ref pos);
            if(count is <0 or >100000)throw new InvalidDataException();
            for(int record=0;record<count;record++)
            {
                if(level!=0)Number(data,ref pos); // event/page ID
                while(pos<data.Length || level!=0)
                {
                    int key=Number(data,ref pos);
                    if(key==0)break;
                    var field=Field(data,ref pos);
                    int start=offset+pos-field.Length;
                    if((level,key) is (0,81) or (1,5))Fields(field,start,level+1);
                    else if(level==2 && key==52)Commands(field,start);
                }
            }
            if(pos!=data.Length)throw new InvalidDataException();
        }
        Fields(bytes.AsSpan(11),11,0);
        return rows.ToArray();
    }
    internal static void Read(string root,GameInfo game,ScenarioCatalog scan)
    {
        var originals=ScenarioFilePatch.Originals(game);
        foreach(var path in Find(root,"Map*.lmu"))
        {
            string name=Path.GetFileNameWithoutExtension(path);
            if(name.Length!=7 || !name[3..].All(char.IsAsciiDigit))continue;
            scan.Try(path,()=>{
                using var stream=File.OpenRead(originals.GetValueOrDefault(path,path));
                scan.Reserve(stream.Length);
                var bytes=Bytes(stream,stream.Length);
                scan.Add(path,"",bytes,"lcf",Messages(bytes));
            });
        }
    }
}
