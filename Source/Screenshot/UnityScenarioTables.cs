namespace ScreenshotTranslationUiTester;

internal static partial class UnityFrameworkText
{
    // Utage imports scenario workbooks into a list of string grids. Menus,
    // character settings and script commands also use grids. Only a scenario
    // header and a display row authorize a read. Never interpret an argument.
    private static bool ScenarioBook(Node root,Action<string,string?,string> add,CancellationToken token,Action<string> incomplete)
    {
        var grids=root.Child("importGridList");
        if(!grids.Exists||root.Child("importVersion").Number is not >=0)return false;
        const int maxGrids=4096,maxRows=200000,maxColumns=256,maxCells=2000000;
        int sheet=0,total=0,cellsRead=0;
        bool partial=false;
        foreach(var (_,grid) in grids.Children())
        {
            token.ThrowIfCancellationRequested();
            if(++sheet>maxGrids){partial=true;break;}
            var rows=grid.Child("rows");
            if(!rows.Exists){partial=true;continue;}
            int index=-1,column=-1;
            Dictionary<string,int>? languages=null;
            foreach(var (_,row) in rows.Children())
            {
                token.ThrowIfCancellationRequested();
                if(++total>maxRows){incomplete("剧情工作簿行数超过读取上限");return true;}
                index++;
                var strings=row.Child("strings");
                if(!strings.Exists){partial=true;if(column<0)break;continue;}
                var cells=strings.Children().Take(maxColumns+1).Select(p=>p.Value.Text).ToArray();
                cellsRead+=cells.Length;
                if(cellsRead>maxCells){incomplete("剧情工作簿单元格数超过读取上限");return true;}
                if(cells.Length>maxColumns||cells.Any(c=>c is null))
                {partial=true;if(column<0)break;continue;}
                if(cells.Length==0||cells.All(string.IsNullOrWhiteSpace))continue;
                string command=cells[0]!.Trim().TrimStart('\ufeff');
                if(column<0)
                {
                    // Other sheets (e.g. CharacterName, Texture) are not stories.
                    if(command!="Command")break;
                    if(cells.Count(c=>c=="Text")!=1||cells.Count(c=>c=="Arg1")!=1||
                       cells.Count(c=>c=="Arg2")!=1||cells.Count(c=>c=="Command")!=1)
                    {partial=true;break;}
                    column=System.Array.IndexOf(cells,"Text");
                    languages=new(StringComparer.Ordinal);
                    for(int i=1;i<cells.Length;i++)
                    {
                        string? locale=cells[i] switch
                        {
                            "Simplified-Chinese"=>"zh","Traditional-Chinese"=>"zh-Hant",
                            _=>UnityTextResourceLanguageSelection.Locale(cells[i]!)
                        };
                        if(locale is null)continue;
                        if(!languages.TryAdd(locale,i)){languages[locale]=-1;partial=true;}
                    }
                    continue;
                }
                // Empty command = spoken line or narration. A selection has
                // an authored caption in Text and a branch target in Arg1.
                if(command!=""&&command!="Selection")continue;
                void Cell(int i,string? locale)
                {
                    if(i<0||i>=cells.Length||string.IsNullOrWhiteSpace(cells[i]))return;
                    var raw=cells[i]!;
                    if(raw.Length>6000){partial=true;return;}
                    if(raw.Contains('\0')||!UnityEmbeddedCatalog.IsDisplayText(raw))return;
                    add(raw,locale,$"/importGridList/{sheet-1}/rows/{index}/strings/{i}");
                }
                Cell(column,null);
                foreach(var (code,i) in languages!)Cell(i,code);
            }
        }
        if(partial)incomplete("部分剧情表的表头或单元格无法核对，已保留其他可读行");
        return true;
    }

    // Dialogue System stores a localized version of Dialogue Text as a
    // Localization field (4) whose title is the locale. An ordinary string
    // field called "ja", an actor property or a script is not such a row.
    private static void DialogueLocales(Node[] fields,string path,Action<string,string?,string> add)
    {
        if(!path.Contains("/dialogueEntries/",StringComparison.Ordinal)||fields.Length>1024||
            fields.Count(f=>f.Child("title").Text=="Dialogue Text")!=1)return;
        Dictionary<string,int>? columns=null;
        for(int i=0;i<fields.Length;i++)
        {
            var f=fields[i];
            if(f.Child("type").Number!=4||f.Child("title").Text is not {Length:>0 and <=40} title||
               UnityTextResourceLanguageSelection.Locale(title) is not {} code)continue;
            columns??=new(StringComparer.Ordinal);
            if(!columns.TryAdd(code,i))columns[code]=-1;
        }
        if(columns is null)return;
        foreach(var (locale,i) in columns)
        {
            if(i<0||fields[i].Child("value").Text is not {Length:>0 and <=6000} value)continue;
            foreach(var part in SerializedDialogueText.VisibleParts(value))
                if(UnityEmbeddedCatalog.IsDisplayText(part))add(part,locale,path+"/fields/"+i+"/value");
        }
    }
}
