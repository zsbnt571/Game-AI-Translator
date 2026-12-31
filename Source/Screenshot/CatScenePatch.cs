using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using static ScreenshotTranslationUiTester.ScenarioCatalog;
namespace ScreenshotTranslationUiTester;

internal static partial class CatSceneCatalog
{
    internal const string Boundary="仅替换日文编码可表示的对白。其他句子保留原文，退出自动还原。";
    // Calibration corpus: the same ten everyday UI/dialogue intents in each
    // language. A preflight cannot know how a provider will phrase the lines.
    private static readonly Dictionary<string,string> Calibration = new()
    {
        ["zh-CN"]="新游戏|继续|保存|读取存档|返回|设置|谢谢你。|你还好吗？|明天见。|我们回家吧。",
        ["zh-TW"]="新遊戲|繼續|保存|讀取存檔|返回|設定|謝謝你。|你還好嗎？|明天見。|我們回家吧。",
        ["en"]="New game|Continue|Save|Load game|Back|Settings|Thank you.|Are you okay?|See you tomorrow.|Let's go home.",
        ["ja"]="新しいゲーム|続きから|保存|読み込み|戻る|設定|ありがとう。|大丈夫ですか？|また明日。|家に帰ろう。",
        ["ko"]="새 게임|계속하기|저장|불러오기|뒤로|설정|고마워요.|괜찮아요?|내일 봐요.|집에 가요.",
        ["es"]="Nueva partida|Continuar|Guardar|Cargar partida|Atrás|Configuración|Gracias.|¿Estás bien?|Hasta mañana.|Vamos a casa.",
        ["fr"]="Nouvelle partie|Continuer|Sauvegarder|Charger la partie|Retour|Paramètres|Merci.|Ça va ?|À demain.|Rentrons à la maison.",
        ["de"]="Neues Spiel|Fortsetzen|Speichern|Spiel laden|Zurück|Einstellungen|Danke schön.|Geht es dir gut?|Bis morgen.|Gehen wir nach Hause.",
        ["ru"]="Новая игра|Продолжить|Сохранить|Загрузить|Назад|Настройки|Спасибо.|Всё хорошо?|До завтра.|Пойдём домой.",
        ["pt-BR"]="Novo jogo|Continuar|Salvar|Carregar jogo|Voltar|Configurações|Obrigado.|Tudo bem?|Até amanhã.|Vamos para casa.",
        ["pl"]="Nowa gra|Kontynuuj|Zapisz|Wczytaj grę|Wróć|Ustawienia|Dziękuję.|Wszystko w porządku?|Do jutra.|Chodźmy do domu."
    };

