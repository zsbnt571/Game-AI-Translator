namespace ScreenshotTranslationUiTester;

internal static partial class UnityFrameworkText
{
    private const string Elements="UnityEngine.UIElements.";
    internal static bool Caption(string control,string attribute,string raw)
    {
        if(raw.Length is <1 or >6000||string.IsNullOrWhiteSpace(raw)||raw.IndexOfAny(['\0','{','}'])>=0||
            raw.StartsWith("binding:",StringComparison.OrdinalIgnoreCase)||raw.StartsWith("project://",StringComparison.OrdinalIgnoreCase)||
            GameResourcePath.IsColorLiteral(raw)||GameResourcePath.IsFile(raw)||GameResourcePath.IsProgram(raw))return false;
        return attribute switch
        {
            "tooltip" or "tooltip-text"=>control is "VisualElement" or "Label" or "Button" or "TextElement" or "Toggle" or "RadioButton" or "DropdownField" or "TextField" or "Slider" or "Foldout" or "GroupBox" or "Image",
            "placeholder-text" or "placeholderText"=>control is "TextField" or "IntegerField" or "FloatField",
            "label"=>control is "TextField" or "Slider" or "SliderInt" or "Toggle" or "DropdownField" or "RadioButton" or "RadioButtonGroup" or "IntegerField" or "FloatField" or "EnumField",
            "text"=>control is "Label" or "Button" or "TextElement" or "Toggle" or "RadioButton" or "Foldout" or "GroupBox",
            _=>false
        };
    }

    // A flat attribute table alternates key/value. Do not shift the pairs
    // after a missing property or accept data binding and USS identifiers.
    private static bool Panel(Node root,Action<string,string?,string> add,CancellationToken token,Action<string> incomplete)
    {
        var source=root.Child("m_VisualElementAssets");
        if(!source.Exists)return false;
        bool matched=false;
        int count=0;
        foreach(var (_,row) in source.Children())
        {
            token.ThrowIfCancellationRequested();
            if(++count>25000){incomplete("UI 元素超过读取上限");return true;}
            string? kind=row.Child("m_FullTypeName").Text;
            if(kind==null||!kind.StartsWith(Elements,StringComparison.Ordinal))continue;
            string control=kind[Elements.Length..];
            matched=true;
            var fields=row.Child("m_Properties").Children().Take(513).Select(it=>it.Value.Text).ToArray();
            if(fields.Length%2!=0||fields.Length>512||fields.Any(x=>x is null))
            {incomplete("UI 属性表缺项，已跳过该控件");continue;}
            var seen=new HashSet<string>(StringComparer.Ordinal);
            bool ambiguous=false;
            for(int i=0;i<fields.Length;i+=2)if(!seen.Add(fields[i]!)){ambiguous=true;break;}
            if(ambiguous){incomplete("UI 属性重复，已跳过该控件");continue;}
            string path="/m_VisualElementAssets/"+(count-1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            for(int i=0;i<fields.Length;i+=2)
                if(Caption(control,fields[i]!,fields[i+1]!))add(fields[i+1]!,null,path+"/m_Properties/"+fields[i]);
            var serialized=row.Child("m_SerializedData");
            foreach(var (key,value) in serialized.Children())
            {
                token.ThrowIfCancellationRequested();
                if(key is not ("text" or "label" or "tooltip" or "placeholderText")||seen.Contains(key)||value.Text is not {} text)continue;
                if(Caption(control,key,text))add(text,null,path+"/m_SerializedData/"+key);
            }
        }
        return matched;
    }
}
