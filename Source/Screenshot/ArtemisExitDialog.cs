using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// A few Artemis players use a native modal instead of drawing the exit
// question in the script layer. This is not a source of dialogue. Only a
// stock, read-only two-button question can consume the user's label pack.
internal sealed class ArtemisExitDialog(Process player,nint main) : IDisposable
{
    private sealed record Fields(nint Popup,nint Body,nint Ok,nint Cancel,uint Thread);
    private sealed record Change(Fields Target,string Title,string Body,string NewTitle,string NewBody);
    private readonly object gate=new();
    private Change? change;
    private bool enabled,disposed;
    private long nextPoll;
    private Dictionary<string,string> labels=new(StringComparer.Ordinal);

    // Validate both columns from the embedded data, even when the outgoing
    // profile has already filtered the selected packs and local overrides.
    private static readonly Lazy<Dictionary<string,string>> approved=new(()=>
        TranslationLibrary.Packs(new TranslationLibraryDocument())
            .Where(p=>p.Id is "common-ja-zh" or "menu-labels-ja-zh" or "menu-labels-en-zh")
            .SelectMany(p=>p.Terms).Where(p=>MenuControlLabels.DialogSource(p.Key))
            .ToDictionary(p=>p.Key.ToLowerInvariant(),p=>p.Value,StringComparer.Ordinal));

