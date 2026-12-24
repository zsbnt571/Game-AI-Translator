namespace ScreenshotTranslationUiTester;

internal static partial class GodotScriptCatalog
{
    private static bool NewDisplayValue(string value)
    {
        if(GameResourcePath.IsFile(value)||GameResourcePath.IsColorLiteral(value)||!GodotBinaryCatalog.DisplayValue(value))return false;
        string plain=System.Text.RegularExpressions.Regex.Replace(value,@"\[(?:/?[a-z_]+(?:[ =][^\]\r\n]*)?)\]|%(?:[-+#0 ]*\d*(?:\.\d+)?[sdifouxXeEgGc%])","");
        return plain.Any(char.IsLetter) && !System.Text.RegularExpressions.Regex.IsMatch(plain,@"^[\w]+(?:_[\w]*)+$");
    }
    // Follow a loop variable from a constant collection into a displayed
    // control. Only the indexed columns and dictionary keys actually used by
    // that control are admitted, never adjacent IDs or keys.
    private static void ReadDisplayCollections(Token[] t,string file,string hash,ScriptOfflineCatalog catalog,CancellationToken ct)
    {
        var arrays=new Dictionary<string,(int Start,int End)>(StringComparer.Ordinal);
        var end=new Dictionary<int,int>();
        var stack=new Stack<int>();
        for(int i=0;i<t.Length;i++){
            if(t[i].Kind is 73 or 75 or 77)stack.Push(i);
            else if(t[i].Kind is 74 or 76 or 78 && stack.TryPop(out int start))end[start]=i;
        }
        var lines=t.GroupBy(x=>x.Line).ToDictionary(g=>g.Key,g=>g.ToArray());
        for(int i=0;i+3<t.Length;i++){
            if(t[i].Kind!=57 || t[i+1].Text is not {} name)continue;
            int at=i+2;
            while(at<t.Length&&t[at].Line==t[i].Line&&t[at].Kind!=28)at++;
            if(at+1<t.Length&&t[at].Kind==28&&t[at+1].Kind==73&&end.TryGetValue(at+1,out int last))
                arrays[name]=(at+1,last);
        }
        static bool Sink(Token[] row)=>row.Length>3 && row.Select((x,i)=>(x,i)).Any(v=>
            v.i>0 && row[v.i-1].Kind==81 && v.i+1<row.Length &&
            (row[v.i+1].Kind==28 && v.x.Text is ("text" or "bbcode_text" or "tooltip_text" or "placeholder_text")
            ||row[v.i+1].Kind==77 && v.x.Text is ("set_text" or "append_text" or "add_text" or "add_item")));
        void Add(Token v){
            if(v.Kind==3 && v.Text is {} s && NewDisplayValue(s))
                catalog.Add(s,file,$"line:{v.Line}/display-collection",hash,"godot-script-display");
        }
        var returnedToControl=new HashSet<string>(StringComparer.Ordinal);
        foreach(var row in lines.Values.Where(Sink)){
            for(int k=1;k+1<row.Length;k++)
                if(row[k-1].Kind==28 && row[k].Kind==2 && row[k+1].Kind==77 && row[k].Text is {} fn) returnedToControl.Add(fn);
        }
        string? function=null;
        for(int i=0;i+1<t.Length;i++){
            if(t[i].Kind==60)function=t[i+1].Text;
            if(function==null||!returnedToControl.Contains(function)||t[i].Kind!=48)continue;
            if(t[i+1].Kind==3 && (i+2==t.Length||t[i+2].Line!=t[i].Line||t[i+2].Kind is 27 or 40))Add(t[i+1]);
            if(lines.TryGetValue(t[i].Line,out var row))
                for(int k=1;k<row.Length;k++)if(row[k-1].Kind==42)Add(row[k]);
        }
        for(int i=0;i+3<t.Length;i++){
            ct.ThrowIfCancellationRequested();
            if(t[i].Kind!=43||t[i+1].Text is not {} it||t[i+2].Kind!=61||t[i+3].Text is not {} name||!arrays.TryGetValue(name,out var range))continue;
            var columns=new HashSet<long>();var keys=new HashSet<string>(StringComparer.Ordinal);
            bool scalar=false;
            for(int k=i+4;k<t.Length&&t[k].Kind!=60;k++){
                if(t[k].Text!=it||!lines.TryGetValue(t[k].Line,out var row)||!Sink(row))continue;
                if(k+3<t.Length&&t[k+1].Kind==73&&t[k+3].Kind==74){
                    if(t[k+2].Number is {} col)columns.Add(col);else if(t[k+2].Text is {} key)keys.Add(key);
                }else if(k+4<t.Length&&t[k+1].Kind==81&&t[k+2].Text=="get"&&t[k+3].Kind==77&&t[k+4].Text is {} key)keys.Add(key);
                else if(k+1==t.Length||t[k+1].Line!=t[k].Line||t[k+1].Kind==78)scalar=true;
            }
            var listKeys=new HashSet<string>(StringComparer.Ordinal);
            // A returned joined list is rendered by the control. Follow nested
            // dictionary arrays only when their iterator is appended to a list
            // that actually reaches this return expression.
            int func=i;
            while(func>0&&t[func].Kind!=60)func--;
            if(func+1<t.Length && t[func+1].Text is {} fn && returnedToControl.Contains(fn)){
                var body=lines.Values.Where(r=>r[0].Line>=t[i].Line).TakeWhile(r=>r[0].Kind!=60).ToArray();
                var joined=new HashSet<string>(StringComparer.Ordinal);
                foreach(var r in body.Reverse()){
                    if(r[0].Kind!=48 && (r[0].Text==null||!joined.Contains(r[0].Text!)||!r.Any(x=>x.Text=="append")))continue;
                    for(int a=0;a+2<r.Length;a++)if(r[a].Text=="join" && r[a+1].Kind==77 && r[a+2].Text is {} list)joined.Add(list);
                }
                foreach(var r in body.Where(r=>r.Length>=9&&r[0].Kind==43&&r[2].Kind==61&&r[3].Text==it&&r[5].Text=="get"&&r[7].Kind==3)){
                    if(r[7].Text is {} key && body.Any(a=>a.Length>=5&&a[0].Text is {} target&&joined.Contains(target)&&a[2].Text=="append"&&a.Skip(4).Any(x=>x.Kind==2&&x.Text==r[1].Text)))listKeys.Add(key);
                }
            }
            for(int k=range.Start+1;k<range.End;k++){
                if(t[k].Kind is 73 or 75 && end.TryGetValue(k,out int last)){
                    int column=0;
                    for(int a=k+1;a<last;a++){
                        if(t[k].Kind==73 && columns.Contains(column))Add(t[a]);
                        if(t[k].Kind==75 && a+2<last&&t[a].Text is {} key&&keys.Contains(key)&&t[a+1].Kind==84)Add(t[a+2]);
                        if(t[k].Kind==75&&a+2<last&&t[a].Text is {} listKey&&listKeys.Contains(listKey)&&t[a+1].Kind==84&&t[a+2].Kind==73&&end.TryGetValue(a+2,out int limit)){
                            for(int item=a+3;item<limit;item++){
                                if(end.TryGetValue(item,out int nested))item=nested;
                                else Add(t[item]);
                            }
                        }
                        if(end.TryGetValue(a,out int next))a=next;
                        else if(t[a].Kind==79)column++;
                    }
                    k=last;
                }else if(scalar)Add(t[k]);
            }
        }
        foreach(var row in lines.Values){
            if(!Sink(row))continue;
            // The alternate literal in a conditional assignment is also visible.
            for(int k=1;k<row.Length;k++)if(row[k-1].Kind==42)Add(row[k]);
        }
    }
}
