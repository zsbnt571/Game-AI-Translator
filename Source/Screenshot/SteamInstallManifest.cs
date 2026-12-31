using System.Text;

namespace ScreenshotTranslationUiTester;

// Read only the KeyValues subset used by installation manifests. These fields
// select a game, so a comment, a nested depot or a second record must never
// supply or override them. The caller bounds the source file to 64 KiB.
internal sealed class SteamInstallManifest(string text,string folder)
{
    internal bool Matches {get;private set;}
    internal string? AppId {get;private set;}
    internal string? Title {get;private set;}
    private string? install;
    private int position;
    private bool duplicate;

    internal bool Read()
    {
        if(!Word(out var first))return false;
        bool wrapped=Is(first,"AppState");
        if(!wrapped)position=0; // older flat key/value records
        else if(!Consume('{'))return false;
        if(!Fields(0,wrapped))return false;
        Skip();
        return position==text.Length&&!duplicate&&Matches&&AppId!=null;
    }

    private static bool Is(string a,string b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private bool Fields(int depth,bool needsEnd)
    {
        if(depth>16)return false;
        while(true)
        {
            Skip();
            if(position==text.Length)return !needsEnd;
            if(Consume('}'))return needsEnd;
            if(!Word(out var key))return false;
            if(Consume('{'))
            {
                if(depth==0&&(Is(key,"appid")||Is(key,"installdir")||Is(key,"name")))return false;
                if(!Fields(depth+1,true))return false;
                continue;
            }
            if(!Word(out var value))return false;
            if(depth!=0)continue;
            if(Is(key,"installdir"))
            {
                duplicate|=install!=null;
                install=value;
                Matches|=Is(value,folder);
            }
            else if(Is(key,"appid"))
            {
                duplicate|=AppId!=null;
                AppId=value;
            }
            else if(Is(key,"name"))
            {
                duplicate|=Title!=null;
                Title=value;
            }
        }
    }

    private void Skip()
    {
        while(position<text.Length)
        {
            if(char.IsWhiteSpace(text[position])){position++;continue;}
            if(text[position]!='/'||position+1==text.Length||text[position+1]!='/')break;
            while(position<text.Length&&text[position] is not ('\r' or '\n'))position++;
        }
    }
    private bool Consume(char value)
    {
        Skip();
        if(position>=text.Length||text[position]!=value)return false;
        position++;
        return true;
    }
    private bool Word(out string value)
    {
        value="";
        if(!Consume('"'))return false;
        int start=position;
        StringBuilder? decoded=null;
        while(position<text.Length)
        {
            char c=text[position++];
            if(c=='"')
            {
                value=decoded?.ToString()??text[start..(position-1)];
                return true;
            }
            if(char.IsControl(c))return false;
            if(c=='\\'&&position<text.Length&&text[position] is '"' or '\\')
            {
                decoded??=new StringBuilder(text,start,position-start-1,position-start);
                c=text[position++];
            }
            decoded?.Append(c);
        }
        return false;
    }
}
