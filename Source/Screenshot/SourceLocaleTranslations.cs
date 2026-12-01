using System.Collections.Concurrent;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// The edition and target stay selected when the player changes languages.
// Keep the ordinary edition cache as the legacy/default view and store exact
// translations by resource locale so that identical spellings can mean different things.
internal sealed class SourceLocaleTranslations
{
    internal sealed record Document(string DefaultLocale,Dictionary<string,Dictionary<string,string>> Locales)
    {
        public Dictionary<string,Dictionary<string,string>> DisplayLocales {get;init;}=new(StringComparer.Ordinal);
    }
    private static readonly ConcurrentDictionary<string,SourceLocaleTranslations> files=new(StringComparer.OrdinalIgnoreCase);
    private readonly string path;
    private readonly object gate=new();
    private readonly Document data;
    private bool dirty;
    private SourceLocaleTranslations(string file)
    {
        path=file;
        data=CatalogPersistence182.Read<Document>(file)??new("",new(StringComparer.Ordinal));
        defaultLocale=data.DefaultLocale;
    }
    private string defaultLocale;
    private string active="";
    internal string Active {get{lock(gate)return active;}}
    internal string First {get{lock(gate)return defaultLocale;}}
    internal static SourceLocaleTranslations For(string exe,ApiSettings settings)=>
        files.GetOrAdd(CatalogTranslationPreparation.PathFor(exe,settings)+".source-locales.json",p=>new(p));
    internal static ApiSettings ForRequest(ApiSettings template,string locale)
    {
        if(locale.Length==0)return template;
        var profile=ApiSettingsSnapshot.Copy(template);
        profile.SourceLanguage=SourceLanguageMode.Auto;
        profile.CustomTranslationPrompt+="\nThe active source language of the game is "+locale+". Interpret ambiguous words in that language and preserve passages already in the target language.";
        return profile;
    }
    internal void Begin(string locale)
    {
        if(locale.Length==0)return;
        lock(gate){active=locale;if(defaultLocale.Length==0){defaultLocale=locale;dirty=true;}}
    }
    // Returns false for the first locale when no localized override exists:
    // the caller can still use old prepared, contextual and manual data.
    internal bool Resolve(string locale,string source,out string text,bool display=false)
    {
        text="";if(locale.Length==0)return false;
        lock(gate)
        {
            if(defaultLocale.Length==0||defaultLocale==locale)return false;
            if((display?data.DisplayLocales:data.Locales).TryGetValue(locale,out var rows)&&rows.TryGetValue(source,out var value))
            {text=value;return true;}
            return true;
        }
    }
    internal bool IsDefault(string locale){lock(gate)return locale.Length==0||defaultLocale.Length==0||locale==defaultLocale;}
    internal void Remember(string locale,string source,string text,bool display=false)
    {
        if(locale.Length==0||text.Length==0)return;
        Begin(locale);
        lock(gate)
        {
            if(defaultLocale==locale)return;
            var tables=display?data.DisplayLocales:data.Locales;
            if(!tables.TryGetValue(locale,out var rows))tables[locale]=rows=new(StringComparer.Ordinal);
            if(rows.GetValueOrDefault(source)==text)return;
            rows[source]=text;dirty=true;
        }
    }
    internal void Apply(string locale,Dictionary<string,string> exact,IReadOnlyDictionary<string,string> manual,bool display=false)
    {
        if(locale.Length==0)return;
        lock(gate)
        {
            if(!IsDefault(locale))exact.Clear();
            if(!IsDefault(locale)&&(display?data.DisplayLocales:data.Locales).TryGetValue(locale,out var rows))
                foreach(var pair in rows)exact[pair.Key]=pair.Value;
            foreach(var pair in manual)exact[pair.Key]=pair.Value;
        }
    }
    internal void Save()
    {
        lock(gate)
        {
            if(!dirty)return;
            TranslationStorage.WriteJson(path,data with{DefaultLocale=defaultLocale},128*1024*1024);
            dirty=false;
        }
    }
}