    internal static Dictionary<string,string> ForPrompt(IReadOnlyDictionary<string,string> selected)
    {
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var (key,text) in approved.Value)
            if(selected.GetValueOrDefault(key)==text)result.Add(key,text);
        if(result.Count==1&&result.ContainsKey(MenuControlLabels.DialogCaption))result.Clear();
        return result;
    }

    internal static Dictionary<string,string> Read(JsonObject? json)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        if(json==null||json.Count>approved.Value.Count)return values;
        foreach(var (key,node) in json)
            if(node is JsonValue item&&item.TryGetValue<string>(out var value)&&value!=null)values[key]=value;
        return ForPrompt(values);
    }

    internal static string? Translate(IReadOnlyDictionary<string,string> rows,string original)
    {
        var text=original.EndsWith("\r\n",StringComparison.Ordinal)?original[..^2]:original;
        if(text==MenuControlLabels.DialogCaption||!MenuControlLabels.DialogSource(text)||
            !rows.TryGetValue(text.ToLowerInvariant(),out var translation))return null;
        return translation+original[text.Length..];
    }

    internal void Request(JsonObject request)
    {
        lock(gate)
        {
            if(disposed)return;
            switch(request["op"]?.GetValue<string>())
            {
                case "translationDisable":case "translationPrepare":
                    enabled=false;labels.Clear();nextPoll=0;break;
                case "translationEnable":enabled=true;nextPoll=0;break;
                case "translationPoll":break;
                default:return;
            }
            if(enabled&&request.ContainsKey("menuLabels"))
            {
                labels=Read(request["menuLabels"] as JsonObject);
                nextPoll=0;
            }
            long tick=Environment.TickCount64;
            if(tick<nextPoll||labels.Count==0&&change==null)return;
            nextPoll=tick+180;
            Refresh();
        }
    }

    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint h,out uint pid);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint h,uint code);
    [DllImport("user32.dll")] private static extern nint GetParent(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(nint h);
    [DllImport("user32.dll")] private static extern bool IsWindowUnicode(nint h);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint h);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint h,StringBuilder name,int size);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowText(nint h,StringBuilder text,int size);
    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint h,int index);
    [DllImport("kernel32.dll")] private static extern uint GetACP();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern nint SendMessageTimeout(
        nint h,uint message,nint wParam,string text,uint flags,uint timeout,out nint result);

    [DllImport("user32.dll",EntryPoint="SendMessageTimeoutW",ExactSpelling=true,CharSet=CharSet.Unicode)]
    private static extern nint ReadControlMessage(nint h,uint message,nint capacity,
        [Out] StringBuilder buffer,uint flags,uint timeout,out nint copied);

    // GetWindowText reads the initial window caption of a foreign Edit.
    // Verify the live text instead, including on disable and after a write.
    // Only read this player's exact non-password, read-only question field.
    private string ReadPromptBody(Fields f)
    {
        nint h=f.Body;
        if(!Owned(h,f.Thread)||GetParent(h)!=f.Popup||Class(h)!="Edit"||
            (GetWindowLongW(h,-16)&0xffff)!=0x804||!IsWindowEnabled(h))return "";
        var value=new StringBuilder(96);
        if(ReadControlMessage(h,0x000d,value.Capacity,value,0x23,75,out var size)==0||
            size<=0||size>=value.Capacity-1||size!=value.Length||!Owned(h,f.Thread))return "";
        return value.ToString();
    }

    private static string Class(nint h)
    {
        var name=new StringBuilder(64);
        return GetClassName(h,name,name.Capacity)>0?name.ToString():"";
    }
    private static string Caption(nint h)
    {
        var s=new StringBuilder(96);
        return GetWindowText(h,s,s.Capacity) is >0 and <95?s.ToString():"";
    }
    private bool Owned(nint h,uint tid)=>h!=0&&GetWindowThreadProcessId(h,out uint pid)==tid&&pid==player.Id&&IsWindowVisible(h);

    // This player can keep its main window enabled during a modal. Require
    // the actual owner, UI thread, complete child layout and button roles.
    // Never read an editable value, use a control ID or send a button action.
    private Fields? Find()
    {
        if(player.HasExited)return null;
        nint popup=GetWindow(main,6); // GW_ENABLEDPOPUP
        if(popup==0||popup==main||GetWindow(popup,4)!=main)return null; // GW_OWNER
        uint tid=GetWindowThreadProcessId(main,out uint pid);
        if(tid==0||pid!=player.Id||Class(main)!="Artemis"||!IsWindowVisible(main)||
            !Owned(popup,tid)||Class(popup)!="CDialog"||!IsWindowEnabled(popup)||IsHungAppWindow(popup))return null;
        nint body=0,ok=0,cancel=0;
        int count=0;
        for(nint h=GetWindow(popup,5);h!=0;h=GetWindow(h,2)) // first child, next sibling
        {
            if(++count>3||GetParent(h)!=popup||!Owned(h,tid)||!IsWindowEnabled(h))return null;
            int style=GetWindowLongW(h,-16)&0xffff;
            switch(Class(h))
            {
                case "Edit" when style==0x804:body=h;break; // multiline, read only
                case "Button" when style is 0 or 1:
                    if(Caption(h)=="OK")ok=h;
                    else if(Caption(h)=="Cancel")cancel=h;
                    else return null;
                    break;
                default:return null;
            }
        }
        if(body==0||ok==0||cancel==0)return null;
        if((!IsWindowUnicode(popup)||!IsWindowUnicode(body))&&GetACP() is not (936 or 54936 or 65001))return null;
        return new(popup,body,ok,cancel,tid);
    }

    private bool Write(Fields target,string beforeBody,string beforeTitle,bool title,string after)
    {
        if(Find()!=target||ReadPromptBody(target)!=beforeBody||Caption(target.Popup)!=beforeTitle)return false;
        nint h=title?target.Popup:target.Body;
        if(player.HasExited||!Owned(h,target.Thread))return false;
        // WM_SETTEXT only, bounded even while the game is exiting.
        return SendMessageTimeout(h,0x000c,0,after,0x23,75,out var done)!=0&&done!=0&&
            Owned(h,target.Thread)&&(title?Caption(h):ReadPromptBody(target))==after;
    }

    private void Refresh()
    {
        try
        {
            if(player.HasExited){change=null;return;}
            var found=Find();
            if(found==null)
            {
                if(change!=null&&!Owned(change.Target.Popup,change.Target.Thread))change=null;
                return;
            }
            string title=Caption(found.Popup),body=ReadPromptBody(found);
            // A timeout does not prove a changed prompt. Retain the
            // snapshot so a later poll can still restore our translation.
            if(body.Length==0||title.Length==0)return;
            if(change!=null&&change.Target!=found)change=null;
            if(change is { } prior)
            {
                // A game can update one field or recycle the entire HWND.
                // Keep only the pair we actually set. Never undo a new prompt.
                if((body!=prior.NewBody&&body!=prior.Body)||(title!=prior.NewTitle&&title!=prior.Title))
                {change=null;return;}
                title=prior.Title;body=prior.Body;
            }
            else if(title is not (MenuControlLabels.DialogCaption or "Confirmation" or "Confirm"))return;

            var next=enabled?Translate(labels,body):null;
            if(next==null&&change==null)return;
            string finalTitle=next!=null&&title==MenuControlLabels.DialogCaption?labels.GetValueOrDefault(title,title):title;
            string finalBody=next??body;
            string now=ReadPromptBody(found),caption=Caption(found.Popup);
            if(found!=Find()||now.Length==0||caption.Length==0)return;
            if(change==null)
            {
                if(now!=body||caption!=title)return;
                change=new(found,title,body,finalTitle,finalBody);
            }
            else
            {
                if((now!=change.NewBody&&now!=body)||(caption!=change.NewTitle&&caption!=title))return;
                if(finalTitle!=title&&change.NewTitle==title)change=change with{NewTitle=finalTitle};
            }
            if(now!=finalBody&&!Write(found,now,caption,false,finalBody))return;
            if(caption!=finalTitle&&!Write(found,finalBody,caption,true,finalTitle))return;
            change=next==null?null:new(found,title,body,finalTitle,finalBody);
        }
        catch(InvalidOperationException){change=null;}
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;enabled=false;
            if(change!=null)Refresh();
            labels.Clear();change=null;
        }
    }
}
