using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace ScreenshotTranslationUiTester;

// Only a verified, already connected TVP player can own these menu labels.
// A menu can be rebuilt when a save is loaded. Never restore a stale label
// over a replacement item, touch an owner-drawn row, or send a command.
internal sealed class KiriMenuBar(Process player) : IDisposable
{
    private readonly record struct Slot(nint Window,nint Root,nint Menu,int Position,uint Id,nint Sub);
    private sealed record Edit(string Original,string Rendered);
    private readonly object gate=new();
    private Dictionary<Slot,Edit> changes=new();
    private Dictionary<string,string> labels=new(StringComparer.Ordinal);
    private bool enabled,disposed;
    private long nextPoll;
    private volatile bool showing;
    internal bool Showing=>showing;
    private const uint StringOnly=0x40;
    private const uint Info=StringOnly|0x100|0x80|0x04|0x02;
    private const int MaxRows=160;
    private delegate bool Visitor(nint window,nint data);
    [StructLayout(LayoutKind.Sequential)]
    private struct MenuItem
    {
        internal uint size,mask,type,state,id;
        internal nint submenu,check,uncheck,data,text;
        internal uint length;
        internal nint bitmap;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiState
    {
        internal uint size,flags;
        internal nint active,focus,capture,menu,move,caret;
        internal int left,top,right,bottom;
    }

