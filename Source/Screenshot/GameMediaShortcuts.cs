namespace ScreenshotTranslationUiTester;

internal sealed class GameMediaShortcuts(Action screenshot,Action recording,Action report):IDisposable
{
    private readonly GlobalHotKeyHost[] hosts=[new(0x5410,screenshot),new(0x5411,recording),new(0x5412,report)];
    internal GlobalHotKeyHost this[MediaShortcut action]=>hosts[(int)action];
    internal void Unregister(){foreach(var host in hosts)host.Unregister();}
    public void Dispose(){foreach(var host in hosts)host.Dispose();}
    internal void Apply(GameMediaPreferences value)
    {
        
        var actions=Enum.GetValues<MediaShortcut>();
        foreach(var action in actions)
        {
            var host=this[action];
            if(host?.Registered==true&&host.RegisteredBinding!=value.Get(action))host.Unregister();
        }
        foreach(var action in actions)
        {
            var binding=value.Get(action);
            if(!binding.IsEmpty&&this[action] is {Registered:false} host)host.Register(binding);
        }
    }
}