    private static Encoding Strict932()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
    }

    private static bool Encode(Encoding codec,string value,out byte[] bytes)
    {
        try { bytes=codec.GetBytes(value);return codec.GetString(bytes)==value; }
        catch(EncoderFallbackException){bytes=[];return false;}
    }

    internal static int UnwritableSamples(string target)
    {
        var code=TargetLanguageDisplay.CodeFromDisplay(TargetLanguageDisplay.DisplayFromCode(target));
        if(!Calibration.TryGetValue(code,out var examples))return -1;
        var codec=Strict932();
        return examples.Split('|').Count(t=>!Encode(codec,t,out _));
    }

    internal static string Warning(GameInfo game,ApiSettings settings,int? remaining=null)
    {
        if(game.Engine!=Engine||remaining==0)return "";
        int misses=UnwritableSamples(settings.TargetLanguage);
        if(misses<0)return "\n"+UiLanguage.Text(Boundary);
        string name=UiLanguage.Text(UiTargetLanguageDisplay.DisplayFromCode(settings.TargetLanguage));
        string risk=UiLanguage.FormatTemplate("日文编码 CP932。{0} 10 条示例中有 {1} 条无法写入。含不支持字符的整句保留原文，仍可能收费。",name,misses);
        if(remaining is >0)
            risk+=" "+UiLanguage.FormatTemplate("按示例估算，待翻 {0} 句中约 {1} 句写不进。实际数量取决于译文。",remaining.Value,(int)Math.Round(remaining.Value*(misses/10d),MidpointRounding.AwayFromZero));
        return "\n"+risk+"\n"+UiLanguage.Text("简繁中文、韩语、波兰语和带重音的拉丁字母可能无法显示。");
    }

    private static string Single(GameInfo game)
    {
        var root=Path.GetDirectoryName(game.ExePath)!;
        var folders=new[]{root,Path.Combine(root,"int")};
        var files=folders.SelectMany(d=>Find(d,"scene*.int")).Take(2).ToArray();
        if(files.Length!=1||folders.Any(d=>Find(d,"*.cst").Any()))throw new InvalidDataException();
        return files[0];
    }
    internal static bool CanPatch(GameInfo game)
    {
        try
        {
            using var file=File.OpenRead(Single(game));
            if(file.Length>Limit)return false;
            byte[] first=Bytes(file,80);
            int count=Le(first,4);
            if(!first.AsSpan().StartsWith("KIF\0"u8)||count is <=0 or >10000||
                Le(first,72)!=8+72*(count+1))return false;
            file.Position=8+72*count;
            return first.AsSpan(8).SequenceEqual(Bytes(file,72))&&Bytes(file,8).AsSpan().SequenceEqual("CatScene"u8);
        }
        catch(Exception e)when(Recoverable(e)){return false;}
    }
    private static bool Plain(string t)=>!string.IsNullOrWhiteSpace(t)&&t.Length<=6000&&
        !t.Any(c=>char.IsControl(c)||c is '\\' or '[' or ']' or '{' or '}' or '<' or '>' or '\u2028' or '\u2029');
    private static void Set(byte[] data,int index,int n)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(index),n);
    internal static byte[] ReplaceLines(byte[] body,IReadOnlyDictionary<string,string> map)
    {
        var rows=Dialogue(body);
        int index=16+Le(body,8),start=16+Le(body,12);
        var encoding=Strict932();
        var values=new Dictionary<int,byte[]>();
        foreach(var row in rows)
        {
            if(row.Kind!="cat-dialogue"||!Plain(row.Text)||!map.TryGetValue(row.Text.Trim(),out var value)||
                !Plain(value)||value==row.Text)continue;
            if(Encode(encoding,value,out var bytes))values.Add(row.Position,bytes);
        }
        if(values.Count==0)return body;
        var head=body[..start];
        using var result=new MemoryStream();
        result.Write(head);
        for(int i=index;i<start;i+=4)
        {
            int from=start+Le(body,i),to=i+4<start?start+Le(body,i+4):body.Length;
            Set(head,i,(int)result.Length-start);
            if(values.TryGetValue(from+2,out var bytes))
            {
                result.Write(body,from,2);
                result.Write(bytes);
                result.WriteByte(0);
            }
            else result.Write(body,from,to-from);
            if(result.Length>Limit)throw new InvalidDataException();
        }
        var modified=result.ToArray();
        head.CopyTo(modified,0);
        Set(modified,0,modified.Length-16);
        if(Dialogue(modified).Length!=rows.Length)throw new InvalidDataException();
        return modified;
    }
    // This KIF layout repeats each directory record before its member.
    // Require an exact match and retain both copies, the order and all opcodes.
    internal static byte[] Rewrite(byte[] raw,IReadOnlyDictionary<string,string> map,CancellationToken token)
    {
        int count=Le(raw,4);
        if(!raw.AsSpan().StartsWith("KIF\0"u8)||count is <=0 or >10000||raw.Length<8+count*72||raw.Length>Limit)
            throw new InvalidDataException();
        int next=8+count*72,budget=128*1024*1024;
        byte[] index=raw[..next];
        using var output=new MemoryStream();
        output.Write(index);
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=8;i<index.Length;i+=72)
        {
            token.ThrowIfCancellationRequested();
            int size=Le(raw,i+68),offset=Le(raw,i+64),len=Array.IndexOf(raw,(byte)0,i,64)-i;
            if(len<=0||offset!=next+72||size<16||size>raw.Length-offset||
                !raw.AsSpan(i,72).SequenceEqual(raw.AsSpan(next,72)))throw new InvalidDataException();
            var name=new UTF8Encoding(false,true).GetString(raw,i,len);
            if(name.Any(char.IsControl)||name.IndexOfAny(['/', '\\', ':'])>=0||
                !name.EndsWith(".cst",StringComparison.OrdinalIgnoreCase)||!names.Add(name))
                throw new InvalidDataException();
            next=offset+size;
            var payload=raw[offset..next];
            int expanded=Le(payload,12);
            if(!payload.AsSpan().StartsWith("CatScene"u8)||Le(payload,8)!=size-16||expanded is <16 or >Limit||
                (budget-=expanded)<0)throw new InvalidDataException();
            using var stream=new ZLibStream(new MemoryStream(payload,16,size-16),CompressionMode.Decompress);
            var body=Bytes(stream,expanded);
            if(stream.ReadByte()!=-1)throw new InvalidDataException();
            var replacement=ReplaceLines(body,map);
            if(!ReferenceEquals(replacement,body))
            {
                using var packed=new MemoryStream();
                packed.Write(payload,0,16);
                using(var compressor=new ZLibStream(packed,CompressionLevel.Optimal,true))compressor.Write(replacement);
                payload=packed.ToArray();
                Set(payload,8,payload.Length-16);
                Set(payload,12,replacement.Length);
            }
            if(output.Length+72+payload.Length>Limit)throw new InvalidDataException();
            Set(index,i+64,(int)output.Length+72);
            Set(index,i+68,payload.Length);
            output.Write(index,i,72);
            output.Write(payload);
        }
        if(next!=raw.Length)throw new InvalidDataException();
        var result=output.ToArray();
        index.CopyTo(result,0);
        return result;
    }
    internal static void Prepare(GameInfo game,IReadOnlyDictionary<string,string> map,ScenarioFilePatch patch,CancellationToken token)
    {
        var file=Single(game);
        byte[] raw;
        using(var input=File.OpenRead(file))raw=Bytes(input,input.Length);
        patch.Add(file,raw,Rewrite(raw,map,token));
    }
}
