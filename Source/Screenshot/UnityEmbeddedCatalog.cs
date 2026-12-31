using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Security.Cryptography;
using AssetsTools.NET;
using AssetsTools.NET.Extra;

namespace ScreenshotTranslationUiTester;

/// <summary>Read-only structured Unity asset extraction. No game assembly is loaded or executed.</summary>
internal static class UnityEmbeddedCatalog
{
    private static readonly Regex TextField=new(@"(?:^m_?text$|dialog|speech|subtitle|caption|description|display.?name|localized|localised|(?:^|_)message$|^(?:m_?)?(?:storyText|narrativeText|dialogueText|desc|helpText|body|prompt|title|label|text|content|sentence)$)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    private static readonly Regex CompoundCaption=new(@"(?:(?i:^(?:m_?)?(?:quest|item|skill|objective|mission|tooltip|tutorial|achievement|option|choice|button|ability|effect|task|hint)_?(?:desc|prompt|help|hint|title|summary|details|instructions?|tooltip|caption|label))|[a-z0-9](?:Text|Message|Line)s?|_(?i:texts?|messages?|lines?))\z",RegexOptions.CultureInvariant|RegexOptions.Compiled);
    // These members store source code, shader properties or diagnostics even
    // when their serialized name ends in "Text" or "Message".
    private static readonly Regex TechnicalCaption=new(@"(?:^|_)(?:m_)?(?:script|shader|raw|diagnostic|debug|log)(?=Text|Message|Line)|(?:NoTranslationFound|MissingTranslation)(?:Text|Message)$",RegexOptions.CultureInvariant|RegexOptions.Compiled);
    internal static bool LegacyDisplayField(string key,string value)
    {
        if(key.Length>120||value.Length is 0 or >6000||key.StartsWith("editor",StringComparison.OrdinalIgnoreCase)
            ||key is "name" or "m_Name" or "label"||UnityTextResourceLanguageSelection.IsIdentifier(key)||TechnicalCaption.IsMatch(key))return false;
        return (TextField.IsMatch(key)||UnityTextResourceLanguageSelection.IsTextField(key)||CompoundCaption.IsMatch(key))&&CaptionValue(value);
    }
    private static bool CaptionValue(string value)
    {
        if(Regex.IsMatch(value,@"(?:^|\n)\s*@\w+(?:\s|$)|^_[\w]+$")||GameResourcePath.IsColorLiteral(value)||GameResourcePath.IsFile(value)||GameResourcePath.IsProgram(value))return false;
        return !Regex.IsMatch(value,@"^(?:[a-zA-Z]+[0-9]+|[\w]+_[\w]+|[a-z]+(?:[A-Z][A-Za-z0-9]*)+|(?:\w+[/\\])+\S+)$");
    }
    private static readonly Regex AssetCandidate=new(@"(?:\.assets$|^level\d+$|^globalgamemanagers$|^mainData$|\.bundle$|\.unity3d$|\.assetbundle$|^cab-|^[a-f\d]{32}$)",RegexOptions.IgnoreCase|RegexOptions.Compiled);
    internal static RpgTextCatalogResult Read(string exe,CancellationToken cancellation)=>Read(exe,cancellation,SourceLanguageMode.Auto);
    internal static RpgTextCatalogResult Read(string exe,CancellationToken cancellation,ApiSettings settings)
    {
        var explicitSources=TranslationLanguagePolicy.Selected(settings);
        return Read(exe,cancellation,settings.SourceLanguage,explicitSources.Length==1?explicitSources[0]:settings.CatalogLanguageHint);
    }
    internal static RpgTextCatalogResult Read(string exe,CancellationToken cancellation,SourceLanguageMode sourceLanguage,string preferredLanguage="")
    {
        if(sourceLanguage==SourceLanguageMode.Mixed)sourceLanguage=SourceLanguageMode.Auto;
        var userCancellation=cancellation;
        using var scanBudget=CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        scanBudget.CancelAfter(TimeSpan.FromSeconds(90));cancellation=scanBudget.Token;
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        var game=UnityEmbeddedAdapter.Detect(exe);if(game is null)return new([],0,[]){Report=new(false,[new(CatalogIssueKind.Unsupported,"游戏目录","未识别到可读取的 Unity 数据结构")])};
        string types=Path.Combine(AppContext.BaseDirectory,"adapters","unity","classdata.tpk");
        var failures=new HashSet<string>(StringComparer.Ordinal);var issues=new HashSet<CatalogReadIssue>();int fileCount=0,objectCount=0;
        int metadataCount=0;bool objectLimitReached=false,readCompleted=true;
        bool textPhase=true;var visitedFiles=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceHashes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);string originAbsolute="";
        var selected=new UnityTextResourceLanguageSelection(sourceLanguage,preferredLanguage);
        var companions=new List<UnityLocaleFiles.Pack>();
        var localizedTables=new UnityLocalizedTableSelection(sourceLanguage,preferredLanguage);
        var origins=new CatalogOrigins();var dialogue=new StaticDialogueContexts();string originFile="",originContainer="",originLocation="",originHash="",originContext="";
        UnityScanCheckpoint182? checkpoint=null;
        void Origin(string family,string location,string text,string? locale)=>OriginWithChoice(family,location,text,locale,null);
        void OriginWithChoice(string family,string location,string text,string? locale,NovelChoiceReference? choice)
        {
            if(originFile.Length>0)
            {
                if(originHash.Length==0&&originAbsolute.Length>0){if(!sourceHashes.TryGetValue(originAbsolute,out originHash!))sourceHashes[originAbsolute]=originHash=FileHash(originAbsolute);}
                origins.Add(new(text,originFile,originLocation+(location.Length>0?location:"/resource:"+family),originHash,"unity-resource","unicode",originContainer,locale??"",Context:originContext){ChoicePrevious=choice?.Previous,ChoiceLocation=choice==null?null:originLocation+family+"/"+choice.Group+"/choices/"+choice.Index});
            }
        }
        selected.ObserveOrigin=Origin;
        selected.ObserveChoiceOrigin=OriginWithChoice;
        void Character(string resource,UnityFrameworkText.CharacterSource source)
        {
            string database=GameCharacterBinding.Hash(string.Join("\0",originFile,originContainer,originLocation,resource));
            dialogue.IsolatedCharacter(source.Text,"unityds:"+database+":actor:"+source.ActorId,source.DisplayName);
        }
        selected.ObserveCharacter=Character;
        selected.ObserveNaninovelSource=body=>dialogue.NaninovelSource(body,cancellation.ThrowIfCancellationRequested);
        localizedTables.ObserveOrigin=(text,locale,path)=>Origin("StringTable",path,text,locale);
        string FileHash(string path)
        {
            using var input=File.OpenRead(path);using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);var buffer=new byte[65536];int length;
            while((length=input.Read(buffer))>0){cancellation.ThrowIfCancellationRequested();sha.AppendData(buffer,0,length);}return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }
        void Fail(string path,string reason,CatalogIssueKind kind=CatalogIssueKind.Failed){checkpoint?.Record(new("issue",[path,reason,kind.ToString()]));if(failures.Count<256){failures.Add(path+"："+reason);issues.Add(new(kind,path,reason));}}
        void Incomplete(string path,string reason,CatalogIssueKind kind=CatalogIssueKind.Limited){readCompleted=false;Fail(path,reason,kind);}
        void TraversalIncomplete()=>Incomplete("文本目录","文件遍历达到上限或遇到链接，尚不能确认目录无文本",CatalogIssueKind.Incomplete);
        checkpoint=new(UnityScanCheckpoint182.Dependencies(game.DataRoot,types,cancellation)+"|nani-choices-1",()=>
        {
            if(originHash.Length==0&&originAbsolute.Length>0)
            {if(!sourceHashes.TryGetValue(originAbsolute,out originHash!))sourceHashes[originAbsolute]=originHash=FileHash(originAbsolute);}
            return new(originFile,originContainer,originLocation,originHash,originContext);
        },(at,e)=>
        {
            originFile=at.File;originContainer=at.Container;originLocation=at.Location;originHash=at.Hash;originContext=at.Context;
            var a=e.Values;
            switch(e.Kind)
            {
                case "value":
                    var choice=a.Length is >=7 and <=9&&int.TryParse(a[5],out int index)?new NovelChoiceReference(a[4],index,a[6..]):null;
                    selected.AddValue(a[0],a[1].Length>0?a[1]:null,a[2],e.Flag,a[3],choice);break;
                case "metadata":selected.ResourceMetadata(a[0],a[1].Length>0?a[1]:null,a[2].Length>0?a[2]:null);break;
                case "language":selected.SetOriginalLanguage(a[0],a[1]);break;
                case "native-table-entry":localizedTables.AddEntry(a[0],a[1],a[2]);break;
                case "table-locale":localizedTables.ObserveLocale(a[0]);break;
                case "table-value":localizedTables.Add(a[0],a[1],a[2]);break;
                case "dialogue-boundary":dialogue.Boundary();break;
                case "dialogue-line":dialogue.Line(a[0],a[1],a[2],a[3],e.Flag);break;
                case "visit":visitedFiles.Add(a[0]);break;
                case "issue":var kind=Enum.Parse<CatalogIssueKind>(a[2]);Fail(a[0],a[1],kind);if(kind is CatalogIssueKind.Limited or CatalogIssueKind.Incomplete)readCompleted=false;break;
            }
        });
        selected.Journal=checkpoint.Record;localizedTables.Journal=checkpoint.Record;dialogue.Journal=checkpoint.Record;
        // The manager belongs to this one game and is released at the end of
        // the scan. Reuse its typed component layouts and asset index, never
        // decoded values or a script lookup keyed only by a file-local path ID.
        var manager=new AssetsManager{UseQuickLookup=true,UseTemplateFieldCache=true,UseMonoTemplateFieldCache=true};
        using var scriptShapes=new UnityScriptShape(Path.Combine(game.DataRoot,"Managed"));
        var nativeSources=Array.Empty<EmbeddedCatalogSource>();
        try
        {
            if(File.Exists(types))manager.LoadClassPackage(types);else Incomplete("类型数据库","缺少 Unity 类型数据库，部分资源只能实时补译",CatalogIssueKind.Unsupported);
            string managed=Path.Combine(game.DataRoot,"Managed");
            if(game.Backend=="Mono"&&Directory.Exists(managed))manager.MonoTempGenerator=new MonoCecilTempGenerator(managed);
            void Assets(AssetsFileInstance instance,string identity)
            {
                cancellation.ThrowIfCancellationRequested();
                if(File.Exists(types))try{manager.LoadClassDatabaseFromPackage(instance.file.Metadata.UnityVersion);}catch{Fail(identity,"资源版本不在类型数据库中",CatalogIssueKind.Unsupported);}
                var scripts=new UnityScriptResolver(manager,instance);bool unresolvedHeader=false;int partialPages=0;
                foreach(var asset in instance.file.AssetInfos)
                {
                    cancellation.ThrowIfCancellationRequested();
                    // Scene files contain large numbers of transforms, renderers
                    // and meshes. Those metadata rows must not exhaust the budget
                    // intended for decoding text-bearing objects.
                    if(++metadataCount>10000000){Incomplete("文本目录","资源元数据超过本次遍历上限，剩余内容由运行时补译");objectLimitReached=true;break;}
                    int kind=asset.TypeId;if(textPhase?kind!=49:kind is not 114 and not 102)continue;
                    if(++objectCount>1000000){Incomplete("文本目录","文本候选对象超过本次读取上限，剩余内容由运行时补译");objectLimitReached=true;break;}
                    if(asset.ByteSize>32*1024*1024){Incomplete(identity,"大型文本对象未展开");continue;}
                    try
                    {
                        originContainer=identity;originLocation="pathid:"+asset.PathId.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        var value=UnityObjectReader.ReadObject(manager,instance,asset);
                        originContext=kind==114?UnityCatalogPlaceholder.Component(scripts,value):"";
                        // Cubism user-data tags are model parameters, not labels.
                        // Keep separately observed text and ordinary UI components.
                        if(kind==114 && originContext.EndsWith("|Live2D.Cubism.Framework.UserData|CubismUserDataTag",StringComparison.Ordinal))continue;
                        if(value.IsDummy||(kind==114&&value.Children.All(child=>child.FieldName is "m_GameObject" or "m_Enabled" or "m_Script" or "m_Name")))
                        {
                            if(UnityBuiltinTextCatalog.TryRead(scripts,instance,asset,value,out var builtinText))
                            {selected.AddValue(identity+"#"+asset.PathId,null,builtinText);continue;}
                            if(!value.IsDummy&&game.Backend=="Mono"&&scriptShapes.HasNoSerializedFields(scripts,value))continue;
                            if(!unresolvedHeader)
                            {
                                unresolvedHeader=true;
                                Incomplete(identity,"部分组件的字段结构尚未读出，不能据此判断没有文字",CatalogIssueKind.Unsupported);
                            }
                            continue;
                        }
                        if(kind==114&&ReadLocalizedTable(value,localizedTables,cancellation,()=>Incomplete(identity,"文本字段层级超过本次读取上限")))continue;
                        if(kind==114&&ReadSharedTableMetadata(value,cancellation,reason=>Incomplete(identity,reason,CatalogIssueKind.Unsupported)))continue;
                        var naninovelSources=new List<UnityNaninovelText.Source>();
                        if(kind==114&&UnityNaninovelText.Read(value,source=>
                        {
                            naninovelSources.Add(source);
                            originContext=source.Context;
                            selected.AddValue("Naninovel/"+source.ScriptPath,null,source.Text,location:source.Location);
                        },cancellation,reason=>Incomplete(identity,reason))){dialogue.Naninovel(naninovelSources);continue;}
                        if(kind==114&&UnityFrameworkText.Read(value,(text,locale,path)=>selected.AddValue(identity+"#"+asset.PathId,locale,text,location:path),cancellation,reason=>Incomplete(identity,reason),source=>Character("",source)))continue;
                        if(kind==49)
                        {
                            string name=value["m_Name"].AsString,body=value["m_Script"].AsString;
                            if(body.Length>StructuredResource181.MaxTextBytes)Incomplete(identity,"大型文本资源未展开");
                            selected.Read(name,body,cancellation,(issueKind,reason)=>
                            {
                                if(issueKind==CatalogIssueKind.Unsupported&&reason==UnityPageText.Incomplete){partialPages++;return;}
                                Fail(identity+"/"+name,reason,issueKind);
                            });
                        }
                        else
                        {
                            ReadSerializedFields(value,false,selected,identity+"#"+asset.PathId,cancellation,reason=>Incomplete(identity,reason));
                            if(kind==114&&game.Backend=="Mono")
                            {
                                var displayFields=scriptShapes.DisplayFields(scripts,value,cancellation);
                                foreach(var child in value.Children.Where(c=>displayFields.Contains(c.FieldName)))ReadSerializedFields(child,true,selected,identity+"#"+asset.PathId,cancellation,reason=>Incomplete(identity,reason));
                            }
                        }
                    }
                    catch(Exception ex)when(ex is not OperationCanceledException and not OutOfMemoryException)
                    {Fail(identity,"部分文本对象解析失败（"+ex.GetType().Name+"），运行时继续补译",CatalogIssueKind.Failed);}
                }
                if(partialPages>0)Incomplete(identity,UiLanguage.FormatTemplate("有 {0} 份资源包含无法确认的对白页，已保留其余完整页面",partialPages),CatalogIssueKind.Unsupported);
                checkpoint.Record(new("visit",[identity]));if(visitedFiles.Add(identity))fileCount++;
            }
            string gameRoot=Path.GetDirectoryName(exe)!;
            UnityLocaleFiles.Read(gameRoot,cancellation,pack=>
            {
                // Defer occurrences until locale selection. Six complete packs
                // must not crowd out untagged asset and script provenance.
                companions.Add(pack);
                originFile="";
                foreach(var (key,text) in pack.Rows)
                {
                    cancellation.ThrowIfCancellationRequested();
                    string value=text.Trim();
                    if(key!=value&&UnityLocaleFiles.Display(value))
                        selected.AddValue("sidecar/"+pack.Family,pack.Language,value,location:"/"+key);
                }
                if(UnityLocaleFiles.HasText(pack))GameNativeLocalization.Observe(exe,pack.Language,Path.GetRelativePath(gameRoot,pack.Path));
                fileCount++;
            },file=>Incomplete(Path.IsPathRooted(file)?Path.GetRelativePath(gameRoot,file):file,"文本文件未能读取",CatalogIssueKind.Incomplete));
            originFile="";originAbsolute="";originHash="";
            string streaming=Path.Combine(game.DataRoot,"StreamingAssets");
            if(Directory.Exists(streaming))foreach(var file in SafeFiles(streaming,cancellation,TraversalIncomplete).Where(p=>new[]{".json",".csv",".tsv",".txt",".ink",".yarn",".xml",".uxml",".resx",".nani",".character",".story"}.Contains(Path.GetExtension(p),StringComparer.OrdinalIgnoreCase)))
            {
                cancellation.ThrowIfCancellationRequested();
                if(checkpoint.Begin(file,"streaming",out int restoredFiles,cancellation)){fileCount+=restoredFiles;continue;}
                try{using var sourceGuard=File.OpenRead(file);if(new FileInfo(file).Length>StructuredResource181.MaxTextBytes){Incomplete(Path.GetRelativePath(game.DataRoot,file),"大型文本文件未展开");continue;}originFile=Path.GetRelativePath(game.DataRoot,file);originContainer="";originLocation="";originContext="";originAbsolute=file;originHash="";selected.Read(Path.GetRelativePath(streaming,file),File.ReadAllText(file,new UTF8Encoding(false,true)),cancellation,(kind,reason)=>Fail(Path.GetRelativePath(game.DataRoot,file),reason,kind));fileCount++;checkpoint.Commit(file,1,cancellation);}catch(Exception ex)when(ex is IOException or DecoderFallbackException or UnauthorizedAccessException){Fail(Path.GetRelativePath(game.DataRoot,file),"文本文件未能读取");}
            }
            using var legacy=new UnityV9Catalog(game.DataRoot,cancellation);
            var candidates=CandidateFiles(game.DataRoot,cancellation,TraversalIncomplete).ToArray();
            var textBundles=UnityAddressables181.TextBundles(game.DataRoot,candidates,cancellation,reason=>Incomplete("Addressables",reason,CatalogIssueKind.Incomplete));
            for(int phase=0;phase<2;phase++)
            {
                textPhase=phase==0;
                if(!textPhase)
                {
                    // Recover script types only after directly readable resources.
            if(game.Backend=="IL2CPP")
            {
                var fields=UnityIl2CppSchema.Read(game,cancellation);
                if(fields.Directory is not null)
                {
                    manager.MonoTempGenerator=new MonoCecilTempGenerator(fields.Directory);
                }
                string? displayDirectory=fields.Directory??fields.DisplayDirectory;
                if(displayDirectory is not null)
                {
                    try{nativeSources=UnityIl2CppSchema.ReadDisplay(displayDirectory,cancellation,out bool complete);if(!complete)Incomplete("IL2CPP 脚本","部分显示流程尚无法提前读取，运行时继续补译",CatalogIssueKind.Incomplete);}
                    catch(Exception ex)when(ex is IOException or JsonException or ArgumentException){Incomplete("IL2CPP 脚本","显示来源读取未完成，运行时继续补译",CatalogIssueKind.Failed);}
                }
                if(fields.Warning is not null)Incomplete("IL2CPP",fields.Warning,CatalogIssueKind.Incomplete);
            }

                }
            foreach(var file in candidates.OrderBy(p=>textBundles.Contains(p)?0:Path.GetExtension(p).Equals(".assets",StringComparison.OrdinalIgnoreCase)?1:2))
            {
                if(objectLimitReached)break;
                if(textPhase&&elapsed.Elapsed.TotalSeconds>60){Incomplete("文本资源","文本资源扫描达到时间上限，已保留完成部分");break;}
                cancellation.ThrowIfCancellationRequested();string relative=Path.GetRelativePath(game.DataRoot,file);
                if(checkpoint.Begin(file,"assets-"+phase,out int restoredFiles,cancellation)){fileCount+=restoredFiles;continue;}
                int filesBefore=fileCount;
                try
                {
                    // Keep a read-sharing lease across hashing and decoding so a
                    // writer cannot swap the bytes after provenance was computed.
                    using var sourceGuard=File.OpenRead(file);
                    originFile=relative;originAbsolute=file;originHash="";
                    long size=new FileInfo(file).Length;if(size<20){Fail(relative,"资源头不完整，无法读取");continue;}
                    using var probe=File.OpenRead(file);var header=new byte[20];int read=probe.Read(header,0,header.Length);probe.Position=0;
                    if(game.Backend=="Mono"&&UnityV9Catalog.Header(header))
                    {
                        if(textPhase)
                        {
                            try
                            {
                                legacy.Read(file,probe,(id,type,path,text)=>
                                {
                                    originContainer=relative;originLocation="pathid:"+id;originContext=type;
                                    selected.AddValue(relative+"#"+id,null,text,location:path);
                                },(id,name,body)=>
                                {
                                    originContainer=relative;originLocation="pathid:"+id;originContext="";
                                    selected.Read(name,body,cancellation,(kind,reason)=>Fail(relative+"/"+name,reason,kind));
                                },reason=>Incomplete(relative,reason,CatalogIssueKind.Unsupported));
                                if(visitedFiles.Add(relative))fileCount++;
                            }
                            catch(NotSupportedException){Incomplete(relative,"旧版资源的字段表格式尚未支持，运行时继续补译",CatalogIssueKind.Unsupported);}
                        }
                        // Legacy fields can depend on a sibling script table. Do not
                        // reuse just this file's journal across catalogue changes.
                        continue;
                    }
                    if(Path.GetFileName(file).Equals("mainData",StringComparison.OrdinalIgnoreCase))continue;
                    bool bundle=read>=7&&Encoding.ASCII.GetString(header,0,7).StartsWith("Unity",StringComparison.Ordinal);
                    if(bundle)
                    {
                        // UnityFS LZ4 data is a seekable, lazy block stream. Asset entries use
                        // SegmentStream, so a multi-GB bundle does not need a multi-GB buffer.
                        BundleFileInstance? container=null;
                        try
                        {
                            container=manager.LoadBundleFile(file,false);
                            long expanded=0;
                            foreach(var block in container.file.BlockAndDirInfo.BlockInfos)
                            {
                                cancellation.ThrowIfCancellationRequested();
                                expanded=checked(expanded+block.DecompressedSize);
                                if(!container.file.DataIsCompressed&&(block.Flags&0x3f)!=0&&block.DecompressedSize>64L*1024*1024)
                                {Incomplete(relative,"单个资源压缩块超过安全读取上限");throw new IOException("单个资源压缩块超过安全读取上限。");}
                            }
                            if(container.file.DataIsCompressed)
                            {
                                // Older LZMA bundles need whole-stream expansion in this library.
                                // Bound expanded bytes, not the compressed file's on-disk size.
                                if(expanded>512L*1024*1024){Incomplete(relative,"LZMA 资源展开后超过安全上限，运行时继续补译");continue;}
                                manager.UnloadBundleFile(container);container=null;
                                cancellation.ThrowIfCancellationRequested();
                                container=manager.LoadBundleFile(file,true);
                            }
                            for(int index=0;index<container.file.BlockAndDirInfo.DirectoryInfos.Count;index++)
                            {
                                if(objectLimitReached)break;
                                cancellation.ThrowIfCancellationRequested();
                                var entry=container.file.BlockAndDirInfo.DirectoryInfos[index];if(!entry.IsSerialized)continue;
                                string identity=relative+"/"+entry.Name;
                                if(entry.Offset<0||entry.DecompressedSize<0||entry.Offset>expanded||entry.DecompressedSize>expanded-entry.Offset)
                                {Fail(identity,"包内资源范围无效");continue;}
                                AssetsFileInstance? instance=null;
                                try{instance=manager.LoadAssetsFileFromBundle(container,index,false);Assets(instance,identity);}
                                catch(Exception ex)when(ex is not OperationCanceledException and not OutOfMemoryException){Fail(identity,"包内资源未能读取");}
                                finally{if(instance is not null)manager.UnloadAssetsFile(instance);}
                            }
                        }
                        finally{if(container is not null)manager.UnloadBundleFile(container);}
                    }
                    else
                    {
                        AssetsFileInstance? instance=null;
                        try{instance=manager.LoadAssetsFile(file,false);Assets(instance,relative);}
                        finally{if(instance is not null)manager.UnloadAssetsFile(instance);}
                    }
                }
                catch(Exception ex)when(ex is not OperationCanceledException and not OutOfMemoryException){Fail(relative,"资源读取失败");}
                if(!objectLimitReached)checkpoint.Commit(file,fileCount-filesBefore,cancellation);
            }

            }
        }
        catch(OperationCanceledException)when(!userCancellation.IsCancellationRequested){Incomplete("文本目录","本次扫描达到 90 秒上限，已保留完成部分；未读取区域仍可实时取词");}
        finally{manager.UnloadAll();}
        originFile="";
        var scriptSources=nativeSources;
        foreach(var source in nativeSources)selected.AddValue("IL2CPP/"+source.ModuleId+"#"+source.MethodToken+"/"+source.Offset,null,source.Text);
        if(game.Backend=="Mono"&&!cancellation.IsCancellationRequested)
        {
            try{
            var script=UnityManagedDisplayCatalog.Read(Path.Combine(game.DataRoot,"Managed"),cancellation);
            fileCount+=script.Files;readCompleted&=script.Completed;
            foreach(var issue in script.Issues)Fail(issue.Source,issue.Reason,issue.Kind);
            scriptSources=script.Sources;
            foreach(var source in scriptSources)
                selected.AddValue("Managed/"+source.File+"#"+source.MethodToken+"/"+source.Offset,null,source.Text);
            }catch(OperationCanceledException)when(!userCancellation.IsCancellationRequested){Incomplete("托管脚本","本次脚本扫描达到时间上限，已保留资源文字");}
        }
        userCancellation.ThrowIfCancellationRequested();
        var result=CompleteSelection(selected,localizedTables,sourceLanguage,fileCount,failures,readCompleted,issues,preferredLanguage);
        var admitted=result.Texts.ToHashSet(StringComparer.Ordinal);
        foreach(var pack in companions.Where(p=>p.Language==result.SelectedLanguage))
        {
            string path=Path.GetRelativePath(Path.GetDirectoryName(exe)!,pack.Path);
            foreach(var (key,raw) in pack.Rows)
            {
                userCancellation.ThrowIfCancellationRequested();
                string text=raw.Trim();
                if(text!=key&&admitted.Contains(text)&&UnityLocaleFiles.Display(text))
                    origins.Add(new(text,path,"/"+key,pack.Hash,"unity-locale-table","unicode",Language:pack.Language));
            }
        }
        result=result with{Sources=scriptSources.Where(source=>admitted.Contains(source.Text)).ToArray(),
            Origins=origins.Items.Where(o=>admitted.Contains(o.Text)&&(o.Language.Length==0||o.Language==result.SelectedLanguage)).ToArray(),OriginsTruncated=origins.Truncated,
            DialogueContexts=dialogue.Finish(origins.Items,origins.Truncated||!result.ReadCompleted,
                admitted.Except(scriptSources.Select(s=>s.Text),StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal)),
            CharacterBindings=dialogue.FinishCharacters(origins.Items,origins.Truncated||!result.ReadCompleted,
                admitted.Except(scriptSources.Select(s=>s.Text),StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal))};
        var skipped=UnityCatalogPlaceholder.Excluded(result);
        if(skipped.Count==0)return result;
        var report=result.Report??new CatalogReadReport(result.ReadCompleted,[]);
        var skipIssues=skipped.Select(text=>
        {
            var origin=result.Origins.First(o=>o.Text==text);
            return new CatalogReadIssue(CatalogIssueKind.Skipped,origin.File+"#"+origin.Location,"已确认界面占位样例，保留原文与来源，不进入整批预译");
        }).ToArray();
        return result with{SkippedSourceTexts=skipped,Report=report with{Issues=[..report.Issues,..skipIssues]}};
    }
    internal static RpgTextCatalogResult CompleteSelection(UnityTextResourceLanguageSelection selected,UnityLocalizedTableSelection localizedTables,SourceLanguageMode sourceLanguage,int fileCount,IEnumerable<string> warnings,bool readCompleted=false,IEnumerable<CatalogReadIssue>? readIssues=null,string preferredLanguage="")
    {
        var texts=new HashSet<string>(StringComparer.Ordinal);var failures=new HashSet<string>(warnings,StringComparer.Ordinal);
        void Fail(string path,string reason){if(failures.Count<256)failures.Add(path+"："+reason);}
        void Add(string value){if(IsDisplayText(value)&&texts.Count<150000)texts.Add(value);}
        string chosen=preferredLanguage.Length>0?preferredLanguage:UnityTextResourceLanguageSelection.RequestedLanguage(sourceLanguage)??new[]{localizedTables.SelectedLanguage,selected.PreferredLanguage}
            .Where(l=>l.Length>0).OrderBy(l=>l=="en"?0:l=="ja"?1:2).ThenBy(l=>l,StringComparer.Ordinal).FirstOrDefault()??"";
        if(sourceLanguage==SourceLanguageMode.Mixed)chosen="";
        bool tableChosen=sourceLanguage==SourceLanguageMode.Mixed||chosen==localizedTables.SelectedLanguage;
        localizedTables.Complete(Add,chosen);
        var otherTexts=new HashSet<string>(StringComparer.Ordinal);
        selected.Complete(text=>otherTexts.Add(text),chosen);
        if(chosen.Length==0&&sourceLanguage!=SourceLanguageMode.Mixed)chosen=selected.SelectedLanguage;
        var excludedOther=new HashSet<UInt128>(selected.ExcludedSourceIdentities);
        if(chosen.Length>0&&sourceLanguage is not (SourceLanguageMode.Mixed or SourceLanguageMode.Auto))
        {
            // An explicit user choice still filters untagged source text. Auto
            // already selected declared locale views structurally; a guessed
            // majority must not discard the other languages in shared originals.
            var policy=new EmbeddedSourceLanguagePolicy(sourceLanguage);policy.SelectCatalog([],chosen);
            foreach(string text in otherTexts.Where(t=>!selected.TrustedSourceTexts.Contains(t)&&!policy.Allows(t)).ToArray())
            {otherTexts.Remove(text);excludedOther.Add(UnityLocalizedTableSelection.Identity(text));}
        }
        foreach(string text in otherTexts)Add(text);
        var trusted=tableChosen?new HashSet<string>(localizedTables.Texts,StringComparer.Ordinal):new(StringComparer.Ordinal);
        trusted.UnionWith(selected.TrustedSourceTexts);trusted.IntersectWith(texts);
        var unlocalized=new HashSet<string>(selected.UnlocalizedSourceTexts,StringComparer.Ordinal);unlocalized.IntersectWith(texts);
        if(selected.LimitReached)Fail("文本目录","单语言候选文本超过本次读取上限");
        if(tableChosen&&localizedTables.LimitReached||texts.Count>=150000)Fail("文本目录","已达到本次目标语言文本条数或容量上限");
        var issues=readIssues?.ToHashSet()??failures.Select(reason=>new CatalogReadIssue(CatalogIssueKind.Incomplete,"文本目录",reason)).ToHashSet();
        if(selected.LimitReached||tableChosen&&localizedTables.LimitReached||texts.Count>=150000)issues.Add(new(CatalogIssueKind.Limited,"文本目录","达到本次候选文本条数或容量上限"));
        bool complete=readCompleted&&(fileCount>0||failures.Count>0)&&issues.All(i=>i.Kind==CatalogIssueKind.Skipped)&&!selected.LimitReached&&!localizedTables.LimitReached&&texts.Count<150000;
        return new(texts.ToArray(),fileCount,failures.ToArray()){
            Report=new(complete,issues.ToArray()),
            ReadCompleted=complete,
            NativeTableEntries=localizedTables.Entries.ToArray(),
            AvailableLanguages=[..selected.AvailableLanguages.Concat(localizedTables.AvailableLanguages).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)],
            SelectedLanguage=sourceLanguage==SourceLanguageMode.Mixed?"":chosen.Length>0?chosen:selected.SelectedLanguage,
            SkippedByLanguage=localizedTables.Excluded(otherTexts,excludedOther,chosen),TrustedSourceTexts=trusted,UnlocalizedSourceTexts=unlocalized};
    }
    internal readonly record struct FieldHints(bool Container,bool Excluded,bool Display,bool Caption,string? Locale);
    private static FieldHints Hints(UnityTextResourceLanguageSelection selected,string name)
    {
        if(selected.FieldNames.TryGetValue(name,out var match))return match;
        var hints=new FieldHints(UnityTextResourceLanguageSelection.IsActionContainer(name),
            UnityTextResourceLanguageSelection.IsIdentifier(name)||name.Equals("name",StringComparison.OrdinalIgnoreCase)||name.Equals("m_Name",StringComparison.OrdinalIgnoreCase),
            TextField.IsMatch(name)||UnityTextResourceLanguageSelection.IsTextField(name)||name is "Languages" or "m_Localized",
            CompoundCaption.IsMatch(name)&&!TechnicalCaption.IsMatch(name),UnityTextResourceLanguageSelection.Locale(name));
        if(selected.FieldNames.Count<8192&&name.Length<=256)selected.FieldNames[name]=hints;
        return hints;
    }
    internal static void ReadSerializedFields(AssetTypeValueField value,bool context,UnityTextResourceLanguageSelection selected,string family,CancellationToken cancellation,Action<string> incomplete)
    {
        const int branchBudget=600000, leafBudget=2200000;
        int nodes=0, leaves=0;
        var seen=new HashSet<AssetTypeValueField>(ReferenceEqualityComparer.Instance);
        void Visit(AssetTypeValueField field,bool context,string family,string? locale=null,int depth=0,bool referenceRoot=false,string path="",bool actionContext=false,bool localeField=false,bool captionArray=false,bool scriptLabel=false)
        {
            cancellation.ThrowIfCancellationRequested();if(++nodes>branchBudget||leaves>leafBudget){incomplete("文本字段数量超过本次读取上限");return;}if(depth>64){incomplete("文本字段层级超过本次读取上限");return;}if(field.IsDummy||!seen.Add(field))return;
            // Numeric leaves (animation curves, vertices, colours, etc.) have
            // no strings. Bound numeric work separately, including arrays of
            // vectors, so a curve cannot exhaust the dialogue budget.
            if(field.TemplateField.ValueType is not (AssetValueType.String or AssetValueType.ManagedReferencesRegistry)
                &&field.Children.Count==0){nodes--;leaves++;return;}
            string name=field.TemplateField.Name;
            if(actionContext&&UnityTextResourceLanguageSelection.IsActionArguments(name))return;
            var hints=Hints(selected,name);
            actionContext|=hints.Container;
            // SerializeReference objects live in Value, not Children. Traverse
            // decoded data only; never load or instantiate a game script type.
            if(field.TemplateField.ValueType==AssetValueType.ManagedReferencesRegistry)
            {
                var registry=field.Value?.AsManagedReferencesRegistry;
                if(registry?.references is null)return;
                foreach(var reference in registry.references)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if(nodes>=branchBudget||leaves>leafBudget){incomplete("文本字段数量超过本次读取上限");break;}
                    if(reference.data is {IsDummy:false} data)Visit(data,false,family,locale,depth+1,true,path+"/managed-reference:"+reference.rid,actionContext,scriptLabel:reference.type?.ClassName?.Contains("Label",StringComparison.OrdinalIgnoreCase)==true);
                }
                return;
            }
            bool excluded=!referenceRoot&&hints.Excluded;
            locale=(localeField?hints.Locale:null)??locale;
            bool textContext=!referenceRoot&&!excluded&&(context||hints.Display||localeField);
            bool caption=!excluded && !actionContext && (hints.Caption && !(scriptLabel && name.Equals("labelText",StringComparison.OrdinalIgnoreCase))||captionArray && name is ("Array" or "data"));
            if(field.TemplateField.ValueType==AssetValueType.String)
            {
                string value=field.AsString;
                if(textContext || caption && CaptionValue(value))
                    foreach(string part in SerializedDialogueText.VisibleParts(value))selected.AddValue(family,locale,part,location:path);
                return;
            }
            if(excluded)return;
            bool strings=false,branch=false;
            foreach(var child in field.Children)
            {
                if(child.TemplateField.ValueType==AssetValueType.String)
                {
                    strings=true;
                    var n=child.TemplateField.Name;
                    if(n.Equals("sourceLanguage",StringComparison.OrdinalIgnoreCase)||
                        n.Equals("originalLanguage",StringComparison.OrdinalIgnoreCase)||
                        n.Equals("baseLanguage",StringComparison.OrdinalIgnoreCase))
                        selected.SetOriginalLanguage(family,child.AsString);
                }
                else if(child.Children.Count>0||child.TemplateField.ValueType==AssetValueType.ManagedReferencesRegistry)branch=true;
            }
            if(!strings&&!branch)
            {
                if(field.Children.Count>leafBudget-leaves){leaves=leafBudget+1;incomplete("文本字段数量超过本次读取上限");return;}
                leaves+=field.Children.Count;return;
            }
            var paired=strings?UnityTextResourceLanguageSelection.PairedStringFields(field.Children.Where(child=>child.TemplateField.ValueType==AssetValueType.String).Select(child=>child.TemplateField.Name)):null;
            static bool LocaleField(AssetTypeValueField child)
            {
                string name=child.FieldName.TrimStart('_');
                if(name.StartsWith("m_",StringComparison.OrdinalIgnoreCase))name=name[2..];
                return name.Equals("locale",StringComparison.OrdinalIgnoreCase)||name.Equals("language",StringComparison.OrdinalIgnoreCase)
                    ||name.Equals("languageCode",StringComparison.OrdinalIgnoreCase)||name.Equals("culture",StringComparison.OrdinalIgnoreCase);
            }
            foreach(var child in field.Children.Where(LocaleField))
            {
                // Serialized enum wrappers may contain an obsolete name and an index as well.
                // Only the current symbolic value establishes the language of sibling text.
                var key=child.TemplateField.ValueType==AssetValueType.String?child:child.Children.FirstOrDefault(v=>
                    v.TemplateField.ValueType==AssetValueType.String && v.FieldName.Equals("enumValueName",StringComparison.OrdinalIgnoreCase));
                if(key!=null)locale=UnityTextResourceLanguageSelection.DeclaredLocale(key.AsString);
            }
            bool localeColumns=false;
            if(field.Children.Count>=2)
            {
                string? first=null;
                foreach(var child in field.Children)
                {
                    if(Hints(selected,child.FieldName).Locale is not {} code)continue;
                    if(first!=null&&first!=code){localeColumns=true;break;}
                    first=code;
                }
            }
            int index=0;foreach(var child in field.Children)
            {
                if(LocaleField(child)||actionContext&&UnityTextResourceLanguageSelection.IsActionArguments(child.TemplateField.Name)){index++;continue;}
                if(paired is not null&&paired.TryGetValue(child.TemplateField.Name,out bool original)&&child.TemplateField.ValueType==AssetValueType.String)
                {if(original)selected.AddValue(family,null,child.AsString,true,path+"/"+child.FieldName);else if(locale is not null)selected.AddValue(family,locale,child.AsString,location:path+"/"+child.FieldName);continue;}
                if(nodes>=branchBudget||leaves>leafBudget){incomplete("文本字段数量超过本次读取上限");break;}
                Visit(child,textContext,family,locale,depth+1,path:path+"/"+child.FieldName+"["+index+++"]",actionContext:actionContext,localeField:localeColumns&&Hints(selected,child.FieldName).Locale is not null,captionArray:caption,scriptLabel:scriptLabel);
            }
        }
        Visit(value,context,family);
    }
    internal static bool ReadLocalizedTable(AssetTypeValueField value,UnityLocalizedTableSelection selected,CancellationToken cancellation,Action? incomplete=null)
    {
        var locale=value.Children.FirstOrDefault(c=>c.FieldName=="m_LocaleId");
        var rows=value.Children.FirstOrDefault(c=>c.FieldName=="m_TableData");
        if(locale is null||rows is null||locale.TemplateField.Type!="LocaleIdentifier")return false;
        var code=locale.Children.FirstOrDefault(c=>c.FieldName=="m_Code"&&c.TemplateField.ValueType==AssetValueType.String);
        string? declared=code?.AsString;selected.ObserveLocale(declared);
        string table=value.Children.FirstOrDefault(c=>c.FieldName=="m_Name"&&c.TemplateField.ValueType==AssetValueType.String)?.AsString??"";
        string suffix="_"+declared;
        string collection=declared?.Length>0&&table.EndsWith(suffix,StringComparison.OrdinalIgnoreCase)?table[..^suffix.Length]:"";
        void Visit(AssetTypeValueField field,int depth,string path)
        {
            cancellation.ThrowIfCancellationRequested();if(depth>64){incomplete?.Invoke();return;}if(field.IsDummy)return;
            if(collection.Length>0&&field.Children.FirstOrDefault(c=>c.FieldName=="m_Id") is {} id&&id.TemplateField.ValueType==AssetValueType.Int64
                &&field.Children.FirstOrDefault(c=>c.FieldName=="m_Localized"&&c.TemplateField.ValueType==AssetValueType.String) is {} localized)
                selected.AddEntry(GameNativeLocalization.Locale(declared!),collection+"/"+id.AsLong.ToString(System.Globalization.CultureInfo.InvariantCulture),localized.AsString);
            if(field.TemplateField.ValueType==AssetValueType.String)
            {if(field.FieldName=="m_Localized")selected.Add(declared,field.AsString,path);return;}
            int index=0;foreach(var child in field.Children)Visit(child,depth+1,path+"/"+child.FieldName+"["+index+++"]");
        }
        Visit(rows,0,"/m_TableData");return true;
    }
    internal static bool ReadSharedTableMetadata(AssetTypeValueField value,CancellationToken cancellation,Action<string> incomplete)
    {
        // SharedTableData stores key ids and editor metadata. Localized display
        // values live in the separate StringTables read above. Walking tens of
        // thousands of Comment references cannot discover more display text.
        var entries=value.Children.FirstOrDefault(c=>c.FieldName=="m_Entries");
        var collection=value.Children.FirstOrDefault(c=>c.FieldName=="m_TableCollectionName");
        var guid=value.Children.FirstOrDefault(c=>c.FieldName=="m_TableCollectionNameGuidString");
        var metadata=value.Children.FirstOrDefault(c=>c.FieldName=="m_Metadata");
        if(entries?.TypeName!="SharedTableEntry"||collection?.TemplateField.ValueType!=AssetValueType.String||
            guid?.TemplateField.ValueType!=AssetValueType.String||!Guid.TryParse(guid.AsString,out _)||metadata?.TypeName!="MetadataCollection")return false;
        var known=new HashSet<string>(StringComparer.Ordinal){"m_GameObject","m_Enabled","m_Script","m_Name","m_TableCollectionName","m_TableCollectionNameGuidString","m_Entries","m_Metadata","m_KeyGenerator","references"};
        if(value.Children.Any(c=>!known.Contains(c.FieldName)))return false;
        var registry=value.Children.FirstOrDefault(c=>c.FieldName=="references");
        if(registry is not null&&registry.TemplateField.ValueType!=AssetValueType.ManagedReferencesRegistry)return false;
        var references=registry?.Value?.AsManagedReferencesRegistry?.references;
        if(registry is not null&&references is null)
        {incomplete("共享本地化键表的元数据结构未能完整读取");return true;}
        if(references is not null)
            foreach(var reference in references)
            {
                cancellation.ThrowIfCancellationRequested();
                bool knownMetadata=reference.type is {AsmName:"Unity.Localization",Namespace:"UnityEngine.Localization.Metadata",ClassName:"Comment"}||
                    reference.type is {AsmName:"Unity.Localization",Namespace:"UnityEngine.Localization.Tables",ClassName:"DistributedUIDGenerator"};
                if(!knownMetadata||reference.data is not {IsDummy:false})
                {incomplete("共享本地化键表含尚未识别的元数据；未将键或注释当作显示文字");break;}
            }
        return true;
    }
    internal static bool IsDisplayText(string value)=>value.Length is >=1 and <=6000&&Regex.IsMatch(value,@"\p{L}")&&!Regex.IsMatch(value,@"^(?:[a-z]+://|[\w./\\-]+\.(?:png|jpg|jpeg|wav|ogg|mp3|json|prefab|asset|dll)|[A-F\d]{16,})$",RegexOptions.IgnoreCase)&&!value.Contains('\0')&&EmbeddedSourceLanguagePolicy.Identify(value).Length>0;
    private static IEnumerable<string> CandidateFiles(string data,CancellationToken cancellation,Action incomplete)=>SafeFiles(data,cancellation,incomplete).Where(path=>AssetCandidate.IsMatch(Path.GetFileName(path)));
    internal static IEnumerable<string> SafeFiles(string root,CancellationToken cancellation,Action incomplete,int entryLimit=100000)
    {
        var queue=new Queue<string>();queue.Enqueue(root);int count=0;
        while(queue.Count>0)
        {
            cancellation.ThrowIfCancellationRequested();string folder=queue.Dequeue();
            foreach(var path in Directory.EnumerateFileSystemEntries(folder))
            {
                cancellation.ThrowIfCancellationRequested();if(++count>entryLimit){incomplete();yield break;}
                var attributes=File.GetAttributes(path);if((attributes&FileAttributes.ReparsePoint)!=0){incomplete();continue;}
                if((attributes&FileAttributes.Directory)!=0){if(!new[]{"Managed","il2cpp_data","Plugins","MonoBleedingEdge"}.Contains(Path.GetFileName(path),StringComparer.OrdinalIgnoreCase))queue.Enqueue(path);}else yield return path;
            }
        }
    }
    internal static void ReadTextResource(string name,string body,Action<string> add,CancellationToken cancellation)
        =>ReadTextResource(name,body,add,cancellation,SourceLanguageMode.Auto);
    internal static void ReadTextResource(string name,string body,Action<string> add,CancellationToken cancellation,SourceLanguageMode sourceLanguage,string preferredLanguage="")
    {
        var selected=new UnityTextResourceLanguageSelection(sourceLanguage,preferredLanguage);
        selected.Read(name,body,cancellation);
        selected.Complete(add);
    }
    internal static IEnumerable<string[]> Delimited(string input,char separator)
    {
        var row=new List<string>();var value=new StringBuilder();bool quote=false;
        for(int i=0;i<input.Length;i++)
        {
            char c=input[i];if(c=='"'){if(quote&&i+1<input.Length&&input[i+1]=='"'){value.Append('"');i++;}else quote=!quote;}
            else if(!quote&&c==separator){row.Add(value.ToString());value.Clear();}
            else if(!quote&&c=='\n'){row.Add(value.ToString().TrimEnd('\r'));value.Clear();yield return row.ToArray();row.Clear();}
            else value.Append(c);
        }
        if(value.Length>0||row.Count>0){row.Add(value.ToString().TrimEnd('\r'));yield return row.ToArray();}
    }
}

