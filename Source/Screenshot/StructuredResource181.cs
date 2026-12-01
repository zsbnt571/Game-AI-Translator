using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

// Content contracts, not executable names. These readers never evaluate script
// values or infer display authority from a file extension alone.
internal static class StructuredResource181
{
    internal const int MaxTextBytes = 64 * 1024 * 1024;
    internal static string Pointer(string key)=>key.Replace("~","~0").Replace("/","~1");

    internal static bool ReadSections(string body,bool languageResource,Action<string,string> add,CancellationToken token)
    {
        string[] lines=body.TrimStart('\ufeff').Replace("\r\n","\n").Split('\n');
        bool sectionSeen=lines.Take(32).Any(l=>Regex.IsMatch(l.Trim(),@"^\[[\p{L}\p{N} _.-]+\]$"));
        bool IsRow(string l)=>l.IndexOf('|') is >0 and <256 && !l.TrimStart().StartsWith("//") &&
            Regex.IsMatch(l[..l.IndexOf('|')],@"^[^\r\n\[\]{}]+$");
        if(!sectionSeen && !(languageResource&&lines.Count(IsRow)>=2))return false;
        if(!lines.Any(IsRow))return false;
        string section="",key="",value="";int first=0;
        void Flush(){if(key.Length>0)add(value,"section:"+Pointer(section)+"/key:"+Pointer(key)+"/line:"+first);key="";value="";}
        for(int i=0;i<lines.Length;i++)
        {
            token.ThrowIfCancellationRequested();string line=lines[i],trim=line.Trim();
            if(Regex.IsMatch(trim,@"^\[[\p{L}\p{N} _.-]+\]$")){Flush();section=trim[1..^1];continue;}
            if(trim.StartsWith("//")||trim.StartsWith('#'))continue;
            if(IsRow(line)){Flush();int at=line.IndexOf('|');key=line[..at].Trim();value=line[(at+1)..];first=i+1;}
            else if(key.Length>0&&trim.Length>0)value+="\n"+line;
        }
        Flush();return true;
    }

    internal static bool ReadCompound(string body,Action<string,string,int> read,CancellationToken token)
    {
        // A length-bounded sequence of tableName @/ JSON-array/object @/.
        // Parse complete JSON values so @/ inside a string is never a delimiter.
        string text=body.TrimStart('\ufeff',' ','\r','\n','\t');int offset=0,index=0;
        var tables=new List<(string,string,int)>();
        while(offset<text.Length)
        {
            token.ThrowIfCancellationRequested();int sep=text.IndexOf("@/",offset,StringComparison.Ordinal);
            if(sep<0||sep-offset is <1 or >128)return false;
            string name=text[offset..sep].Trim();if(!Regex.IsMatch(name,@"^[\p{L}_][\p{L}\p{N}_.-]*$"))return false;
            int start=sep+2;while(start<text.Length&&char.IsWhiteSpace(text[start]))start++;
            if(start==text.Length||text[start] is not ('[' or '{'))return false;
            bool quoted=false,escaped=false;int depth=0,end=start;
            for(;end<text.Length;end++)
            {
                if((end&4095)==0)token.ThrowIfCancellationRequested();char c=text[end];
                if(quoted){if(escaped)escaped=false;else if(c=='\\')escaped=true;else if(c=='"')quoted=false;continue;}
                if(c=='"'){quoted=true;continue;}if(c is '[' or '{')depth++;else if(c is ']' or '}'){if(--depth==0){end++;break;}}
                if(depth>64)return false;
            }
            if(depth!=0||quoted||end>text.Length)return false;
            string json=text[start..end];while(end<text.Length&&char.IsWhiteSpace(text[end]))end++;
            if(end+2>text.Length||text.Substring(end,2)!="@/")return false;
            tables.Add((name,json,index++));if(index>2048)throw new IOException("复合文本表超过 2048 段读取上限");
            offset=end+2;while(offset<text.Length&&char.IsWhiteSpace(text[offset]))offset++;
        }
        if(tables.Count==0)return false;
        foreach(var (name,json,i) in tables)read(name,json,i);return true;
    }

