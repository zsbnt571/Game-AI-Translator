using System.Text.Json;
using System.Text.RegularExpressions;
namespace ScreenshotTranslationUiTester;

internal static class GameBrandNames
{
    internal const string Group = "平台、品牌名，默认保持原文";
    internal const string Defaults = "Discord, Patreon, Steam, itch.io, Twitter, X, YouTube, Twitch, Reddit, Ko-fi, SubscribeStar, Fanbox, Fantia, DLsite, Gumroad, Boosty, Instagram, TikTok, Bluesky, Pixiv, Facebook, Game Jolt, GOG, Bandcamp, Kickstarter";
    private sealed record Preferences(string[] Names,Dictionary<string,string[]> Exceptions);
    private static readonly object Gate=new();
    private static string file="";
    private static Preferences preferences=new([],new());
    private static Regex pattern=new("(?!)");
    private static string[] Words(string value)=>value.Split([',','，','\n','\r'],StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    private static void Apply(Preferences data)
    {
        if(data.Names.Length>1000 || data.Names.Any(n=>n.Length is 0 or >100))throw new InvalidDataException("保持原文名单过长。");
        var alternatives=data.Names.OrderByDescending(s=>s.Length).Select(Regex.Escape);
        pattern=new(data.Names.Length==0?"(?!)":@"(?<![A-Za-z0-9_])(?:"+string.Join("|",alternatives)+@")(?![A-Za-z0-9_])",
            RegexOptions.CultureInvariant|RegexOptions.IgnoreCase,TimeSpan.FromMilliseconds(150));
        preferences=data;
    }
    private static void Load()
    {
        string path=Path.Combine(AppDataPaths.Root,"translation-brand-names.json");
        if(path==file)return;
        var data=File.Exists(path)?JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path)):null;
        Apply(data??new(Words(Defaults),new()));file=path;
    }
    private static void Save(Preferences next)
    {
        var previous=preferences;
        Apply(next);
        string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{Directory.CreateDirectory(AppDataPaths.Root);File.WriteAllText(tmp,JsonSerializer.Serialize(next));File.Move(tmp,file,true);}
        catch{Apply(previous);throw;}
        finally{if(File.Exists(tmp))File.Delete(tmp);}
    }
    internal static string List(){lock(Gate){Load();return string.Join(", ",preferences.Names);}}
    internal static void SetList(string value){lock(Gate){Load();Save(preferences with{Names=Words(value)});}}
    internal static bool Whole(string source){lock(Gate){Load();return preferences.Names.Contains(source.Trim(),StringComparer.OrdinalIgnoreCase);}}
    internal static bool Keep(string source,ApiSettings settings)
    {
        lock(Gate){Load();return Whole(source)&&!(preferences.Exceptions.GetValueOrDefault(settings.TranslationEditionId)?.Contains(source,StringComparer.Ordinal)==true);}
    }
    internal static string[] AllowSelected(ApiSettings settings,string[] selected)
    {
        lock(Gate)
        {
            Load();var add=selected.Where(s=>Keep(s,settings)).Distinct().ToArray();if(add.Length==0)return [];
            if(string.IsNullOrEmpty(settings.TranslationEditionId))throw new InvalidOperationException("请先选择当前译文文本。");
            SetExceptions(settings.TranslationEditionId,add,true);return add;
        }
    }
    internal static void SetExceptions(string id,string[] values,bool allow)
    {
        if(values.Length==0)return;
        lock(Gate){Load();var copy=new Dictionary<string,string[]>(preferences.Exceptions);
            string[] previous=copy.GetValueOrDefault(id)??[];copy[id]=(allow?previous.Union(values):previous.Except(values)).ToArray();
            Save(preferences with{Exceptions=copy});}
    }
    internal static bool NeedsRestoration(string source,string value,ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        if (Whole(source)) return Keep(source,settings) && value != source;
        var expected=new List<string>();
        Protect(GameTranslationLiterals.Syntax(source,syntax).Text, token=>{expected.Add(token);return token;});
        string visible=GameTranslationLiterals.Visible(value,syntax);
        return expected.GroupBy(s=>s,StringComparer.OrdinalIgnoreCase).Any(group =>
            Regex.Matches(visible,@"(?<![A-Za-z0-9_])"+Regex.Escape(group.Key)+@"(?![A-Za-z0-9_])",
                RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Count < group.Count());
    }
    internal const string RestoreReason="平台、品牌名保持原文";
    // Use a proposed translation solely to locate old brand spellings. Keep every
    // other character from the saved sentence, including formatting and spaces.
    internal static bool TryRestoreOnly(string source,string baseline,string proposal,ApiSettings settings,EmbeddedTextSyntax syntax,out string restored,Func<string,string?>? knownAlias=null)
    {
        restored=baseline;
        if(Whole(source)) {if(!Keep(source,settings))return false;restored=source;return true;}
        if(NeedsRestoration(source,proposal,settings,syntax))return false;
        var brands=new List<string>();
        Protect(GameTranslationLiterals.Syntax(source,syntax).Text,brand=>{brands.Add(brand);return brand;});
        if(brands.Count==0||brands.Count>24)return false;
        var alternatives=string.Join("|",brands.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(b=>b.Length).Select(Regex.Escape));
        var hits=Regex.Matches(proposal,@"(?<![A-Za-z0-9_])(?:"+alternatives+@")(?![A-Za-z0-9_])",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(hits.Count!=brands.Count)return false;
        static string Context(string part)=>Regex.Replace(Regex.Escape(part),@"(?:\\ )+",@"\s*");
        var parts=new System.Text.StringBuilder(@"\A");int last=0;
        foreach(Match hit in hits)
        {
            parts.Append(Context(proposal[last..hit.Index]));
            parts.Append(@"(?<brand>[\p{L}\p{M}\p{Nd}_.·・-]{1,50}?)");
            last=hit.Index+hit.Length;
        }
        parts.Append(Context(proposal[last..])).Append(@"\z");
        Match old;
        try {old=Regex.Match(baseline,parts.ToString(),RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));}
        catch(RegexMatchTimeoutException){return false;}
        if(!old.Success)
        {
            // If the provider reworded the sentence, discard that wording. A saved
            // full brand alias can still locate the original span unambiguously.
            string replacement=baseline;
            foreach(var group in brands.GroupBy(name=>name,StringComparer.OrdinalIgnoreCase))
            {
                string brand=group.Key;
                var aliases=Aliases(brand,knownAlias).Where(alias=>alias.Length>1).OrderByDescending(alias=>alias.Length).ToArray();
                if(aliases.Length==0)return false;
                string pattern=string.Join("|",aliases.Select(alias=>
                    (char.IsAsciiLetterOrDigit(alias[0])?@"(?<![A-Za-z0-9_])":"")+Regex.Escape(alias)+
                    (char.IsAsciiLetterOrDigit(alias[^1])?@"(?![A-Za-z0-9_])":"")));
                var matches=Regex.Matches(replacement,pattern,RegexOptions.CultureInvariant);
                string visible=GameTranslationLiterals.Visible(replacement,syntax);
                if(matches.Count!=group.Count()||Regex.Matches(visible,pattern).Count!=matches.Count)return false;
                foreach(Match match in matches.Reverse())replacement=replacement.Remove(match.Index,match.Length).Insert(match.Index,brand);
            }
            if(NeedsRestoration(source,replacement,settings,syntax)||!TranslationWorkspaceStore.Valid(source,replacement,syntax))return false;
            restored=replacement;
            return true;
        }
        var text=new System.Text.StringBuilder(baseline);
        for(int i=hits.Count-1;i>=0;i--)
        {
            var span=old.Groups["brand"].Captures[i];
            string brand=hits[i].Value;
            // The context pins the location. Independently verify the old span so a
            // proposal that swallowed an ordinary word cannot shorten the baseline.
            bool known=span.Value.Equals(brand,StringComparison.OrdinalIgnoreCase) || Aliases(brand,knownAlias).Contains(span.Value,StringComparer.Ordinal);
            if(!known)return false;
            text.Remove(span.Index,span.Length).Insert(span.Index,brand);
        }
        restored=text.ToString();
        return !NeedsRestoration(source,restored,settings,syntax);
    }
    private static IEnumerable<string> Aliases(string brand,Func<string,string?>? lookup)
    {
        if(lookup?.Invoke(brand) is {Length:>0} value)yield return value;
        if(brand.Equals("Reddit",StringComparison.OrdinalIgnoreCase))
            foreach(string spelling in new[]{"红迪网","红迪","紅迪網","紅迪"})yield return spelling;
    }
    // A spelling shared by a platform and an ordinary English word needs context
    // in dialogue. Standalone labels always honour the user's keep list.
    private static bool PlatformUse(Match match, string text)
    {
        // Protected placeholders are syntax, even when their spelling is on a custom list.
        int opening=text.LastIndexOf('⟦',match.Index);
        if(opening>=0 && opening>text.LastIndexOf('⟧',match.Index))return false;
        string name=match.Value.ToLowerInvariant();
        if(name is not ("twitch" or "steam" or "discord" or "x")) return true;
        if(text.Trim().Equals(match.Value,StringComparison.Ordinal)) return true;
        string left=text[Math.Max(0,match.Index-72)..match.Index];
        string right=text.Substring(match.Index+match.Length, Math.Min(72,text.Length-match.Index-match.Length));
        left=Regex.Replace(left,@"⟦RPG\d+⟧"," ");right=Regex.Replace(right,@"⟦RPG\d+⟧"," ");
        const RegexOptions flags=RegexOptions.IgnoreCase|RegexOptions.CultureInvariant;
        if (Regex.IsMatch(left, @"(?:https?://(?:www\.)?|\b(?:on|via|through|follow|join(?:ed)?|wishlist|visit|stream(?:ing)?|posted|download|open)\s+(?:(?:the|my|our|their|official|game['’]s)\s+){0,2})$",flags) ||
            Regex.IsMatch(right, @"^(?:\.(?:com|tv|gg)\b|\s+(?:server|channel|profile|account|community|link|store|page|wishlist|client|deck|platform|stream|handle|forum|achievements?|friends|library)\b)",flags)) return true;
        if (name=="x")
            return Regex.IsMatch(left,@"\b(?:Twitter\s*[/（(]|follow\s+(?:us|me)\s+on\s*)$",flags) ||
                Regex.IsMatch(right,@"^\s*[/（(]\s*Twitter\b",flags);
        return Regex.IsMatch(left,@"(?:关注|關注|加入|购买|購買|在|配信|公式|auf|sur|sobre|через)\s*$",flags) ||
            Regex.IsMatch(right,@"^(?:平台|商店|社群|群组|群組|服务器|伺服器|チャンネル|ストア|에서|で|にて)",flags);
    }
    internal static string Protect(string text,Func<string,string> mark)
    {
        Regex matcher;lock(Gate){Load();matcher=pattern;}
        return matcher.Replace(text,m=>PlatformUse(m,text)?mark(m.Value):m.Value);
    }
}