    [DllImport("user32.dll")] private static extern bool EnumWindows(Visitor callback,nint data);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint processId);
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint threadId,ref GuiState state);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetClassName(nint window,StringBuilder name,int count);
    [DllImport("user32.dll")] private static extern nint GetMenu(nint window);
    [DllImport("user32.dll")] private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool GetMenuItemInfo(nint menu,uint item,bool position,ref MenuItem info);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern bool SetMenuItemInfo(nint menu,uint item,bool position,ref MenuItem info);
    [DllImport("user32.dll")] private static extern bool DrawMenuBar(nint window);
    private static uint Size<T>() where T:struct=>(uint)Marshal.SizeOf<T>();

    internal void Request(JsonObject request)
    {
        lock(gate)
        {
            if(disposed)return;
            switch(request["op"]?.GetValue<string>())
            {
                case "translationPrepare":case "translationDisable":
                    enabled=false;labels.Clear();nextPoll=0;break;
                case "translationEnable":enabled=true;nextPoll=0;break;
                case "translationPoll":break;
                default:return;
            }
            if(enabled&&request["menuLabels"] is JsonObject rows)
            {
                labels=KiriMenuLabels.Read(rows);
                nextPoll=0;
            }
            long tick=Environment.TickCount64;
            if((labels.Count==0&&changes.Count==0)||tick<nextPoll)return;
            nextPoll=tick+650;
            Refresh(!enabled||labels.Count==0);
        }
    }

    private static bool Owns(nint w,uint pid)
    {
        if(GetWindowThreadProcessId(w,out var owner)==0||owner!=pid)return false;
        var name=new StringBuilder(64);
        return GetClassName(w,name,name.Capacity)>0&&name.ToString()=="TVPMainWindow";
    }

    private static bool Busy(nint w)
    {
        uint thread=GetWindowThreadProcessId(w,out _);
        var state=new GuiState{size=Size<GuiState>()};
        return thread==0||!GetGUIThreadInfo(thread,ref state)||(state.flags&0x1e)!=0||IsHungAppWindow(w);
    }

    private static string? Caption(nint menu,int position,nint buffer,out MenuItem item)
    {
        item=new MenuItem{size=Size<MenuItem>(),mask=Info,text=buffer,length=130};
        if(!GetMenuItemInfo(menu,(uint)position,true,ref item)||item.length is 0 or >128||
            (item.type&0x904)!=0||item.bitmap!=0)return null; // bitmap, owner draw or separator
        return Marshal.PtrToStringUni(buffer,(int)item.length);
    }

    private bool Replace(Slot slot,string before,string after,nint buffer,uint pid)
    {
        if(player.HasExited||!Owns(slot.Window,pid)||GetMenu(slot.Window)!=slot.Root||
            Caption(slot.Menu,slot.Position,buffer,out var check)!=before||slot.Id!=check.id||slot.Sub!=check.submenu)return false;
        nint text=Marshal.StringToHGlobalUni(after);
        try
        {
            var item=new MenuItem{size=Size<MenuItem>(),mask=StringOnly,text=text,length=(uint)after.Length};
            return SetMenuItemInfo(slot.Menu,(uint)slot.Position,true,ref item)&&
                Caption(slot.Menu,slot.Position,buffer,out var verify)==after&&slot.Id==verify.id&&slot.Sub==verify.submenu;
        }
        finally{Marshal.FreeHGlobal(text);}
    }

    private void Refresh(bool ending)
    {
        try
        {
            if(player.HasExited){changes.Clear();return;}
            var pid=(uint)player.Id;
            var windows=new List<nint>();
            EnumWindows((w,_)=>{if(Owns(w,pid)&&GetMenu(w)!=0)windows.Add(w);return windows.Count<4;},0);
            var next=new Dictionary<Slot,Edit>();
            nint buffer=Marshal.AllocHGlobal(260);
            try
            {
                foreach(var window in windows)
                {
                    if(!Owns(window,pid)||player.HasExited)break;
                    nint bar=GetMenu(window);
                    if(bar==0)continue;
                    if(!ending&&Busy(window))
                    {
                        foreach(var row in changes)if(row.Key.Window==window&&row.Key.Root==bar)next[row.Key]=row.Value;
                        continue;
                    }
                    bool active=enabled&&IsWindowVisible(window);
                    bool repaint=false;
                    int budget=MaxRows;
                    void Walk(nint menu,int depth,bool allowNew=true,string group="")
                    {
                        int count=GetMenuItemCount(menu);
                        if(count<=0||count>MaxRows)return;
                        for(int index=0;index<count&&budget>0;index++)
                        {
                            budget--;
                            string? caption=Caption(menu,index,buffer,out var info);
                            if(caption==null)continue;
                            var slot=new Slot(window,bar,menu,index,info.id,info.submenu);
                            var old=changes.GetValueOrDefault(slot);
                            if(old!=null&&old.Rendered!=caption)old=null;
                            string original=old?.Original??caption,desired=original;
                            if(active&&allowNew)desired=KiriMenuLabels.Render(original,labels,group);
                            if(desired!=caption)
                            {
                                if(Replace(slot,caption,desired,buffer,pid))repaint=true;
                                else
                                {
                                    if(old!=null)next[slot]=old;
                                    continue;
                                }
                            }
                            if(desired!=original)next[slot]=new(original,desired);
                            if(depth<2&&info.submenu!=0)
                            {
                                bool knownParent=KiriMenuLabels.Split(original,out var key,out _)&&allowNew&&
                                    (depth==0||KiriMenuLabels.IsOptionGroup(key));
                                if(knownParent||changes.Keys.Any(s=>s.Menu==info.submenu))
                                    Walk(info.submenu,depth+1,knownParent,key);
                            }
                        }
                    }
                    Walk(bar,0);
                    if(repaint&&!player.HasExited&&Owns(window,pid)&&GetMenu(window)==bar&&!IsHungAppWindow(window))
                        DrawMenuBar(window);
                }
                changes=next;
            }
            finally{Marshal.FreeHGlobal(buffer);}
        }
        catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or EntryPointNotFoundException)
        {
            AppLog.Write("gal-session","menu-unavailable "+e.GetType().Name);
        }
        finally{showing=enabled&&changes.Count!=0;}
    }

    public void Dispose()
    {
        lock(gate)
        {
            if(disposed)return;
            disposed=true;enabled=false;
            if(changes.Count!=0)Refresh(true);
            showing=false;
        }
    }
}