    internal static bool ReadDialogueGraph(JsonElement root,Action<string,string> add,CancellationToken token)
    {
        if(root.ValueKind!=JsonValueKind.Object)return false;
        bool Array(string key)=>root.TryGetProperty(key,out var e)&&e.ValueKind==JsonValueKind.Array;
        // Require related authored-graph collections. A miscellaneous JSON Name
        // or Value must never become a display string through inherited context.
        bool character=Array("Dialogues")&&(Array("Quests")||Array("GlobalResponses")||Array("BackgroundChatter"));
        bool story=Array("ItemOverrides")&&(Array("Achievements")||Array("ItemGroupBehaviors"));
        if(!character&&!story)return false;
        void Field(JsonElement obj,string path,string name)
        {if(obj.ValueKind==JsonValueKind.Object&&obj.TryGetProperty(name,out var e)&&e.ValueKind==JsonValueKind.String)add(e.GetString()!,path+"/"+name);}
        void Rows(JsonElement obj,string path,string key,Action<JsonElement,string> visit)
        {
            if(obj.ValueKind!=JsonValueKind.Object||!obj.TryGetProperty(key,out var list)||list.ValueKind!=JsonValueKind.Array)return;
            int i=0;foreach(var row in list.EnumerateArray()){token.ThrowIfCancellationRequested();visit(row,path+"/"+key+"/"+i++);}
        }
        if(character)
        {
            Rows(root,"","Dialogues",(row,p)=>{Field(row,p,"Text");Rows(row,p,"AlternateTexts",(r,s)=>Field(r,s,"Text"));Rows(row,p,"Responses",(r,s)=>Field(r,s,"Text"));});
            foreach(string field in new[]{"GlobalResponses","GlobalGoodbyeResponses","BackgroundChatter"})Rows(root,"",field,(r,p)=>Field(r,p,"Text"));
            Rows(root,"","Quests",(r,p)=>{foreach(string f in new[]{"Name","Details","CompletedDetails","FailedDetails"})Field(r,p,f);Rows(r,p,"ExtendedDetails",(e,s)=>Field(e,s,"Details"));});
        }
        if(story)
        {
            foreach(string key in new[]{"ItemOverrides","ItemGroupBehaviors"})Rows(root,"",key,(r,p)=>
            {if(key=="ItemOverrides")Field(r,p,"DisplayName");Rows(r,p,"ItemActions",(a,s)=>Field(a,s,"ActionName"));Rows(r,p,"UseWiths",(a,s)=>Field(a,s,"CustomCantDoThatMessage"));});
            Rows(root,"","Achievements",(r,p)=>{Field(r,p,"Name");Field(r,p,"Description");});
        }
        return true;
    }

    // Untagged record tables sometimes put resource keys in display-looking
    // columns. Require repeated symbolic values AND numeric/id row structure;
    // localized dictionaries and isolated ordinary words are not this schema.
    internal static HashSet<string> ReferenceColumns(JsonElement root,CancellationToken token)
    {
        var result=new HashSet<string>(StringComparer.Ordinal);
        if(root.ValueKind!=JsonValueKind.Array||root.GetArrayLength()<3)return result;
        var values=new Dictionary<string,List<string>>(StringComparer.Ordinal);int records=0,structured=0;
        foreach(var row in root.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();if(row.ValueKind!=JsonValueKind.Object)continue;records++;
            var fields=row.EnumerateObject().ToArray();
            if(fields.Any(p=>p.Value.ValueKind==JsonValueKind.Number||UnityTextResourceLanguageSelection.IsIdentifier(p.Name)))structured++;
            foreach(var field in fields.Where(p=>p.Value.ValueKind==JsonValueKind.String&&UnityTextResourceLanguageSelection.IsTextField(p.Name)))
            {string value=field.Value.GetString()!;if(value.Length==0)continue;if(!values.TryGetValue(field.Name,out var column))values[field.Name]=column=[];column.Add(value);}
        }
        if(records<3||structured*2<records)return result;
        foreach(var (name,column) in values)
            if(column.Count>=3&&column.All(v=>Regex.IsMatch(v,@"^(?:#none|[A-Za-z][A-Za-z0-9]*(?:_[A-Za-z0-9]+){2,})$")))result.Add(name);
        return result;
    }
    internal static bool LocaleColumns(IEnumerable<string> names)=>names.Select(UnityTextResourceLanguageSelection.Locale).Where(l=>l is not null).Distinct().Count()>=2;
}
