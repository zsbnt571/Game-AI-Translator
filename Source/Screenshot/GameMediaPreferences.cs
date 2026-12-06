using System.Text.Json;

namespace ScreenshotTranslationUiTester;

internal enum MediaShortcut { Screenshot, Recording, Report }

internal sealed record GameMediaPreferences(InputBinding Screenshot,InputBinding Recording)
{
    public InputBinding Report {get;init;}=new(InputBindingKind.Keyboard,Keys.F12,Ctrl:true,Shift:true);
    internal InputBinding Get(MediaShortcut action)=>action switch
    {
        MediaShortcut.Screenshot=>Screenshot, MediaShortcut.Recording=>Recording, MediaShortcut.Report=>Report,
        _=>throw new ArgumentOutOfRangeException(nameof(action))
    };
    internal GameMediaPreferences With(MediaShortcut action,InputBinding binding)=>action switch
    {
        MediaShortcut.Screenshot=>this with{Screenshot=binding}, MediaShortcut.Recording=>this with{Recording=binding},
        MediaShortcut.Report=>this with{Report=binding}, _=>throw new ArgumentOutOfRangeException(nameof(action))
    };
    internal bool Contains(InputBinding binding)=>!binding.IsEmpty&&(binding==Screenshot||binding==Recording||binding==Report);
    internal static string Label(MediaShortcut action)=>action switch
    {
        MediaShortcut.Screenshot=>"保存截图", MediaShortcut.Recording=>"开始／停止录像",
        MediaShortcut.Report=>"保存翻译报告", _=>throw new ArgumentOutOfRangeException(nameof(action))
    };
    internal static GameMediaPreferences Default=>new(new(InputBindingKind.Keyboard,Keys.F9,Ctrl:true,Alt:true),new(InputBindingKind.Keyboard,Keys.F10,Ctrl:true,Alt:true));
    internal const string KeyHint="请选择功能键，或按住 Ctrl／Alt 再按一个键。";
    internal static InputBinding FromKey(Keys key, System.Windows.Input.ModifierKeys modifiers) =>
        new(InputBindingKind.Keyboard, key, Ctrl:modifiers.HasFlag(System.Windows.Input.ModifierKeys.Control),
            Alt:modifiers.HasFlag(System.Windows.Input.ModifierKeys.Alt), Shift:modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift),
            Win:modifiers.HasFlag(System.Windows.Input.ModifierKeys.Windows));
    internal static bool ValidBinding(InputBinding? binding) => binding is not null && (binding.IsEmpty ||
        binding.Kind==InputBindingKind.Keyboard && !binding.Win &&
        (binding.Key is >= Keys.F1 and <= Keys.F24 ||
         (binding.Ctrl || binding.Alt) && (int)binding.Key is >= 8 and < 255 &&
         binding.Key is not (Keys.Escape or Keys.Packet or Keys.ProcessKey) && !MainForm.IsModifierTrigger(binding.Key)));
    internal void Validate()
    {
        if(!ValidBinding(Screenshot)||!ValidBinding(Recording)||!ValidBinding(Report))throw new ArgumentException(KeyHint);
        if(!Screenshot.IsEmpty&&Screenshot==Recording)throw new ArgumentException("截图和录像不能使用相同快捷键。");
        if(!Report.IsEmpty&&(Report==Screenshot||Report==Recording))throw new ArgumentException("报告键与截图或录像键重复。");
    }
    internal static GameMediaPreferences Load(string? dataRoot=null)
    {
        var path=Path.Combine(dataRoot??AppDataPaths.Root,"game-media-settings.json");GameMediaStore.CheckPath(path);
        if(!File.Exists(path))return Default;
        if(new FileInfo(path).Length>16384)throw new IOException("截图录像设置文件过大。");
        var result=JsonSerializer.Deserialize<GameMediaPreferences>(AtomicDataRead.SnapshotText(path))??throw new IOException("截图录像设置无法读取。");
        // Older preferences can already use the new default report key for media.
        // Let registration show that conflict while preserving the existing action.
        (result with{Report=new()}).Validate();
        if(!ValidBinding(result.Report))throw new ArgumentException(KeyHint);
        return result;
    }
    internal void Save(string? dataRoot=null)
    {
        Validate();var path=Path.Combine(dataRoot??AppDataPaths.Root,"game-media-settings.json");GameMediaStore.CheckPath(path);Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        GameMediaStore.CheckPath(path+".bak");
        TranslationStorage.WriteBytes(path,JsonSerializer.SerializeToUtf8Bytes(this),path+".bak");
    }
}
