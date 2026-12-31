using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class NovelWebCatalog
{
    internal static string? Detect(WebGameArchive files,string prefix)
    {
        if(files.Contains(prefix+"tyrano/tyrano.js")&&files.Contains(prefix+"tyrano/plugins/kag/kag.js"))return "TyranoScript";
        if(files.Contains(prefix+"data/ENGINE.js")&&files.Contains(prefix+"data/SCRIPTS.js")&&files.Contains(prefix+"data/SUMMARIES.json.js"))return "Visual Novel Maker";
        if(files.Contains(prefix+"scene.js")&&files.Contains(prefix+"navigator.js")&&files.Names.Any(n=>ChoiceScene(files,prefix,n)))return "ChoiceScript";
        if(files.Contains(prefix+"index.html"))
        {
            try
            {
                using var book=CompiledBook(files.Text(prefix+"index.html",16*1024*1024));
                if(book is not null)return "ChoiceScript";
            }
            catch(Exception ex)when(ex is IOException or InvalidDataException or System.Text.DecoderFallbackException or JsonException){ }
        }
        return null;
    }
    // Standalone exports embed a JSON scene table. Never run the scripts or
    // treat arbitrary JavaScript objects as a list of translatable strings.
    internal const string SceneMarker="<script>allScenes = ";
    internal static JsonDocument? CompiledBook(string html)
    {
        const string marker=SceneMarker;
        int start=html.IndexOf(marker,StringComparison.Ordinal);
        if(start<0 || !html.Contains("Scene.prototype.",StringComparison.Ordinal) ||
           !html.Contains("id=\"text\"",StringComparison.Ordinal))return null;
        start+=marker.Length;
        int end=html.IndexOf("</script>",start,StringComparison.OrdinalIgnoreCase);
        if(end<=start)return null;
        var doc=JsonDocument.Parse(html.AsMemory(start,end-start),new(){MaxDepth=16});
        if(doc.RootElement.ValueKind==JsonValueKind.Object &&
           doc.RootElement.TryGetProperty("startup",out var first) && first.ValueKind==JsonValueKind.Object &&
           first.TryGetProperty("lines",out var lines) && lines.ValueKind==JsonValueKind.Array &&
           first.TryGetProperty("labels",out var labels) && labels.ValueKind==JsonValueKind.Object)return doc;
        doc.Dispose();return null;
    }
    // The official layout keeps scene.js at the web root and the active
    // scenes under mygame/. Keep supporting flat distributions as well.
    private static bool ChoiceScene(WebGameArchive files,string prefix,string name)
    {
        if(!name.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))return false;
        bool nested=files.Contains(prefix+"mygame/mygame.js")&&files.Contains(prefix+"mygame/scenes/startup.txt");
        return name.StartsWith(prefix+(nested?"mygame/scenes/":"scenes/"),files.PathComparison);
    }
    internal static bool IsNovel(string engine)=>engine is "TyranoScript" or "Visual Novel Maker" or "ChoiceScript";
    internal static string Id(string engine)=>engine switch{"TyranoScript"=>"tyrano","Visual Novel Maker"=>"vnmaker","ChoiceScript"=>"choicescript",_=>throw new ArgumentException("未知文字引擎")};
    // Only whole path segments and explicit filename suffixes are locale
    // evidence. A title merely containing "English" or "jp" is not a pack.
    private static string ResourceLocale(string name)
    {
        var parts=name.Replace('\\','/').Split('/');
        foreach(string part in parts.SkipLast(1).Reverse())
            if(UnityTextResourceLanguageSelection.Locale(part) is {} language)return language;
        string stem=Path.GetFileNameWithoutExtension(parts[^1]);
        if(stem.EndsWith(".json",StringComparison.OrdinalIgnoreCase))stem=Path.GetFileNameWithoutExtension(stem);
        if(UnityTextResourceLanguageSelection.Locale(stem) is {} whole)return whole;
        for(int i=0;i<stem.Length;i++)
            if((stem[i] is '.' or '_' or '-')&&UnityTextResourceLanguageSelection.Locale(stem[(i+1)..]) is {} suffix)return suffix;
        return "";
    }
    private sealed class BudgetReachedException : Exception { }
    internal static RpgTextCatalogResult Read(WebGame game,CancellationToken token,string preferredLanguage="")
    {
        using var archive=game.Host==ChoiceBook.Host ? new WebGameArchive(new FileInfo(game.Archive)) : new WebGameArchive(game.Archive);
        var texts=new HashSet<string>(StringComparer.Ordinal);var trusted=new HashSet<string>(StringComparer.Ordinal);var unlocalized=new HashSet<string>(StringComparer.Ordinal);var issues=new List<CatalogReadIssue>();var origins=new CatalogOrigins();int files=0,nodes=0;bool trustedSource=false;
        var watch=System.Diagnostics.Stopwatch.StartNew();var dialogue=new StaticDialogueContexts();
        void Check(){token.ThrowIfCancellationRequested();if(++nodes>1000000||watch.ElapsedMilliseconds>30000)throw new BudgetReachedException();}
        void Add(string? text){Check();if(!string.IsNullOrWhiteSpace(text)&&text.Length<=6000&&RpgTextCatalog.IsText(text)){if(texts.Count>=100000&&!texts.Contains(text))throw new BudgetReachedException();texts.Add(text);if(trustedSource)trusted.Add(text);}}
        try
        {
            ReadScripts();
        }
        catch(BudgetReachedException)
        {
            // Keep validated fields. An incomplete group cannot supply context.
            issues.Add(new(CatalogIssueKind.Limited,game.Engine,"目录读取达到数量或时间上限，已保留读出的文字。"));
        }
        var dialogueContexts=dialogue.Finish(origins.Items,origins.Truncated||issues.Count>0,texts);
        var characterBindings=dialogue.FinishCharacters(origins.Items,origins.Truncated||issues.Count>0,texts);
        issues.Add(new(CatalogIssueKind.Incomplete,game.Engine,"已读取可确认的文字字段；动态表达式、插件及图片文字仍需运行时覆盖。"));
        return new(texts.ToArray(),files,issues.Select(i=>i.Source+"："+i.Reason).ToArray()){
            SelectedLanguage=preferredLanguage,TrustedSourceTexts=trusted,UnlocalizedSourceTexts=unlocalized,Origins=origins.Items,OriginsTruncated=origins.Truncated,ReadCompleted=false,Report=new(false,issues.ToArray()),DialogueContexts=dialogueContexts,CharacterBindings=characterBindings};
        void ReadScripts()
        {
            bool preserveTyranoWhitespace=false;string configName=game.Prefix+"data/system/Config.tjs";
            if(game.Engine=="TyranoScript"&&archive.Contains(configName))
            {
                try{preserveTyranoWhitespace=TyranoTextCatalog.PreservesAttributeWhitespace(archive.Text(configName,1024*1024),Check);files++;}
                catch(Exception e)when(e is IOException or InvalidDataException or System.Text.DecoderFallbackException)
                {issues.Add(new(CatalogIssueKind.Unsupported,configName,"标签空白配置未能完整读取，属性按默认规则收集，游戏内仍可补译。"));}
            }
            string standalone=game.Host==ChoiceBook.Host ? game.Main : game.Prefix+"index.html";
            bool compiled=game.Engine=="ChoiceScript" && archive.Contains(standalone)
                && !(archive.Contains(game.Prefix+"scene.js")&&archive.Contains(game.Prefix+"navigator.js")&&archive.Names.Any(n=>ChoiceScene(archive,game.Prefix,n)));
            foreach(string name in archive.Names.Where(n=>n.StartsWith(game.Prefix,archive.PathComparison)).Take(100000))
            {
                Check();bool tyrano=game.Engine=="TyranoScript"&&name.EndsWith(".ks",StringComparison.OrdinalIgnoreCase);
                // A loose legacy export can also contain another platform's
                // application bundle, backups and an unrelated second copy.
                if(tyrano && !game.Candidate && game.Host=="NW.js" &&
                    !name.StartsWith("data/scenario/",StringComparison.OrdinalIgnoreCase))continue;
                bool choice=game.Engine=="ChoiceScript"&&(compiled?name.Equals(standalone,archive.PathComparison):ChoiceScene(archive,game.Prefix,name));
                bool vn=game.Engine=="Visual Novel Maker"&&name.StartsWith(game.Prefix+"data/",archive.PathComparison)&&name.EndsWith(".json.js",StringComparison.OrdinalIgnoreCase);
                if(!tyrano&&!choice&&!vn)continue;
                string locale=ResourceLocale(name[game.Prefix.Length..]);
                // Wait for an actual game locale before pretranslating a declared
                // pack. Current-screen text has independent runtime authority.
                if(locale.Length>0&&(preferredLanguage.Length==0||locale!=preferredLanguage))continue;
                trustedSource=locale.Length>0&&locale==preferredLanguage;
                try
                {
                    byte[] image=archive.Read(name,16*1024*1024);string content=new System.Text.UTF8Encoding(false,true).GetString(image).TrimStart('\uFEFF');files++;
                    string hash=CatalogOrigins.Hash(image);var pending=new List<(string Text,string Location,string Kind)>();
                    void Stage(string? text,string at,string kind)
                    {Check();if(text is not null&&text.Length<=6000&&RpgTextCatalog.IsText(text)){if(pending.Count>=100000)throw new InvalidDataException("单个脚本文本数量达到上限。");pending.Add((text,at,kind));}}
                    var choiceRefs=tyrano||choice&&!compiled?NovelChoiceReference.Read(content,tyrano,Check,name):null;
                    void Commit(string prefix="")
                    {foreach(var field in pending){Add(field.Text);if(locale.Length==0)unlocalized.Add(field.Text);var reference=choiceRefs?.GetValueOrDefault(field.Location);
                        origins.Add(new(field.Text,name,prefix+field.Location,hash,field.Kind,"utf-8",game.Archive,locale)
                        {ChoicePrevious=reference?.Previous,ChoiceLocation=reference==null?null:reference.Group+"/choices/"+reference.Index});}}
                    if(vn)
                    {
                        var match=Regex.Match(content,@"^\s*(?:(?:var\s+)?[\w.$]+\s*=\s*)?([\[{][\s\S]*[\]}])\s*;?\s*$",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
                        if(!match.Success)throw new InvalidDataException("数据包装尚未识别");
                        using var doc=JsonDocument.Parse(match.Groups[1].Value);
                        string Escape(string part)=>part.Replace("~","~0").Replace("/","~1");
                        void Walk(JsonElement value,string at="",int depth=0)
                        {
                            Check();if(depth>48)throw new InvalidDataException("数据层级过深");
                            if(value.ValueKind==JsonValueKind.Array){int i=0;foreach(var child in value.EnumerateArray())Walk(child,at+"/"+i++,depth+1);}
                            else if(value.ValueKind==JsonValueKind.Object)foreach(var prop in value.EnumerateObject())
                            {string pointer=at+"/"+Escape(prop.Name);if(prop.Value.ValueKind==JsonValueKind.String&&prop.Name is "text" or "defaultText" or "message" or "title")Stage(prop.Value.GetString(),pointer,"vnmaker-display-field");else if(prop.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object)Walk(prop.Value,pointer,depth+1);}
                        }
                        Walk(doc.RootElement);Commit();dialogue.VisualNovelMaker(doc.RootElement,Check);continue;
                    }
                    if(tyrano)
                    {
                        bool partial=false;
                        Action? skipped=!game.Candidate&&game.Host=="NW.js"?()=>partial=true:null;
                        foreach(var field in TyranoTextCatalog.Read(content,Check,preserveTyranoWhitespace,skipped))
                            Stage(field.Text,field.Location,field.Kind);
                        Commit();
                        if(partial)issues.Add(new(CatalogIssueKind.Incomplete,name,ScenarioCatalog.Protected));
                        else dialogue.Tyrano(content,Check);
                        continue;
                    }
                    void ReadLines(string[] lines,string prefix)
                    {
                        var paragraph=new List<string>();int lineNo=0,start=0;
                        void Flush(){if(paragraph.Count>0){Stage(string.Join("\n",paragraph),$"line:{start}/paragraph","choicescript-paragraph");foreach(var (line,index) in paragraph.Select((line,index)=>(line,index)))Stage(line,$"line:{start+index}","choicescript-text");paragraph.Clear();}}
                        bool list=false;
                        foreach(string raw in lines)
                        {
                            Check();lineNo++;string line=raw.Trim();
                            if(compiled && list && (line.Length==0 || char.IsWhiteSpace(raw[0])))continue;
                            list=line=="*scene_list" || line=="*stat_chart" || line=="*achievement" || line.StartsWith("*achievement ",StringComparison.Ordinal);
                            if(line.Length==0){Flush();continue;}
                            if(line.StartsWith('*')){Flush();if(Regex.IsMatch(line,@"^\*(?:if|elseif|else|selectable_if)\b",RegexOptions.IgnoreCase)&&line.IndexOf('#') is int at&&at>=0)Stage(line[(at+1)..].Trim(),$"line:{lineNo}/choice","choicescript-choice");continue;}
                            if(line.StartsWith('#')){Flush();Stage(line[1..].Trim(),$"line:{lineNo}/choice","choicescript-choice");}
                            else{if(paragraph.Count==0)start=lineNo;paragraph.Add(line);}
                        }
                        Flush();Commit(prefix);pending.Clear();
                    }
                    if(!compiled){ReadLines(content.Replace("\r\n","\n").Split('\n'),"");continue;}
                    using var book=CompiledBook(content)??throw new InvalidDataException("数据包装尚未识别");
                    int scene=0;
                    foreach(var pair in book.RootElement.EnumerateObject())
                    {
                        Check();string prefix=$"scene:{++scene}/";
                        if(pair.Value.ValueKind!=JsonValueKind.Object || !pair.Value.TryGetProperty("lines",out var array)
                            || array.ValueKind!=JsonValueKind.Array || array.GetArrayLength()>100000)throw new InvalidDataException("数据包装尚未识别");
                        var lines=new List<string>(array.GetArrayLength());
                        foreach(var item in array.EnumerateArray())
                        {
                            Check();
                            if(item.ValueKind!=JsonValueKind.String || item.GetString() is not {} line || line.IndexOfAny(['\r','\n'])>=0)
                                throw new InvalidDataException("数据包装尚未识别");
                            lines.Add(line);
                        }
                        choiceRefs=NovelChoiceReference.Read(string.Join("\n",lines),false,Check,name+"/"+prefix);
                        ReadLines(lines.ToArray(),prefix);
                    }
                }
                catch(Exception e)when(e is IOException or InvalidDataException or JsonException or RegexMatchTimeoutException or System.Text.DecoderFallbackException){issues.Add(new(CatalogIssueKind.Unsupported,name,"此脚本或数据结构尚未完整解析，已保留原文件。"));}
            }
        }
    }
}
