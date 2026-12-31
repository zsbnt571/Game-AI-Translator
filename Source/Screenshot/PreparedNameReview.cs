using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// A positive review already has durable evidence in the glossary. An explicit
// empty verdict used to be indistinguishable from "never asked". Store only
// fingerprints, scoped to this game's prepared cache, never text or credentials.
internal static class PreparedNameReview
{
    // A mixed review can contain a positive page and several unrelated empty
    // pages. The complete review must still run if one page was inconclusive.
    // Reuse only the exact, successful [] pages of the glossary query itself.
    // Voting, disambiguation, discovery and ordinary text never use this path.
    internal sealed class EmptyPages(string preparedPath,EmbeddedTextSyntax syntax,string? title,string locale)
    {
        private const int Limit=128;
        private readonly string file=preparedPath+".name-pages-v1";
        private string[]? stamps;
        internal async Task<string> Request(string payload,ApiSettings request,TranslationWorkspaceStore.Document document,
            Func<string,ApiSettings,CancellationToken,Task<string>> send,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var key=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {
                Contract="empty-glossary-page/1",syntax,title,locale,payload,
                request.RequestKind,request.Model,request.TranslationProviderKind,request.TargetLanguage,
                request.TranslationStyle,request.CustomTranslationPrompt,request.TranslationEditionId,
                request.PreserveVariables,request.PreserveNumbers,request.PreserveIdentifiers,
                Source=TranslationLanguagePolicy.Identity(request),Presets=TranslationLibrary.PresetIdentity(request),
                Parameters=ChatRequestParameters.IdentitySuffix(request),Endpoint=RpgTranslationCache.Endpoint(request.ApiUrl),
                document.Terms,document.TermRules,document.NameKinds,document.Manual,document.RemovedNames,
                document.OriginalPeople,document.ManualSourceLocale
            })));
            // The outer per-catalogue gate owns both review passes.
            stamps??=Read(file,Limit);
            if(stamps.Contains(key,StringComparer.Ordinal))return "[]";
            string answer=await send(payload,request,token);
            token.ThrowIfCancellationRequested();
            var value=answer.Trim();
            if(value.Length>=2&&value[0]=='['&&value[^1]==']'&&value.AsSpan(1,value.Length-2).Trim().IsEmpty)
            {
                stamps=stamps.TakeLast(Limit-1).Append(key).ToArray();
                try {TranslationStorage.WriteBytes(file,Encoding.ASCII.GetBytes(string.Join("\n",stamps)),cancellation:token);}
                catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
                {AppLog.Write("translation","name-page-cache write unavailable "+ex.GetType().Name);}
            }
            return answer;
        }
    }

    internal static async Task<List<CatalogueNameReview.Spellings>> Run(string preparedPath,
        string[] sources,CatalogTextOrigin[] origins,IReadOnlyDictionary<string,string> previous,
        TranslationWorkspaceStore.Document document,ApiSettings settings,
        Func<string,ApiSettings,CancellationToken,Task<string>> translate,CancellationToken token,
        IReadOnlySet<string> ignored,EmbeddedTextSyntax syntax,string? title,string locale,EmptyPages? pages=null)
    {
        token.ThrowIfCancellationRequested();
        if(FreeTranslationProfiles.IsFree(settings.TranslationProviderKind))return [];
        var file=preparedPath+".name-review-v1";
        string stamp=Fingerprint();
        var receipts=Read(file);
        if(receipts.Contains(stamp,StringComparer.Ordinal))return [];
        bool asked=false,conclusive=true;
        async Task<string> Check(string payload,ApiSettings request,CancellationToken ct)
        {
            var answer=await TranslationFlightPool.Shared.Request(translate,payload,request,ct);
            asked=true;
            // A literal suggestion is only a candidate. The catalogue still
            // checks independent occurrences and reviews eligible terms. If it
            // rejects all of them, remember the completed negative decision.
            conclusive&=VerifiedAnswer(payload,request.RequestKind,answer);
            return answer;
        }
        var reviewed=await CatalogueNameReview.Review(sources,origins,previous,document.Terms,settings,
            Check,token,ignored,syntax:syntax,gameTitle:title,types:document.NameKinds,pages:pages,reviewDocument:document);
        token.ThrowIfCancellationRequested();
        if(asked&&conclusive&&reviewed.Count==0)
        {
            // One preparation at a time owns this path. Keep the latest few
            // selections with fixed length so scoped jobs cannot grow it forever.
            try {TranslationStorage.WriteBytes(file,Encoding.ASCII.GetBytes(string.Join("\n",receipts.TakeLast(15).Append(stamp))),cancellation:token);}
            catch(Exception ex)when(ex is IOException or UnauthorizedAccessException)
            {AppLog.Write("translation","name-review-cache write unavailable "+ex.GetType().Name);}
        }
        return reviewed;

        string Fingerprint()
        {
            using var hash=SHA256.Create();
            using(var stream=new CryptoStream(Stream.Null,hash,CryptoStreamMode.Write))
            using(var writer=new BinaryWriter(stream,Encoding.UTF8))
            {
                writer.Write("catalogue-names/1");
                writer.Write((int)syntax);
                writer.Write(title??"");
                writer.Write(locale??"");
                writer.Write(JsonSerializer.Serialize(new {
                    settings.Model,settings.TranslationProviderKind,settings.TargetLanguage,settings.TranslationStyle,
                    settings.CustomTranslationPrompt,settings.TranslationEditionId,settings.PreserveVariables,
                    settings.PreserveNumbers,settings.PreserveIdentifiers,
                    Source=TranslationLanguagePolicy.Identity(settings),Presets=TranslationLibrary.PresetIdentity(settings),
                    Parameters=ChatRequestParameters.IdentitySuffix(settings),Endpoint=RpgTranslationCache.Endpoint(settings.ApiUrl),
                    document.Terms,document.TermRules,document.NameKinds,document.Manual,document.RemovedNames,
                    document.OriginalPeople,document.ManualSourceLocale,Ignored=ignored.Order(StringComparer.Ordinal)
                }));
                // Newly generated translations are outputs of this preparation.
                // They must not invalidate its own receipt. Authored evidence,
                // including a changed speaker or field for the same words, does.
                writer.Write(sources.Length);
                foreach(string s in sources){token.ThrowIfCancellationRequested();writer.Write(s);}
                writer.Write(origins.Length);
                foreach(var e in origins)
                {
                    token.ThrowIfCancellationRequested();
                    writer.Write(e.Text);writer.Write(e.Kind);writer.Write(e.File);
                    writer.Write(e.Location);writer.Write(e.Context);writer.Write(e.Language);
                }
            }
            return Convert.ToHexString(hash.Hash!);
        }
    }

    private static bool VerifiedAnswer(string payload,TranslationRequestKind kind,string answer)
    {
        var value=answer.Trim();
        if(value.Length<2||value[0]!='['||value[^1]!=']')return false;
        if(value.AsSpan(1,value.Length-2).Trim().IsEmpty)return true;
        // Non-empty glossary decisions, invented spellings, translations,
        // partial output and explanations must never disable a future review.
        if(kind!=TranslationRequestKind.GameNameDiscovery||value.Length>16384)return false;
        try
        {
            var proposals=JsonSerializer.Deserialize<string[]>(value);
            if(proposals is not {Length:>0 and <=36})return false;
            var evidence=JsonSerializer.Deserialize<string[]>(payload);
            return evidence!=null&&proposals.All(name=>!string.IsNullOrWhiteSpace(name)&&
                name.Length<=45&&name.Any(char.IsLetter)&&
                evidence.Any(line=>line!=null&&line.Contains(name,StringComparison.Ordinal)));
        }
        catch(JsonException){return false;}
    }

    private static string[] Read(string path,int limit=16)
    {
        try
        {
            if(!File.Exists(path)||new FileInfo(path).Length>limit*65)return [];
            return AtomicDataRead.Text(path).Split('\n').Where(s=>s.Length==64&&s.All(char.IsAsciiHexDigit)).ToArray();
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or DecoderFallbackException){return [];}
    }
}
