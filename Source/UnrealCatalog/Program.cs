using CUE4Parse.Compression;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using System.Text.Json;
using System.Text.RegularExpressions;

// Isolated, read-only worker. No package writes, key discovery, game loading or
// network initialization. The desktop bounds its lifetime and validates output.
if(args.Length is not (3 or 4))return 2;
var rows=new Dictionary<string,CatalogText>(StringComparer.Ordinal);
var conflicts=new HashSet<string>(StringComparer.Ordinal);
var displaySources=new HashSet<string>(StringComparer.Ordinal);
var narrative=new Dictionary<string,(string file,string hash,int index)>(StringComparer.Ordinal);
var optionSources=new List<OptionSource>();
var speakerSources=new List<SpeakerSource>();int speakerTables=0;
var errors=new List<string>();int skipped=0,scanned=0,nativeCandidates=0;long total=0;
try {
 string root=Path.GetFullPath(args[0]),output=Path.GetFullPath(args[2]);
 if(!Directory.Exists(root)||!Enum.TryParse<EGame>(args[1],out var game))return 2;
 if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked package directory");
 foreach(var f in Directory.EnumerateFileSystemEntries(root))
  if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked package entry");
 string oodle=Path.Combine(AppContext.BaseDirectory,"oo2core_9_win64.dll");
 if(File.Exists(oodle)) OodleHelper.Initialize(new OodleDotNet.Oodle(oodle));
 using var provider=new DefaultFileProvider(root,SearchOption.TopDirectoryOnly,new VersionContainer(game),StringComparer.OrdinalIgnoreCase);
 provider.Initialize();provider.Mount();
 string[] ReadStockFontFaces()
 {
  if(game!=EGame.GAME_UE4_23 || Directory.EnumerateFiles(root).Any(p=>
       Path.GetExtension(p).Equals(".sig",StringComparison.OrdinalIgnoreCase) ||
       Path.GetExtension(p).Equals(".utoc",StringComparison.OrdinalIgnoreCase)))return [];
  var available=new HashSet<string>(StringComparer.Ordinal);
  foreach(var f in provider.Files.Values.Where(f=>
           f.Path.StartsWith("Engine/Content/EngineFonts/Faces/Roboto",StringComparison.Ordinal) ||
           f.Path.StartsWith("Engine/Content/Slate/Fonts/Roboto-",StringComparison.Ordinal)))
  {
   if(f.Size<12 || f.Size>2*1024*1024 ||
      !(f.Path.EndsWith(".ufont",StringComparison.Ordinal)||f.Path.EndsWith(".ttf",StringComparison.Ordinal)))continue;
   try
   {
    var face=f.Read();
    if(face.Length>=12 && (face.AsSpan(0,4).SequenceEqual(new byte[]{0,1,0,0}) || face.AsSpan(0,4).SequenceEqual("OTTO"u8)))available.Add(f.Path);
   }
   catch(IOException){ }
  }
  return available.Order(StringComparer.Ordinal).Take(32).ToArray();
 }
 var stockFontFaces=ReadStockFontFaces();
 if (args.Length == 4 && args[3] == "--font-faces")
 {
  File.WriteAllText(output,JsonSerializer.Serialize(new {protocol=76, stockFontFaces}));
  return 0;
 }
 var files=provider.Files.Values.Where(f=>!f.Path.StartsWith("Engine/",StringComparison.OrdinalIgnoreCase)).OrderBy(f=>f.Path,StringComparer.Ordinal).ToArray();
 var resources=new List<(string Path,string Culture,string Hash,Dictionary<string,(string Text,uint Hash)> Entries)>();
 var localeFiles=new List<object>();
 var nativeCultures=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
 foreach(var file in files.Where(f=>f.Path.EndsWith(".locmeta",StringComparison.OrdinalIgnoreCase)||f.Path.EndsWith(".locres",StringComparison.OrdinalIgnoreCase))) {
  if(file.Size>8*1024*1024){skipped++;continue;}
  try {
   var data=file.Read();
   if(file.Path.EndsWith(".locmeta",StringComparison.OrdinalIgnoreCase)) {
    if(data.Length<21||!data.AsSpan(0,16).SequenceEqual(Convert.FromHexString("4FEE4CA1684855836C4C46BD70DA507C")))continue;
    int pos=17;string? culture=UnrealTextReader.ReadString(data,ref pos,64);
    if(culture is not null&&Regex.IsMatch(culture,"^[A-Za-z0-9-]{2,32}$"))nativeCultures[file.Path[..file.Path.LastIndexOf('/')]]=culture;
   } else resources.Add((file.Path,file.Path.Split('/')[^2],Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)),UnrealTextReader.ReadLocres(data)));
  } catch(Exception ex){skipped++;if(errors.Count<20)errors.Add(Path.GetFileName(file.Path)+": "+ex.GetType().Name);}
 }
 foreach(var file in files.Where(f=>f.Path.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase)||f.Path.EndsWith(".uexp",StringComparison.OrdinalIgnoreCase))) {
  if(file.Size>16*1024*1024){skipped++;continue;}
  if(total+file.Size>1024L*1024*1024||scanned>=20000||rows.Count>=100000){skipped++;break;}
  try {var data=file.Read();total+=data.Length;scanned++;
   string resourceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
   if(file.Path.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase) && optionSources.Count<5000 &&
      data.AsSpan().IndexOf("ComboBoxString"u8)>=0)
   {
    // A broken optional export must not prevent the ordinary FText pass.
    try {
     if(provider.TryLoadPackage(file,out var optionPackage))
      optionSources.AddRange(OptionTextReader.Read(optionPackage,file.Path,resourceHash).Take(5000-optionSources.Count).ToArray());
    } catch(Exception ex) {skipped++;if(errors.Count<20)errors.Add(Path.GetFileName(file.Path)+": "+ex.GetType().Name);}
   }
   if(file.Path.EndsWith(".uasset",StringComparison.OrdinalIgnoreCase)&&data.AsSpan().IndexOf("DataTable"u8)>=0&&
      data.AsSpan().IndexOf("Speaker"u8)>=0&&speakerTables++<128&&speakerSources.Count<5000)
   {
    try {
     if(provider.TryLoadPackage(file,out var tablePackage))
      speakerSources.AddRange(SpeakerTextReader.Read(tablePackage,file.Path,resourceHash).Take(5000-speakerSources.Count).ToArray());
    } catch(Exception){ /* Optional metadata must never suppress the ordinary FText scan. */ }
   }
   foreach(var row in UnrealTextReader.Scan(data))Add(row with{origins=(row.origins??[]).Select(o=>o with{file=file.Path,hash=resourceHash}).ToArray()});
   if(displaySources.Count<100000){
    var lines=DialogueLiteral.Suitable(file.Path)?new Dictionary<string,int>(StringComparer.Ordinal):null;
    int index=0;
    foreach(var text in DisplayTextReader.Scan(data)){
     index++;
     if(lines!=null && lines.Count<20000 && DialogueLiteral.Sentence(text))lines.TryAdd(text,index);
     displaySources.Add(text);if(displaySources.Count>=100000)break;
    }
    // A lone sentence in an unrelated package is not a dialogue table.
    if(lines is {Count:>=3})foreach(var pair in lines){
     if(narrative.Count>=20000)break;
     narrative.TryAdd(pair.Key,(file.Path,resourceHash,pair.Value));
    }
   }
  } catch(Exception ex){skipped++;if(errors.Count<20)errors.Add(Path.GetFileName(file.Path)+": "+ex.GetType().Name);}
 }
 foreach(var group in resources.GroupBy(r=>r.Path[..r.Path.LastIndexOf('/',r.Path.LastIndexOf('/')-1)],StringComparer.OrdinalIgnoreCase)) {
  if(!nativeCultures.TryGetValue(group.Key,out var culture))continue; // Never assume English is the native source.
  var native=group.FirstOrDefault(r=>r.Culture.Equals(culture,StringComparison.OrdinalIgnoreCase));
  if(native.Entries is null)continue;
  foreach(var pack in group)localeFiles.Add(new {nativeFile=native.Path,locale=pack.Culture,file=pack.Path,hash=pack.Hash});
  foreach(var pair in native.Entries) {
   string[] id=pair.Key.Split('\0');if(id.Length!=2)continue;
   var row=new CatalogText(id[0],id[1],pair.Value.Text,culture,new(),origins:[new(native.Path,id[0]+" / "+id[1],"native-locres",native.Hash,pair.Value.Hash.ToString("X8"))]);
   foreach(var localized in group)
    if(localized.Entries.TryGetValue(pair.Key,out var text)&&text.Hash==pair.Value.Hash)row.localized[localized.Culture]=text.Text;
   Add(row);
  }
 }
 if(args.Length==4){
  foreach(var row in NativeTextReader.Scan(args[3])){Add(row);nativeCandidates++;}
 }
 var accepted=rows.Values.Where(r=>!conflicts.Contains(r.ns+"\0"+r.key)&&UnrealTextReader.Accept(r.source)).ToArray();
 displaySources.ExceptWith(accepted.Select(e=>e.source));
 skipped+=conflicts.Count;
 string staticReason=accepted.Length>0?"":displaySources.Count>0?"已读取显示文本供准备译文；显示时仍需确认当前控件":files.Length==0?"未读取到可枚举的游戏资源，预提取不可用":"未提取到带可替换身份的文本";
 bool originsTruncated=CatalogMerge.OriginsTruncated;var diagnosticEntries=accepted;
 var dialogueSources=narrative.Where(p=>displaySources.Contains(p.Key))
   .Select(p=>new {text=p.Key,p.Value.file,p.Value.hash,p.Value.index}).ToList();
 byte[] Serialize()=>JsonSerializer.SerializeToUtf8Bytes(new {protocol=76,catalogEvidenceVersion=179,localeFiles,stockFontFaces,dialogueSources,optionSources,speakerSources,entries=diagnosticEntries,originsTruncated,displaySources=displaySources.Order(StringComparer.Ordinal).ToArray(),scanned,skipped,nativeCandidates,errors,mountedFiles=files.Length,runtimeOnly=accepted.Length==0&&displaySources.Count==0,staticReason});
 var bytes=Serialize();
 if(bytes.Length>32*1024*1024&&dialogueSources.Count>0){dialogueSources.Clear();bytes=Serialize();}
 if(bytes.Length>32*1024*1024&&speakerSources.Count>0){speakerSources.Clear();bytes=Serialize();}
 // Optional provenance must not make an otherwise readable legacy catalogue
 // fail its transport limit. Preserve its sources/identities and report loss.
 if(bytes.Length>32*1024*1024){originsTruncated=true;diagnosticEntries=accepted.Select(e=>e with{origins=e.origins?.Take(1).ToArray()}).ToArray();bytes=Serialize();}
 if(bytes.Length>32*1024*1024){diagnosticEntries=accepted.Select(e=>e with{origins=null}).ToArray();bytes=Serialize();}
 if(bytes.Length>32*1024*1024)throw new IOException("Catalog exceeds limit");
 File.WriteAllBytes(output,bytes);Console.WriteLine($"catalog={accepted.Length} scanned={scanned} skipped={skipped}");return 0;
} catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name+": "+ex.Message);return 1;}

void Add(CatalogText row) {
 CatalogMerge.Add(rows,conflicts,row);
}
