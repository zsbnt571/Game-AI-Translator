using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
namespace ScreenshotTranslationUiTester;

internal static class GameNameCacheReview
{
    internal static TranslationReviewHistory.Entry Write(string exe,ApiSettings settings,TranslationWorkspaceStore store,
        string layer,TranslationReviewHistory.Line[] lines,string reason)
    {
        var local=layer switch {
            "native"=>RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native),
            "display"=>RpgTranslationCache.LoadDisplayLocal(exe,settings,TranslationCacheScope.Native),
            _=>throw new ArgumentOutOfRangeException(nameof(layer))
        };
        string path=local.Path, transaction=path+".pending-name-review";
        string key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        using var gate=new Mutex(false,@"Local\FusionR1.TranslationStorage."+key);
        try{if(!gate.WaitOne(1000))throw new IOException("译文缓存正在使用。");}catch(AbandonedMutexException){}
        try
        {
            var rows=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllBytes(path))??throw new IOException("译文缓存无法读取。");
            var doc=store.Snapshot(true);
            void Complete(TranslationReviewHistory.Entry entry)
            {
                var proof=TranslationGlossaryCache.Load(path);
                if(!proof.Readable)throw new IOException("术语写入记录无法读取。");
                foreach(var line in entry.Lines)
                    if(doc.Manual.ContainsKey(line.Source)||!rows.TryGetValue(line.Source,out var current)||
                       current!=line.Before && current!=line.After)throw new IOException("已有译文发生变化，保留现有内容。");
                foreach(var line in entry.Lines){rows[line.Source]=line.After!;proof.Accept(line.Source,line.After!,doc.Terms);}
                TranslationStorage.WriteJson(path,rows);
                TranslationStorage.WriteJson(path+".glossary.json",proof.ForSources(rows));
                TranslationReviewHistory.Write(store,entry);
                File.Delete(transaction);
            }
            if(File.Exists(transaction))
            {
                var pending=JsonSerializer.Deserialize<TranslationReviewHistory.Entry>(File.ReadAllBytes(transaction))??throw new IOException("修改记录无法读取。");
                Complete(pending);
                if(lines.All(l=>rows.GetValueOrDefault(l.Source)==l.After))return pending;
            }
            if(lines.Length==0||lines.Any(l=>l.Before==null||l.After==null||rows.GetValueOrDefault(l.Source)!=l.Before||doc.Manual.ContainsKey(l.Source)))
                throw new IOException("缓存内容已经改变，需重新核对。");
            var entry=TranslationReviewHistory.New(reason,lines) with{NameCache=layer};
            TranslationStorage.WriteJson(transaction,entry);Complete(entry);return entry;
        }
        finally{gate.ReleaseMutex();}
    }
}
