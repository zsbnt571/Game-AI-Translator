using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class DisplayNameEvidence
{
    // A colored name followed by an addressed recipient is evidence of a sender.
    // A color span alone could just as easily be a button, price or status.
    private static readonly Regex Sender = new(
        @"\[color=[^\]\r\n]+\](?<name>[^\[\]\r\n]{1,64}?)\s*\[/color\]\s*\[color=[^\]\r\n]+\](?:to me|to you|收件人|致我|收信人|à moi|para mí|para mim|a me|an mich|кому|私宛て|내게)\s*\[/color\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex Span = new(@"\[color=[^\]\r\n]+\](?<name>[^\[\]\r\n]{1,64}?)\s*\[/color\]",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static IEnumerable<string> Senders(string source) =>
        Sender.Matches(source).Select(m=>m.Groups["name"].Value.Trim())
            .Where(s=>CatalogueNameReview.Good(s) && GameTerminologyClassification.SpeakerName(s));

    internal static CatalogueNameReview.Spellings[] Collect(IReadOnlyDictionary<string,string> rows,
        TranslationWorkspaceStore.Document doc)
    {
        var terms=new List<CatalogueNameReview.Spellings>();
        foreach (var name in rows.Keys.SelectMany(Senders).Distinct(StringComparer.Ordinal))
        {
            if (doc.RemovedNames.ContainsKey(name) || doc.Manual.ContainsKey(name)) continue;
            var aliases=new HashSet<string>(StringComparer.Ordinal){name};
            var observations=new List<string>();
            bool standalone=false;
            foreach (var (source,target) in rows)
            {
                if (!source.Contains(name,StringComparison.Ordinal)) continue;
                observations.Add(target);
                if (source.Trim()==name && CatalogueNameReview.Good(target.Trim()))
                { aliases.Add(target.Trim()); standalone=true; }
                var original=Span.Matches(source);
                var translated=Span.Matches(target);
                if (original.Count==translated.Count)
                    for (int i=0;i<original.Count;i++)
                        if (original[i].Groups["name"].Value.Trim()==name &&
                            CatalogueNameReview.Good(translated[i].Groups["name"].Value.Trim()))
                            aliases.Add(translated[i].Groups["name"].Value.Trim());
                // Dotted handles often retain their suffix. A parallel bullet with the
                // same first token boundary distinguishes that spelling from adjacent prose.
                int dot=name.LastIndexOf('.');
                if (dot<=0 || dot==name.Length-1) continue;
                string[] left=source.Split('\n'), right=target.Split('\n');
                if (left.Length!=right.Length) continue;
                for (int i=0;i<left.Length;i++)
                {
                    var bullet=Regex.Match(left[i],@"^(?<prefix>\s*[-•*]\s+)"+Regex.Escape(name)+@"(?=\s)");
                    if (!bullet.Success) continue;
                    var localized=Regex.Match(right[i],"^"+Regex.Escape(bullet.Groups["prefix"].Value)+
                        @"(?<alias>[\p{L}\p{M}]{2,32}"+Regex.Escape(name[dot..])+@")(?![A-Za-z0-9_])");
                    if (localized.Success) aliases.Add(localized.Groups["alias"].Value);
                }
            }
            if (!standalone || observations.Count<2) continue;
            var spellings=new Regex(string.Join("|",aliases.OrderByDescending(a=>a.Length).Select(Regex.Escape)),RegexOptions.CultureInvariant);
            var votes=observations.SelectMany(text=>spellings.Matches(text).Select(m=>m.Value).Distinct(StringComparer.Ordinal))
                .GroupBy(s=>s,StringComparer.Ordinal).ToDictionary(g=>g.Key,g=>g.Count());
            var candidates=aliases.Where(s=>s!=name).OrderByDescending(s=>votes.GetValueOrDefault(s))
                .ThenBy(s=>s,StringComparer.Ordinal).ToArray();
            string? chosen=doc.Terms.GetValueOrDefault(name) ?? candidates.FirstOrDefault();
            if (chosen!=null) terms.Add(new(name,"人物",chosen,aliases.ToArray()));
        }
        return terms.ToArray();
    }

    internal static int Review(string exe,ApiSettings settings,EmbeddedTextSyntax syntax)
    {
        var store=TranslationWorkspaceStore.For(exe,settings);
        var before=store.Snapshot(true);
        var native=RpgTranslationCache.LoadLocal(exe,settings,TranslationCacheScope.Native).Entries;
        var rows=CatalogTranslationPreparation.Read(exe,settings)?.Entries.ToDictionary(p=>p.Key,p=>p.Value.Translation)
            ?? new Dictionary<string,string>(StringComparer.Ordinal);
        foreach (var p in native) rows.TryAdd(p.Key,p.Value);
        foreach (var p in RpgTranslationCache.LoadDisplay(exe,settings).Entries) rows.TryAdd(p.Key,p.Value);
        foreach (var source in before.Manual.Keys) rows.Remove(source);
        var terms=Collect(rows,before);
        if (terms.Length==0) return 0;
        var edits=CatalogueNameReview.Corrections(rows,terms,syntax,targetLanguage:settings.TargetLanguage);
        var additions=terms.Where(t=>!before.Terms.ContainsKey(t.Source)).ToDictionary(t=>t.Source,t=>
            new TranslationReviewHistory.NameValue(before.OriginalPeople?t.Source:t.Chosen,"人物",t.Chosen,before.OriginalPeople,"entity","automatic"));
        if (before.OriginalPeople) edits=CatalogueNameReview.Corrections(rows,
            terms.Select(t=>additions.ContainsKey(t.Source)?t with{Chosen=t.Source}:t),syntax,targetLanguage:settings.TargetLanguage);
        if (edits.Count==0 && additions.Count==0) return 0;
        if (!TranslationReviewHistory.WithinAutomaticLimit(store,"统一显示名",edits.Keys)) return 0;
        TranslationReviewBackup.Create(exe);
        if (store.Snapshot(true).Revision!=before.Revision) throw new IOException("名称表发生变化，请重新核对。");
        store.ReviewAutomaticNames(additions,additions.Keys.ToDictionary(k=>k,k=>(string?)null),"从显示名收集名称");
        var after=store.Snapshot(true);
        // Reuse verified runtime rows under the new glossary, including rows already
        // using its spelling. They must remain available without another API request.
        var eligible=new Dictionary<string,string>(StringComparer.Ordinal);
        var addedNames=additions.Keys.ToArray();
        foreach (var (key,value) in rows)
        {
            if (!terms.Any(t=>key.Contains(t.Source,StringComparison.Ordinal))) continue;
            eligible[key]=value;
            if (!edits.ContainsKey(key) && TranslationGlossary.Affected(key,addedNames))
                edits[key]=new(value,value);
        }
        return CatalogTranslationPreparation.ReconcilePrepared(exe,settings,edits,before,after,"统一显示名",native:eligible,syntax:syntax).Updated;
    }
}
