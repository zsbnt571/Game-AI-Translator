namespace ScreenshotTranslationUiTester;

internal static class RgssPage
{
    internal static bool TryCompose(string page,Func<string,string?> read,out string text)
    {
        text="";
        int pos=page.IndexOf('\n');
        if(pos is <=0 or >50)return false;
        string name=page[..pos].TrimEnd('\r');
        if(name.Length<2||name.Length>49||name[^1] is not (':' or '：')||name.Any(char.IsControl)||name.IndexOfAny(['\\','<','>'])>=0)return false;
        string body=page[(pos+1)..].TrimEnd('\r','\n');
        if(string.IsNullOrWhiteSpace(body)||read(name) is not {Length:>0} label||label.IndexOfAny(['\r','\n'])>=0||
            read(body) is not {Length:>0} line)return false;
        text=label+page[name.Length..(pos+1)]+line+page[(pos+1+body.Length)..];
        return true;
    }
}
