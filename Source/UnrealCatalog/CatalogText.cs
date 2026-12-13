using System.Text.Json.Serialization;

internal sealed record CatalogResourceOrigin(string file,string location,string kind,string hash,string sourceHash="");
internal sealed record CatalogText(string ns,string key,string source,string culture,Dictionary<string,string> localized,
 [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? provenance=null,
 [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CatalogResourceOrigin[]? origins=null)
{
 internal const string BlueprintLocalizedCandidate="blueprintLocalizedCandidate";
 internal const string NativeLocalizedCandidate="nativeLocalizedCandidate";
}

internal static class CatalogMerge
{
 internal static bool OriginsTruncated {get;private set;}
 internal static void Add(Dictionary<string,CatalogText> rows,HashSet<string> conflicts,CatalogText row) {
  string id=row.ns+"\0"+row.key;
  if(rows.TryGetValue(id,out var old)) {
   if(old.source!=row.source){conflicts.Add(id);return;}
   // An unverified byte-pattern candidate can neither downgrade an existing
   // source nor contribute localized strings. A stronger source upgrades it.
   var collected=(old.origins??[]).Concat(row.origins??[]).Distinct().Take(33).ToArray();
   OriginsTruncated|=collected.Length>32;
   var origins=collected.Take(32).ToArray();
   if(row.provenance is CatalogText.BlueprintLocalizedCandidate or CatalogText.NativeLocalizedCandidate){rows[id]=old with{origins=origins};return;}
   if(old.provenance is CatalogText.BlueprintLocalizedCandidate or CatalogText.NativeLocalizedCandidate){rows[id]=row with{origins=origins};return;}
   foreach(var pair in row.localized)old.localized[pair.Key]=pair.Value;
   rows[id]=(row.localized.Count>0?row:old) with { localized=old.localized,origins=origins };
  } else if(rows.Count<100000)rows[id]=row;
 }
}
