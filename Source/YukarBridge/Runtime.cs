using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using HarmonyLib;

namespace FusionYukar;
internal static class Runtime
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance;
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer{MaxJsonLength=32*1024*1024,RecursionLimit=32};
    static readonly Fusion.Display.DisplayFields Fields=new Fusion.Display.DisplayFields();
    static string FieldWord(string key)=>Cache.TryGetValue(key,out var text)?text:null;
    static readonly Dictionary<string,string> Cache=new Dictionary<string,string>(StringComparer.Ordinal);
    static readonly HashSet<string> Queued=new HashSet<string>(StringComparer.Ordinal),Outputs=new HashSet<string>(StringComparer.Ordinal);
    static readonly HashSet<string> AppliedSources=new HashSet<string>(StringComparer.Ordinal);
    static readonly Queue<string> Queue=new Queue<string>();
    static readonly object Gate=new object();
    static string folder,secret;static bool enabled,adoptable,stopped;static int epoch=1,lastId;static long lastTick,drawReplacements,measureReplacements,formattedReplacements;
    static readonly Dictionary<string,long> Retry=new Dictionary<string,long>();
    static object gameMain;static readonly GameData Data=new GameData();
    static readonly List<string> Hooks=new List<string>();
    static bool testMuted,restoreFence;
    static long lastDrawProbe;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string,OriginalText> formattedOrigins=new System.Runtime.CompilerServices.ConditionalWeakTable<string,OriginalText>();
    sealed class OriginalText { internal string Value; }
    static void StopTranslation()
    {
        enabled=false;adoptable=false;Characters.Stop();epoch++;Queue.Clear();Queued.Clear();
    }
    static void CheckRestoreIntent()
    {
        if(folder==null)return;
        try
        {
            var marker=Read("restore-intent.json",2048);
            if(marker==null||Get(marker,"secret")!=secret||!Guid.TryParseExact(Get(marker,"token"),"N",out _))return;
            if(!restoreFence)StopTranslation();
            restoreFence=true;
            File.Delete(Path.Combine(folder,"restore-intent.json"));
        }
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    static string BeforeDraw(string text)
    {
        long now=Stopwatch.GetTimestamp();
        if(lastDrawProbe==0||now-lastDrawProbe>Stopwatch.Frequency/60){lastDrawProbe=now;CheckRestoreIntent();}
        return !enabled&&text!=null&&formattedOrigins.TryGetValue(text,out var source)?source.Value:text;
    }
    internal static bool Enabled=>enabled;
    internal static object Field(object value,string name)=>value?.GetType().GetField(name,All)?.GetValue(value);
    internal static void Start(string player)
    {
        folder=Environment.GetEnvironmentVariable("FUSION_YUKAR_SESSION");secret=Environment.GetEnvironmentVariable("FUSION_YUKAR_SECRET");
        if(!Path.IsPathRooted(folder??"")||!Regex.IsMatch(secret??"","^[A-Fa-f0-9]{64}$"))throw new InvalidOperationException("Invalid session.");
        enabled=Environment.GetEnvironmentVariable("FUSION_YUKAR_START")=="1";
        testMuted=TestEnvironment.Active;
        var seed=Read("startup.json",32*1024*1024);
        if(seed!=null&&Get(seed,"secret")==secret&&seed.TryGetValue("entries",out object entries)&&entries is Dictionary<string,object> values)
            foreach(var item in values.Take(100000))if(item.Value is string value&&Compatible(item.Key,value)){Cache[item.Key]=value;Outputs.Add(value);}
        adoptable=enabled;
        var engine=Assembly.LoadFrom(Path.Combine(Path.GetDirectoryName(player),"bakinengine.dll"));
        var type=engine.GetType("Yukar.Engine.GameMain",true);
        var update=type.GetMethod("update",All,null,new[]{typeof(float)},null);
        if(update==null||type.GetField("data",All)==null)throw new InvalidOperationException("Player update/data contract is unsupported.");
        var harmony=new Harmony("local.fusion.yukar.143");Patch(harmony,update,nameof(Update));
        foreach(var t in engine.GetTypes().Where(t=>t.FullName=="Yukar.Engine.Graphics"||t.FullName=="Yukar.Engine.GraphicsCore"))
            foreach(var m in t.GetMethods(All).Where(m=>(m.Name.StartsWith("DrawString",StringComparison.Ordinal)||m.Name=="MeasureString")&&m.GetParameters().Length>1&&m.GetParameters()[1].ParameterType==typeof(string)&&m.GetParameters().Count(p=>p.ParameterType==typeof(string))==1))
                Patch(harmony,m,nameof(TextArguments));
        // The message renderer measures through TextDrawer directly, which
        // bypasses Graphics.MeasureString on current native Bakin versions.
        // Scope this optional hook to active character entries only.
        try{foreach(var m in engine.GetType("Yukar.Engine.TextDrawer",false)?.GetMethods(All).Where(m=>(m.Name.StartsWith("DrawString",StringComparison.Ordinal)||m.Name=="MeasureString")&&m.GetParameters().Length>1&&m.GetParameters()[1].ParameterType==typeof(string)&&m.GetParameters().Count(p=>p.ParameterType==typeof(string))==1)??Enumerable.Empty<MethodInfo>())Patch(harmony,m,nameof(CharacterTextArguments));}catch{}
        // Optional font support must never prevent normal game translation.
        Fonts.Initialize(engine,harmony);
        Characters.Initialize(engine,harmony);
        // Translate a complete message before the engine splits it into glyphs.
        foreach(var m in type.GetMethods(All).Where(m=>m.Name=="replaceForFormat"&&m.ReturnType==typeof(string)))
            Patch(harmony,m,null,nameof(Formatted));
        if(testMuted)
        {
            var plays=engine.GetTypes().Where(t=>t.FullName=="Yukar.Engine.Audio"||t.FullName=="Yukar.Engine.AudioCore").SelectMany(t=>t.GetMethods(All)).Where(m=>m.Name.StartsWith("Play",StringComparison.Ordinal)&&m.ReturnType==typeof(void)).ToArray();
            if(plays.Length==0)throw new InvalidOperationException("Silent test audio hook unavailable.");
            foreach(var m in plays)Patch(harmony,m,nameof(SilentPlay));
        }
        Write("hello.json",new{secret,protocol=143,engine="yukar",pid=Process.GetCurrentProcess().Id,supervisor=Environment.GetEnvironmentVariable("FUSION_YUKAR_SUPERVISOR"),player,hooks=Hooks.ToArray(),testMuted});
    }
    static void Patch(Harmony h,MethodInfo method,string prefix,string postfix=null)
    {
        try{h.Patch(method,prefix==null?null:new HarmonyMethod(typeof(Runtime).GetMethod(prefix,All)),postfix==null?null:new HarmonyMethod(typeof(Runtime).GetMethod(postfix,All)));}
        catch(Exception e){throw new InvalidOperationException("Hook failed: "+method.DeclaringType.FullName+"."+method.Name,e);}
        Hooks.Add(method.DeclaringType.FullName+"."+method.Name);
    }
    static bool SilentPlay()=>false;
    static void TextArguments(MethodBase __originalMethod,ref string __1)
    {lock(Gate){__1=BeforeDraw(__1);string route=__originalMethod.Name=="MeasureString"?"measure":"draw";__1=Characters.Render(__1,route,out var role)?role:Translate(__1,route);}}
    static void CharacterTextArguments(MethodBase __originalMethod,ref string __1)
    {lock(Gate){__1=BeforeDraw(__1);if(Characters.Render(__1,__originalMethod.Name=="MeasureString"?"measure":"draw",out var role))__1=role;}}
    static void Formatted(object __instance,string __0,ref string __result)
    {
        lock(Gate)
        {
            string original=__result;string translated=Translate(original,"format");
            if(translated!=original)
            {
                __result=new string(translated.ToCharArray());
                formattedOrigins.Add(__result,new OriginalText{Value=original});
            }
            Characters.Formatted(__instance,__0,original,__result);
        }
    }
    static string Translate(string source,string route)=>Ordinary(source,route,false);
    internal static string Ordinary(string source,string route,bool delay)
    {
        if(!enabled||!Valid(source)||Outputs.Contains(source))return source;
        if(Cache.TryGetValue(source,out string value)||(!delay&&Fields.TryRender(source,FieldWord,out value)&&Compatible(source,value))){AppliedSources.Add(source);if(route=="draw")drawReplacements++;else if(route=="measure")measureReplacements++;else formattedReplacements++;return value;}
        if(delay)return source;
        if(Queue.Count<4096&&Queued.Count<100000&&(!Retry.TryGetValue(source,out long until)||Stopwatch.GetTimestamp()>=until)&&Queued.Add(source))Queue.Enqueue(source);
        return source;
    }
    static readonly Regex Controls=new Regex(TextCodes.Pattern+@"|\{[^{}\r\n]+\}|<[^<>\r\n]+>",RegexOptions.Compiled);
    static bool Valid(string s)=>!string.IsNullOrWhiteSpace(s)&&s.Length>1&&s.Length<=6000&&s.IndexOf('\0')<0&&Controls.Replace(s,"").Any(char.IsLetter);
    static string[] Tokens(string s)=>Controls.Matches(s).Cast<Match>().Select(m=>m.Value).ToArray();
    static bool Compatible(string s,string t)=>Valid(s)&&!string.IsNullOrWhiteSpace(t)&&t.Length<=12000&&t.IndexOf('\0')<0&&!t.Contains("⟦")&&Tokens(s).SequenceEqual(Tokens(t));
    static void Update(object __instance,ref float __0)
    {
        if(testMuted)System.Threading.Thread.Sleep(25);
        lock(Gate)
        {
            if(stopped)return;
            gameMain=__instance;CheckRestoreIntent();
            long now=Stopwatch.GetTimestamp();if((now-lastTick)*1000/Stopwatch.Frequency<50)return;lastTick=now;
            try
            {
                if(File.Exists(Path.Combine(folder,"stop"))&&File.ReadAllText(Path.Combine(folder,"stop"))==secret){enabled=false;Characters.Stop();Fonts.Stop();Data.Stop();gameMain=null;stopped=true;return;}
                var q=Read("request.json",262144);
                if(q!=null&&Get(q,"secret")==secret)
                {
                    int id=Convert.ToInt32(q["id"]);
                    if(id>lastId)
                    {
                        lastId=id;object result;
                        try{result=Command(q);Write("response-"+id+".json",new{id,secret,ok=true,result});}
                        catch(Exception e){Write("response-"+id+".json",new{id,secret,ok=false,error=(e.InnerException??e).Message});}
                    }
                }
                // Process disable before touching game data or enforcing locks.
                // Sync also gates the provider, so translation-only frames do
                // not traverse the modification data object.
                Data.Sync(()=>Field(gameMain,"data"));Data.Tick();
            }catch(Exception e){try{File.WriteAllText(Path.Combine(folder,"runtime-error.txt"),e.ToString());}catch{}}
        }
    }
    static object Status()=>new{enabled,epoch,fieldFormats=true,numericFieldsOnly=true,applied=AppliedSources.Count,drawReplacements,measureReplacements,formattedReplacements,live=enabled&&gameMain!=null?1:0,hooked=true,characterRuntimeContract=Characters.Negotiated?Characters.Contract:null};
    static object Command(Dictionary<string,object> q)
    {
        string op=Get(q,"op");if(op.StartsWith("data",StringComparison.Ordinal))return Data.Command(q,()=>Field(gameMain,"data"));
        if(op=="fontPreferences"||op=="fontState")return Fonts.Command(q);
        if(op=="translationStatus")return Status();
        if(op=="translationDisable")
        {
            if(!restoreFence)StopTranslation();
            restoreFence=false;return Status();
        }
        if(restoreFence&&(op=="translationPrepare"||op=="translationApply"||op=="translationEnable"))return Status();
        if(op=="translationPrepare")
        {
            Fields.Clear();Characters.Prepare(q);
            if(q.TryGetValue("preserveStartup",out var preserve)&&Equals(preserve,true)&&adoptable&&enabled){adoptable=false;return Status();}
            enabled=false;adoptable=false;epoch++;Cache.Clear();Outputs.Clear();Queue.Clear();Queued.Clear();Retry.Clear();AppliedSources.Clear();drawReplacements=measureReplacements=formattedReplacements=0;return Status();
        }
        if(op=="translationEnable"||op=="translationPoll")Fields.Configure(q);
        if(op=="translationEnable"){enabled=true;return Status();}
        if(op=="translationPoll"){var texts=new List<string>();while(enabled&&Queue.Count>0&&texts.Count<8)texts.Add(Queue.Dequeue());var result=new Dictionary<string,object>{{"enabled",enabled},{"epoch",epoch},{"applied",AppliedSources.Count},{"drawReplacements",drawReplacements},{"measureReplacements",measureReplacements},{"formattedReplacements",formattedReplacements},{"texts",texts}};Characters.Poll(q,result);return result;}
        if(op=="translationRetry"){
            if(Convert.ToInt32(q["epoch"])==epoch){string s=Get(q,"source");Queued.Remove(s);if(Retry.Count<4096)Retry[s]=Stopwatch.GetTimestamp()+30*Stopwatch.Frequency;}return new{accepted=0};}
        if(op=="translationApply")
        {
            int accepted=0;if(Convert.ToInt32(q["epoch"])==epoch&&(enabled||q.TryGetValue("prime",out var prime)&&Equals(prime,true))&&q.TryGetValue("entries",out var items)&&items is object[] list)
                foreach(var item in list.Take(256).OfType<Dictionary<string,object>>())
                {string s=Get(item,"source"),t=Get(item,"text");if(Compatible(s,t)&&(Cache.ContainsKey(s)||Cache.Count<100000)){Cache[s]=t;Outputs.Add(t);Queued.Remove(s);Retry.Remove(s);accepted++;}}
            return new{accepted};
        }
        throw new InvalidOperationException("Unsupported request.");
    }
    internal static string Get(Dictionary<string,object> q,string key)=>q.TryGetValue(key,out var value)&&value is string s?s:"";
    static Dictionary<string,object> Read(string name,int max)
    {
        string p=Path.Combine(folder,name);
        try
        {
            if(!File.Exists(p)||(File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)return null;
            // The host publishes by replacing the whole file. A pending replace
            // must not block the update loop or pollute the runtime error log.
            using(var input=new FileStream(p,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if(input.Length>max)return null;
                using(var reader=new StreamReader(input,Encoding.UTF8))
                    return Json.DeserializeObject(reader.ReadToEnd()) as Dictionary<string,object>;
            }
        }
        catch(IOException){return null;}
    }
    static void Write(string name,object value)
    {string p=Path.Combine(folder,name),s=Json.Serialize(value);if(Encoding.UTF8.GetByteCount(s)>1048576)throw new IOException("Reply too large.");string t=p+".tmp";File.WriteAllText(t,s,new UTF8Encoding(false));if(File.Exists(p))File.Delete(p);File.Move(t,p);}
}
