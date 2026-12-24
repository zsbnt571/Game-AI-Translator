using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class OfflineResourceCatalog181
{
    internal const string Boundary="支持结构化资源提取、预译和记录导出；游戏内取词及译文回填尚未接入，导出文件不是可安装补丁。";
    internal const string Saved="预译记录已保存，可导出；此引擎尚未接入游戏内替换。";
    internal static bool Supports(GameInfo game)=>ChoiceBook.IsBook(game) || game.Engine is "Java" or "Source" || ScenarioCatalog.Supports(game.Engine);
    private static bool Jar(string file)
    {
        try
        {
            using var input=File.OpenRead(file);using var zip=new ZipArchive(input,ZipArchiveMode.Read);
            if(zip.Entries.Count>100000||zip.GetEntry("META-INF/MANIFEST.MF") is null)return false;
            var code=zip.Entries.FirstOrDefault(e=>e.FullName.EndsWith(".class",StringComparison.Ordinal)&&e.Length is >=8 and <16*1024*1024);
            if(code is null)return false;using var s=code.Open();Span<byte> magic=stackalloc byte[4];s.ReadExactly(magic);
            return BinaryPrimitives.ReadUInt32BigEndian(magic)==0xcafebabe;
        }
        catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){return false;}
    }
    internal static string? Detect(string exe)
    {
        string root=Path.GetDirectoryName(Path.GetFullPath(exe))!;
        if(Directory.EnumerateFiles(root,"*.jar").Take(16).Any(Jar))return "Java";
        // Source roots carry gameinfo plus a real VPK directory header or engine.
        foreach(string directory in Directory.EnumerateDirectories(root).Take(128).Prepend(root))
        {
            if((File.GetAttributes(directory)&FileAttributes.ReparsePoint)!=0)continue;
            string info=Path.Combine(directory,"gameinfo.txt");if(!File.Exists(info)||new FileInfo(info).Length>1024*1024)continue;
            if(!Regex.IsMatch(File.ReadAllText(info),@"\bGameInfo\b",RegexOptions.IgnoreCase))continue;
            foreach(string vpk in Directory.EnumerateFiles(directory,"*_dir.vpk").Take(16))
            {using var stream=File.OpenRead(vpk);Span<byte> header=stackalloc byte[8];if(stream.Read(header)==8&&BinaryPrimitives.ReadUInt32LittleEndian(header)==0x55aa1234&&BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) is 1 or 2)return "Source";}
            if(File.Exists(Path.Combine(root,"bin","engine.dll")))return "Source";
        }
        return null;
    }

    private const int MaxMember=16*1024*1024;
    private static string Decode(byte[] raw,out string encoding)
    {
        encoding="utf-8";
        if(raw.AsSpan().StartsWith(new byte[]{255,254})){encoding="utf-16le";return new UnicodeEncoding(false,true,true).GetString(raw,2,raw.Length-2);}
        if(raw.AsSpan().StartsWith(new byte[]{254,255})){encoding="utf-16be";return new UnicodeEncoding(true,true,true).GetString(raw,2,raw.Length-2);}
        return new UTF8Encoding(false,true).GetString(raw).TrimStart('\ufeff');
    }
    internal static RpgTextCatalogResult Read(GameInfo game,CancellationToken token,SourceLanguageMode mode,string preferred="")
    {
        if(ChoiceBook.IsBook(game))return ChoiceBook.Read(game,token,preferred);
        if(ScenarioCatalog.Supports(game.Engine))return ScenarioCatalog.Read(game,token,mode,preferred);
        string root=Path.GetDirectoryName(Path.GetFullPath(game.ExePath))!;
        var selected=new UnityTextResourceLanguageSelection(mode,preferred);var origins=new CatalogOrigins();var issues=new List<CatalogReadIssue>();int files=0;long bytes=0;
        string currentFile="",member="",hash="",encoding="",kind="";
        UnityScanCheckpoint182? checkpoint=null;
        void Issue(string file,string reason,CatalogIssueKind type=CatalogIssueKind.Unsupported){checkpoint?.Record(new("issue",[file,reason,type.ToString()]));if(issues.Count<256)issues.Add(new(type,file,reason));}
        selected.ObserveOrigin=(_,location,text,locale)=>origins.Add(new(text,currentFile,member+location,hash,kind,encoding,member,locale??""));
        var timer=System.Diagnostics.Stopwatch.StartNew();
        void Budget(int size){token.ThrowIfCancellationRequested();bytes+=size;if(bytes>512L*1024*1024||timer.Elapsed.TotalSeconds>60)throw new CatalogLimitException();}
        string FileHash(string path){using var s=File.OpenRead(path);using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);byte[] buffer=new byte[65536];int n;while((n=s.Read(buffer))>0){token.ThrowIfCancellationRequested();h.AppendData(buffer,0,n);}return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();}
        void ReadSource(string label,byte[] raw)
        {
            Budget(raw.Length);files++;member=label;string? locale=SourceLocale(label);if(locale is null){Issue(label,"资源语言未识别，未与其他语言合并");return;}
            string family=Regex.Replace(label,@"_[a-z]+\.(?:txt|dat)$","_{locale}",RegexOptions.IgnoreCase);
            if(label.EndsWith(".dat",StringComparison.OrdinalIgnoreCase))
            {
                encoding="utf-16le";kind="source-vccd";
                foreach(var row in Captions(raw,token))selected.AddValue(family,locale,row.Text,location:"/crc:"+row.Crc.ToString("x8")+"/record:"+row.Index);
            }
            else
            {
                string body=Decode(raw,out encoding);kind="source-keyvalues";
                foreach(var row in KeyValues(body,token))
                {
                    if(row.Key.StartsWith("[english]",StringComparison.OrdinalIgnoreCase))continue;
                    selected.AddValue(family,locale,row.Text,location:"/Tokens/"+StructuredResource181.Pointer(row.Key)+"/record:"+row.Index+(row.Condition.Length>0?"/condition:"+StructuredResource181.Pointer(row.Condition):""));
                }
            }
        }
        bool Candidate(string name)=>Regex.IsMatch(name,@"(?:^|[/\\])resource[/\\].*_[a-z]+\.(txt|dat)$",RegexOptions.IgnoreCase)&&SourceLocale(name) is not null;
        try
        {
            var paths=UnityEmbeddedCatalog.SafeFiles(root,token,()=>Issue("目录","文件遍历未完成",CatalogIssueKind.Incomplete)).ToArray();
            string dependencies="offline182.1|"+mode+"|"+preferred+"|"+CatalogPersistence182.Stamp(paths.Where(p=>p.EndsWith(".vpk",StringComparison.OrdinalIgnoreCase)).Select(p=>{var f=new FileInfo(p);return new CatalogPersistence182.Input(p,f.Length,f.LastWriteTimeUtc.Ticks);}));
            checkpoint=new(dependencies,()=>new(currentFile,member,kind,hash,encoding),(at,e)=>
            {
                currentFile=at.File;member=at.Container;kind=at.Location;hash=at.Hash;encoding=at.Context;var a=e.Values;
                switch(e.Kind)
                {
                    case "value":selected.AddValue(a[0],a[1].Length>0?a[1]:null,a[2],e.Flag,a[3]);break;
                    case "metadata":selected.ResourceMetadata(a[0],a[1].Length>0?a[1]:null,a[2].Length>0?a[2]:null);break;
                    case "language":selected.SetOriginalLanguage(a[0],a[1]);break;
                    case "issue":Issue(a[0],a[1],Enum.Parse<CatalogIssueKind>(a[2]));break;
                }
            });selected.Journal=checkpoint.Record;
            if(game.Engine=="Java")foreach(string path in paths.Where(p=>p.EndsWith(".jar",StringComparison.OrdinalIgnoreCase)))
            {
                token.ThrowIfCancellationRequested();currentFile=Path.GetRelativePath(root,path);using var guard=File.OpenRead(path);
                try
                {
                    using var zip=new ZipArchive(guard,ZipArchiveMode.Read,true);if(zip.Entries.Count>100000){Issue(currentFile,"JAR 条目数超过上限",CatalogIssueKind.Limited);continue;}
                    var entries=zip.Entries.Where(e=>Regex.IsMatch(e.FullName,@"(?:^|/)(?:localization|localisation|languages?|locales?|i18n)/.+\.json$",RegexOptions.IgnoreCase)).ToArray();
                    if(entries.Length==0)continue;hash=FileHash(path);kind="java-localization-json";
                    foreach(var entry in entries)
                    {
                        token.ThrowIfCancellationRequested();if(entry.FullName.Split('/').Any(p=>p is ".." or ".")||entry.FullName.StartsWith('/')||entry.FullName.Contains('\\')){Issue(currentFile,"JAR 资源路径无效");continue;}
                        string? locale=UnityTextResourceLanguageSelection.ResourceLocale(entry.FullName);
                        if(locale is null){Issue(currentFile+"::"+entry.FullName,"本地化目录语言未识别，未猜测为当前源语言");continue;}
                        string? requested=preferred.Length>0?preferred:UnityTextResourceLanguageSelection.RequestedLanguage(mode);
                        if(requested is not null&&locale!=requested)continue;
                        if(entry.Length>MaxMember||entry.Length<0){Issue(currentFile+"::"+entry.FullName,"JAR 文本条目超过读取上限",CatalogIssueKind.Limited);continue;}
                        if(checkpoint.Begin(path,"jar|"+entry.FullName,out int restored,token)){files+=restored;continue;}
                        currentFile=Path.GetRelativePath(root,path);kind="java-localization-json";
                        Budget((int)entry.Length);member=entry.FullName;using var stream=entry.Open();byte[] raw=new byte[(int)entry.Length];stream.ReadExactly(raw);if(stream.ReadByte()!=-1)throw new InvalidDataException("成员长度不符");
                        string body=Decode(raw,out encoding);selected.Read(entry.FullName,body,token,(type,reason)=>Issue(currentFile+"::"+entry.FullName,reason,type));files++;checkpoint.Commit(path,1,token);
                    }
                }
                catch(Exception ex)when(ex is IOException or InvalidDataException or DecoderFallbackException){Issue(currentFile,"JAR 资源读取失败，未执行归档中的代码",CatalogIssueKind.Failed);}
            }
            else
            {
                foreach(string path in paths.Where(p=>Candidate(Path.GetRelativePath(root,p))))
                {
                    token.ThrowIfCancellationRequested();currentFile=Path.GetRelativePath(root,path);
                    if(checkpoint.Begin(path,"source-loose",out int restored,token)){files+=restored;continue;}
                    try{using var guard=File.OpenRead(path);if(guard.Length>MaxMember){Issue(currentFile,"字幕资源超过读取上限",CatalogIssueKind.Limited);continue;}hash=FileHash(path);ReadSource(currentFile,File.ReadAllBytes(path));checkpoint.Commit(path,1,token);}
                    catch(Exception ex)when(ex is IOException or InvalidDataException or DecoderFallbackException){Issue(currentFile,"字幕资源结构未能完整读取",CatalogIssueKind.Failed);}
                }
                foreach(string path in paths.Where(p=>p.EndsWith("_dir.vpk",StringComparison.OrdinalIgnoreCase)))
                {
                    token.ThrowIfCancellationRequested();currentFile=Path.GetRelativePath(root,path);
                    try
                    {
                        using var guard=File.OpenRead(path);var archive=VpkDirectory(path,token);var relevant=archive.Entries.Where(e=>Candidate(e.Name)).ToArray();if(relevant.Length==0)continue;
                        hash=FileHash(path);
                        foreach(var entry in relevant){if(checkpoint.Begin(path,"source-vpk|"+entry.Name,out int restored,token)){files+=restored;continue;}currentFile=Path.GetRelativePath(root,path);ReadSource(entry.Name,ReadVpk(path,archive,entry,token));checkpoint.Commit(path,1,token);}
                    }
                    catch(Exception ex)when(ex is IOException or InvalidDataException or DecoderFallbackException){Issue(currentFile,"VPK 字幕资源未能完整读取",CatalogIssueKind.Failed);}
                }
            }
        }
        catch(CatalogLimitException){Issue("文本目录","达到资源扫描上限，已保留完成部分",CatalogIssueKind.Limited);}
        token.ThrowIfCancellationRequested();
        var result=UnityEmbeddedCatalog.CompleteSelection(selected,new UnityLocalizedTableSelection(mode,preferred),mode,files,issues.Select(i=>i.Source+"："+i.Reason),issues.Count==0,issues,preferred);
        var admitted=result.Texts.ToHashSet(StringComparer.Ordinal);
        return result with{Origins=origins.Items.Where(o=>admitted.Contains(o.Text)&&(o.Language.Length==0||o.Language==result.SelectedLanguage)).ToArray(),OriginsTruncated=origins.Truncated};
    }
    private sealed class CatalogLimitException:Exception;
    private static string? SourceLocale(string name)
    {
        var m=Regex.Match(name,@"_([a-z]+)\.(?:txt|dat)$",RegexOptions.IgnoreCase);if(!m.Success)return null;
        string word=m.Groups[1].Value.ToLowerInvariant();return UnityTextResourceLanguageSelection.Locale(word)??(word switch{"brazilian"=>"pt","latam"=>"es","italian"=>"it","polish"=>"pl","turkish"=>"tr","ukrainian"=>"uk","czech"=>"cs","hungarian"=>"hu","dutch"=>"nl","swedish"=>"sv","finnish"=>"fi","danish"=>"da","norwegian"=>"no","romanian"=>"ro","thai"=>"th","vietnamese"=>"vi","arabic"=>"ar",_=>null});
    }

    internal sealed record TokenRow(string Key,string Text,int Index,string Condition);
    internal static TokenRow[] KeyValues(string text,CancellationToken token)
    {
        var parts=new List<string>();int at=0;
        while(at<text.Length)
        {
            token.ThrowIfCancellationRequested();char c=text[at];if(char.IsWhiteSpace(c)){at++;continue;}
            if(c=='/'&&at+1<text.Length&&text[at+1]=='/'){int end=text.IndexOf('\n',at);at=end<0?text.Length:end+1;continue;}
            if(c is '{' or '}'){parts.Add(c.ToString());at++;continue;}
            if(c=='"')
            {
                var value=new StringBuilder();at++;bool closed=false;
                while(at<text.Length){c=text[at++];if(c=='"'){closed=true;break;}if(c=='\\'&&at<text.Length&&"\\\"ntr".Contains(text[at])){c=text[at++];value.Append(c switch{'n'=>'\n','t'=>'\t','r'=>'\r',_=>c});}else value.Append(c);}
                if(!closed)throw new InvalidDataException("未闭合的字符串");parts.Add(value.ToString());
            }
            else{int start=at;while(at<text.Length&&!char.IsWhiteSpace(text[at])&&text[at] is not ('{' or '}'))at++;parts.Add(text[start..at]);}
            if(parts.Count>1_000_000)throw new InvalidDataException("键值条目超限");
        }
        var rows=new List<TokenRow>();int startTokens=parts.FindIndex(p=>p.Equals("Tokens",StringComparison.OrdinalIgnoreCase));
        if(startTokens<0||startTokens+1>=parts.Count||parts[startTokens+1]!="{")throw new InvalidDataException("无 Tokens 字典");
        int i=startTokens+2;
        while(i<parts.Count&&parts[i]!="}")
        {
            token.ThrowIfCancellationRequested();if(i+1>=parts.Count||parts[i] is "{" or "}"||parts[i+1] is "{" or "}")throw new InvalidDataException("Tokens 结构无效");
            string key=parts[i++],value=parts[i++],conditions="";
            while(i<parts.Count&&Regex.IsMatch(parts[i],@"^\[!?\$"))conditions+=parts[i++];
            rows.Add(new(key,value,rows.Count,conditions));
        }
        if(i>=parts.Count)throw new InvalidDataException("Tokens 未闭合");return rows.ToArray();
    }
    internal sealed record CaptionRow(uint Crc,string Text,int Index);
    internal static CaptionRow[] Captions(byte[] raw,CancellationToken token)
    {
        uint U(int at){if(at<0||at>raw.Length-4)throw new InvalidDataException();return BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(at,4));}
        if(U(0)!=0x44434356||U(4)!=1)throw new InvalidDataException("VCCD 版本未支持");
        uint blocks=U(8),blockSize=U(12),count=U(16),data=U(20);
        if(count>500000||blockSize==0||data<24L+12L*count||data+(ulong)blocks*blockSize>(ulong)raw.Length)throw new InvalidDataException("VCCD 数据范围无效");
        var result=new List<CaptionRow>();var utf16=new UnicodeEncoding(false,false,true);
        for(int i=0;i<count;i++)
        {
            token.ThrowIfCancellationRequested();int at=24+i*12;uint crc=U(at),block=U(at+4);int offset=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at+8,2)),length=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(at+10,2));
            if(block>=blocks||offset+(long)length>blockSize||length%2!=0)throw new InvalidDataException("VCCD 字符串范围无效");
            int pos=checked((int)(data+(ulong)block*blockSize+(uint)offset));result.Add(new(crc,utf16.GetString(raw,pos,length).TrimEnd('\0'),i));
        }
        return result.ToArray();
    }
    internal sealed record VpkEntry(string Name,uint Crc,ushort Archive,uint Offset,uint Length,byte[] Preload);
    internal sealed record VpkIndex(int HeaderBytes,int TreeBytes,VpkEntry[] Entries);
    internal static VpkIndex VpkDirectory(string path,CancellationToken token)
    {
        using var s=File.OpenRead(path);using var r=new BinaryReader(s,Encoding.UTF8,true);
        if(r.ReadUInt32()!=0x55aa1234)throw new InvalidDataException();uint version=r.ReadUInt32(),size=r.ReadUInt32();if(version is not (1 or 2)||size>64*1024*1024)throw new InvalidDataException();
        int header=version==1?12:28;s.Position=header;if(header+(long)size>s.Length)throw new InvalidDataException();byte[] tree=r.ReadBytes((int)size);
        using var t=new MemoryStream(tree,false);using var b=new BinaryReader(t,new UTF8Encoding(false,true));
        string Z(){var bytes=new List<byte>();while(true){byte next=b.ReadByte();if(next==0)break;if(bytes.Count>2048)throw new InvalidDataException();bytes.Add(next);}return new UTF8Encoding(false,true).GetString(bytes.ToArray());}
        var entries=new List<VpkEntry>();
        while(true){string ext=Z();if(ext.Length==0)break;while(true){string dir=Z();if(dir.Length==0)break;while(true){token.ThrowIfCancellationRequested();string name=Z();if(name.Length==0)break;
            uint crc=b.ReadUInt32();ushort preload=b.ReadUInt16(),archive=b.ReadUInt16();uint offset=b.ReadUInt32(),length=b.ReadUInt32();if(b.ReadUInt16()!=65535||t.Position+preload>t.Length)throw new InvalidDataException();
            string full=(dir==" "?"":dir+"/")+name+(ext==" "?"":"."+ext);if(full.Contains('\\')||full.Contains(':')||full.StartsWith('/')||full.Split('/').Any(x=>x is ".." or "."))throw new InvalidDataException();
            entries.Add(new(full,crc,archive,offset,length,b.ReadBytes(preload)));if(entries.Count>1_000_000)throw new InvalidDataException();
        }}}
        return new(header,(int)size,entries.ToArray());
    }
    internal static byte[] ReadVpk(string path,VpkIndex index,VpkEntry entry,CancellationToken token)
    {
        if(entry.Length+entry.Preload.Length>MaxMember)throw new InvalidDataException();
        string source=entry.Archive==0x7fff?path:path[..^8]+"_"+entry.Archive.ToString("D3")+".vpk";
        if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        long offset=(entry.Archive==0x7fff?index.HeaderBytes+(long)index.TreeBytes:0)+entry.Offset;
        using var s=File.OpenRead(source);if(offset<0||offset+entry.Length>s.Length)throw new InvalidDataException();s.Position=offset;
        byte[] result=new byte[entry.Preload.Length+entry.Length];entry.Preload.CopyTo(result,0);s.ReadExactly(result.AsSpan(entry.Preload.Length));
        uint crc=0xffffffff;for(int i=0;i<result.Length;i++){if((i&65535)==0)token.ThrowIfCancellationRequested();crc^=result[i];for(int bit=0;bit<8;bit++)crc=(crc>>1)^((crc&1)==0?0:0xedb88320);}if(~crc!=entry.Crc)throw new InvalidDataException("VPK CRC 不符");return result;
    }
}
