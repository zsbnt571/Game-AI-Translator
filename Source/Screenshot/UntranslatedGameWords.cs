using System.Text.Json;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class UntranslatedGameWords
{
    private static readonly Regex Word=new(@"(?<![A-Za-z0-9_])[A-Za-z]+(?![A-Za-z0-9_])",RegexOptions.Compiled|RegexOptions.CultureInvariant);

    internal static HashSet<string> Exclusions(TranslationWorkspaceStore store,TranslationWorkspaceStore.Document document,
        GameCharacterProfiles profiles,RpgTextCatalogResult? catalog)
    {
        var names=GameCharacterMentions.PersonNames(store,document).ToHashSet(StringComparer.Ordinal);
        names.UnionWith(document.NameDecisions.Keys);
        names.UnionWith(document.NameKinds.Keys);
        names.UnionWith(document.LocalizedNames.Keys);
        names.UnionWith(GameTerminology.For(store).RecognizedPeople());
        foreach(var item in profiles.Snapshot())names.UnionWith(item.DisplayNames??[item.DisplayName]);
        if(catalog!=null)
        {
            foreach(var roster in CharacterCatalogRoster.Read(catalog).Values)names.UnionWith(roster);
            foreach(var binding in catalog.CharacterBindings.Values)names.Add(binding.DisplayName);
            if(catalog.FixedActorNames is {} actors)names.UnionWith(actors.Values);
        }
        foreach(var term in document.Terms)
            if(term.Key==term.Value || document.TermRules.GetValueOrDefault(term.Key)?.Scope=="literal")names.Add(term.Key);
        // A token inside a protected multi-word name must not be retranslated on its own.
        var parts=names.SelectMany(n=>Word.Matches(n).Select(m=>m.Value)).ToArray();names.UnionWith(parts);
        return names;
    }

    private static readonly Regex ProtectedField=new(@"\[[^\]\r\n]{1,240}\]|\{[^{}\r\n]{1,240}\}|<[^<>\r\n]{1,240}>",
        RegexOptions.Compiled|RegexOptions.CultureInvariant);

    // Confirm a retained heading only when a peer has the identical description
    // on both sides and both headings are independently attested in this edition.
    internal static bool IncompleteHeading(string source,string target,Func<string,string?> read,
        IReadOnlySet<string>? excluded,Func<string,IEnumerable<string>> siblings,Func<string,string,bool> attestedPrefix)
    {
        int split=source.IndexOf('\n');
        if(split is <3 or >24 || source.Length>240 || target.Length>480 || !target.StartsWith(source[..(split+1)],StringComparison.Ordinal))return false;
        string heading=source[..split],body=source[(split+1)..],rendered=target[(split+1)..];
        if(!heading.All(char.IsLetter) || excluded?.Contains(heading)==true || body.Length<8 || rendered.Length<3 || body==rendered
            || body.Any(char.IsControl) || rendered.Any(char.IsControl) || ProtectedField.IsMatch(body) || ProtectedField.IsMatch(rendered)
            || !References(source,read,excluded,target).TryGetValue(heading,out var known)
            || !attestedPrefix(heading,known))return false;
        foreach(string peer in siblings(body))
        {
            if(peer==heading || !peer.All(char.IsLetter) || excluded?.Contains(peer)==true)continue;
            if(read(peer) is {Length:>0 and <=100} label && label!=peer && label!=known && !label.Any(char.IsControl)
                && read(peer+"\n"+body)==label+"\n"+rendered && attestedPrefix(peer,label))return true;
        }
        return false;
    }

    internal static bool IncompletePairedLabel(string source,string target,Func<string,string?> read,IReadOnlySet<string>? excluded,
        Func<string,string,bool>? attestedPrefix=null)
    {
        if(source.Length>100 || target.Length>200 || !source.Contains('/') || !target.Contains('/'))return false;
        var words=source.Split('/');
        var shown=target.Split('/');
        if(words.Length!=2 || shown.Length!=2 || words[0]==words[1])return false;
        bool retained=false,translated=false;
        for(int i=0;i<2;i++)
        {
            var word=words[i].Trim();
            if(word.Length<2 || !word.All(char.IsLetter) || excluded?.Contains(word)==true)return false;
            var known=read(word);
            var part=shown[i].Trim();
            if(string.IsNullOrWhiteSpace(known))
            {
                if(part.Length<1 || part==word || attestedPrefix?.Invoke(word,part)!=true)return false;
                translated=true;
                continue;
            }
            if(known==word)return false;
            if(part==known)translated=true;
            else if(part==word)retained=true;
            else return false;
        }
        return translated && retained;
    }

    internal static Dictionary<string,string> References(string source,Func<string,string?> read,
        IReadOnlySet<string>? excluded=null,string? translated=null)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        if(source.Length is 0 or >6000 || translated!=null&&!translated.Any(char.IsAsciiLetter))return result;
        HashSet<string>? retained=translated==null?null:Word.Matches(ProtectedField.Replace(translated," ")).Select(m=>m.Value).ToHashSet(StringComparer.Ordinal);
        foreach(Match match in Word.Matches(ProtectedField.Replace(source," ")))
        {
            string w=match.Value;
            if(w==source || result.ContainsKey(w) || excluded?.Contains(w)==true || retained!=null&&!retained.Contains(w))continue;
            var reference=read(w);
            if(string.IsNullOrWhiteSpace(reference)||reference.Length>100||reference.Any(char.IsControl)||reference==w)continue;
            if(translated!=null && (translated.Contains(reference,StringComparison.Ordinal)||Word.Matches(reference).Any(t=>t.Value==w)))continue;
            result[w]=reference;
        }
        return result;
    }

    internal static ApiSettings WithReferences(ApiSettings settings,IReadOnlyDictionary<string,string> references)
    {
        if(references.Count==0)return settings;
        var copy=ApiSettingsSnapshot.Copy(settings);
        copy.CustomTranslationPrompt+="\nThese standalone words have translations in this game's current target-language dictionary. Translate them naturally in context, allowing inflection and rewording. Reference data: "+JsonSerializer.Serialize(references,TranslationLanguageSpans.MessageJson);
        return copy;
    }
}
