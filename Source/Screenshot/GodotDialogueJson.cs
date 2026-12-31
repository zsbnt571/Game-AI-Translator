using System.Text.Json;

namespace ScreenshotTranslationUiTester;

// Godot accepts trailing commas. Some dialogue exporters also pad numeric
// event indices. Do not repair strings, comments, escapes or arbitrary JSON.
internal static class GodotDialogueJson
{
    internal static JsonDocument Parse(byte[] original,CancellationToken token)
    {
        int first=original.AsSpan().StartsWith(new byte[]{239,187,191})?3:0;
        var options=new JsonDocumentOptions{AllowTrailingCommas=true};
        try{return JsonDocument.Parse(original.AsMemory(first),options);}
        catch(JsonException) when(original.Length<=8*1024*1024)
        {
            byte[]? copy=null;
            bool quoted=false;
            int last=-1;
            for(int i=first;i<original.Length;i++)
            {
                if((i&16383)==0)token.ThrowIfCancellationRequested();
                byte c=original[i];
                if(quoted)
                {
                    if(c=='\\')i++;
                    else if(c=='"'){quoted=false;last=c;}
                    continue;
                }
                if(c=='"'){quoted=true;continue;}
                if(c is 9 or 10 or 13 or 32)continue;
                if(c=='0' && last is ':' or ',' or '[')
                {
                    int start=i;
                    while(i+1<original.Length&&original[i]=='0'&&original[i+1] is >=48 and <=57)i++;
                    if(i>start)
                    {
                        copy??=original.ToArray();
                        copy.AsSpan(start,i-start).Fill(32);
                    }
                }
                last=c;
            }
            if(copy==null)throw;
            return JsonDocument.Parse(copy.AsMemory(first),options);
        }
    }
}
