using System.Text;
using System.Text.RegularExpressions;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class ArtemisScenario
{
    static IEnumerable<string> Packages(string root)=>Find(root,"*.pfs*").Where(f=>Regex.IsMatch(f,@"\.pfs(?:\.\d{3})?$",RegexOptions.IgnoreCase));
    static IEnumerable<(string Name,long Offset,int Size)> Index(Stream s,bool strictLive=false)
    {
        var signature=Bytes(s,3);
        bool legacy=signature.AsSpan().SequenceEqual("pf6"u8);
        bool pf2=signature.AsSpan().SequenceEqual("pf2"u8);
        if(!legacy && !pf2 && !signature.AsSpan().SequenceEqual("pf8"u8))throw new InvalidDataException();
        using var reader=new BinaryReader(s,Encoding.UTF8,true);
        long end=7L+reader.ReadUInt32();
        if(pf2&&reader.ReadUInt32()!=0)throw new InvalidDataException();
        int count=reader.ReadInt32();
        if(count is <1 or >100000 || end>Math.Min(s.Length,32*1024*1024) || end<11+17*count)throw new InvalidDataException();
        var utf8=new UTF8Encoding(false,true);
        for(int i=0;i<count;i++)
        {
            string name=utf8.GetString(Bytes(s,reader.ReadUInt32(),1024)).Replace('\\','/');
            if(pf2&&(reader.ReadUInt32()!=16||reader.ReadUInt32()!=0))throw new InvalidDataException();
            uint flags=reader.ReadUInt32(), offset=reader.ReadUInt32(), length=reader.ReadUInt32();
            if(name.Length==0 || name.Any(char.IsControl) || name.Contains(':') || name.Split('/').Any(x=>x is "" or "." or ".."||x.EndsWith('.')||x.EndsWith(' ')) || length>int.MaxValue || s.Position>end || offset<end || length>s.Length-offset)throw new InvalidDataException();
            if(flags!=0 && (strictLive || name.EndsWith(".ast",StringComparison.OrdinalIgnoreCase) ||
                IsScenario(name,pf2||legacy)))throw new InvalidDataException();
            yield return (name,offset,(int)length);
        }
    }
    static bool IsScenario(string name,bool roots=false)=>(name.StartsWith("scenario/",StringComparison.OrdinalIgnoreCase)||roots&&!name.Contains('/'))
        && name.EndsWith(".iet",StringComparison.OrdinalIgnoreCase) && !name.Contains("/../",StringComparison.Ordinal);

    // A literal ASB stream is a counted list of labels and commands. Validate
    // the whole stream before admitting any strings, including terminators.
    internal static Line[] Asb(byte[] data,Action<string,string,string,int>? systemField=null,bool barriers=false)
    {
        if(!data.AsSpan().StartsWith("ASB\0\0"u8))throw new InvalidDataException();
        using var input=new MemoryStream(data);
        input.Position=5;
        using var reader=new BinaryReader(input);
        var utf8=new UTF8Encoding(false,true);
        // Engine filter definitions may exceed the dialogue bound. Only inspect them in system scripts.
        string Field(bool script=false)
        {
            int count=reader.ReadInt32();
            if(count<0||count>(script?Limit:65536)||count>=input.Length-input.Position)throw new InvalidDataException();
            int start=(int)input.Position;
            input.Position+=count;
            if(reader.ReadByte()!=0 || data.AsSpan(start,count).Contains((byte)0))throw new InvalidDataException();
            return utf8.GetString(data,start,count);
        }
        int count=reader.ReadInt32();
        if(count is <0 or >100000)throw new InvalidDataException();
        List<Line> rows=[];
        for(int i=0;i<count;i++)
        {
            int type=reader.ReadInt32();
            if(type is not (0 or 1))throw new InvalidDataException();
            string command=Field();
            if(type==1)
            {
                if(barriers)rows.Add(new(0,"","boundary"));
                continue;
            }
            reader.ReadInt32(); // script line
            int parameters=reader.ReadInt32();
            if(parameters is <0 or >1024)throw new InvalidDataException();
            // Plain ASB line markers separate displayed lines, not branches.
            // Parameterized forms and non-literal prints must break the chain.
            bool lineMarker=parameters==0 && command is "onlineend" or "onlinehead" or "onblankline";
            if(barriers&&!lineMarker&&command is not ("print" or "wait" or "click" or "cm" or "r" or "l" or "p"))
                rows.Add(new(0,"","boundary"));
            int startRow=rows.Count;
            for(int n=0;n<parameters;n++)
            {
                string key=Field();
                int offset=(int)input.Position+4;
                string value=Field(systemField!=null&&command=="lua"&&key=="script");
                if(systemField!=null){systemField(command,key,value,offset);continue;}
                bool choice=command is ("selectbtn" or "choice" or "selectbutton")&&key is ("text" or "caption");
                bool label=command is ("button" or "textbutton")&&key is ("caption" or "text");
                if((choice||label) && (value.TrimStart().StartsWith('%')||GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value)))continue;
                if((command=="print"&&key=="data"||choice||label) && value.Length is >0 and <=6000 && !value.Any(char.IsControl)
                    && !value.TrimStart().StartsWith('&') && !value.Contains("://",StringComparison.Ordinal))
                    rows.Add(new(offset,value,choice?"artemis-choice":label?"artemis-caption":"artemis-print"));
            }
            if(barriers&&command=="print")
            {
                if(rows.Count==startRow)rows.Add(new(0,"","boundary"));
                else if(parameters!=1)
                {
                    // Keep these lines eligible for direct translation, but do
                    // not infer a successor through a conditional print.
                    rows.Insert(startRow,new(0,"","boundary"));
                    rows.Add(new(0,"","boundary"));
                }
            }
        }
        if(input.Position!=input.Length)throw new InvalidDataException();
        return rows.ToArray();
    }
    internal static bool Detect(string root)
    {
        foreach(string f in Packages(root).Take(16))
        {
            if(Magic(f,"pf6"u8)||Magic(f,"pf2"u8))
            {
                using var old=File.OpenRead(f);
                var members=Index(old).ToArray();
                var entries=members.Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if(entries.Any(x=>IsScenario(x)))return true;
                if(entries.Contains("system.ini")&&entries.Count(x=>IsScenario(x,true))>=2)
                {
                    if(entries.Contains("main.iet"))return true;
                    var ini=members.First(x=>x.Name.Equals("system.ini",StringComparison.OrdinalIgnoreCase));
                    if(ini.Size<=1048576)
                    {
                        old.Position=ini.Offset;
                        if(entries.Contains(WindowsBoot(Bytes(old,ini.Size))))return true;
                    }
                }
                continue;
            }
            if(!Magic(f,"pf8"u8))continue;
            using var s=File.OpenRead(f);
            if(Index(s).Take(40).Any())return true;
        }
        return Find(root,"*.ast").Take(4).Any(f=>Magic(f,"ast = {"u8)||Magic(f,"ast={"u8)||Magic(f,"\uFEFFast = {"u8)||Magic(f,"\uFEFFast={"u8));
    }
    // Parse a literal subset of Lua tables. Never invoke an interpreter or
    // search arbitrary quoted values (paths, labels, voice ids, expressions).
    static readonly Regex Tokens=new("""\G(?:\s+|--[^\r\n]*|"(?:(?:\\.)|[^"\\])*"|'(?:(?:\\.)|[^'\\])*'|[a-zA-Z_]\w*|-?[0-9.]+|[{}=,;\[\]])""",
        RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(250));
    internal static IEnumerable<Line> Lines(string text)
    {
        Stack<string> stack=new();
        string field="",key="";
        bool root=false;int index=text.StartsWith('\uFEFF')?1:0;
        while(index<text.Length)
        {
            var token=Tokens.Match(text,index);
            if(!token.Success)throw new InvalidDataException();
            index+=token.Length;string word=token.Value;
            if(char.IsWhiteSpace(word[0])||word.StartsWith("--"))continue;
            if(word=="="){field=key;key="";continue;}
            if(word is "," or ";"){field=key="";continue;}
            if(word=="{")
            {
                if(stack.Count>48)throw new InvalidDataException();
                if(stack.Count==0 && field=="ast")root=true;
                stack.Push(field.Length==0 && stack.Count>0?stack.Peek():field);
                field=key="";continue;
            }
            if(word=="}")
            {
                if(stack.Count==0)throw new InvalidDataException();
                stack.Pop();field=key="";continue;
            }
            // Lua's ["text"] notation names a field. A quoted key
            // inside text/choice is never itself a displayed sentence.
            if(word=="[")
            {
                if(stack.Count==0)throw new InvalidDataException();
                string Next()
                {
                    while(index<text.Length)
                    {
                        var part=Tokens.Match(text,index);
                        if(!part.Success)throw new InvalidDataException();
                        index+=part.Length;
                        if(!char.IsWhiteSpace(part.Value[0])&&!part.Value.StartsWith("--"))return part.Value;
                    }
                    throw new InvalidDataException();
                }
                var subscript=Next();
                if(Next()!="]"||Next()!="=")throw new InvalidDataException();
                if(subscript[0] is '"' or '\'')field=subscript.Length>2?subscript[1..^1]:"_";
                else if(subscript.All(char.IsAsciiDigit))field=stack.Peek();
                else throw new InvalidDataException();
                key="";
                continue;
            }
            if(word=="]")throw new InvalidDataException();
            if(word[0] is '"' or '\'')
            {
                string kind=field.Length>0?field:stack.Count>0?stack.Peek():"";
                string value=word[1..^1];
                if(value.Contains('\\'))
                {
                    // Only the literal quote of the current string can be
                    // unescaped without interpreting script/control syntax.
                    value=value.Replace("\\"+word[0],word[0].ToString(),StringComparison.Ordinal);
                }
                if(root && stack.Count!=0 && stack.Last()=="ast" && kind is "name" or "text" or "message" or "select" or "choice" or "caption"
                    && !value.Contains('\\') && !value.Contains('/') && !value.StartsWith('@') && !value.Any(char.IsControl))
                    yield return new(token.Index+1,value,"ast-"+kind);
                key=value;field="";
            }
            else key=word;
        }
        if(stack.Count!=0||!root)throw new InvalidDataException();
    }
    internal static void Read(string root,ScenarioCatalog scan)
    {
        void Parse(string file,string member,Stream stream,int size)
        {
            scan.Reserve(size);var data=Bytes(stream,size);var body=Decode(data,out var encoding);
            var rows=Lines(body).Take(100001).ToArray();
            if(rows.Length>100000)throw new InvalidDataException();
            scan.Add(file,member,data,encoding,rows);
        }
        foreach(string f in Find(root,"*.ast",true))
            scan.Try(f,()=>{using var s=File.OpenRead(f);Parse(f,"",s,checked((int)s.Length));});
        foreach(string f in Packages(root))
            scan.Try(f,()=>{
                using var s=File.OpenRead(f);
                bool literal=Magic(f,"pf6"u8)||Magic(f,"pf2"u8);
                foreach(var item in Index(s).ToArray())
                {
                    scan.Token.ThrowIfCancellationRequested();
                    bool binary=IsScenario(item.Name,literal);
                    if(!binary && !item.Name.EndsWith(".ast",StringComparison.OrdinalIgnoreCase))continue;
                    long next=s.Position;
                    scan.Try(f+"::"+item.Name,()=>{
                        s.Position=item.Offset;
                        if(!binary){Parse(f,item.Name,s,item.Size);return;}
                        scan.Reserve(item.Size);
                        var data=Bytes(s,item.Size);
                        if(literal&&!data.AsSpan().StartsWith("ASB\0\0"u8))
                        {
                            var body=Decode(data,out var format,true);
                            scan.Add(f,item.Name,data,format,LiteralLines(body));
                        }
                        else scan.Add(f,item.Name,data,"utf-8",Asb(data));
                    });
                    s.Position=next;
                }
            });
    }
}
