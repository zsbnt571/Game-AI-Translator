namespace ScreenshotTranslationUiTester;

// Keep wire values and troubleshooting logs unchanged. Only known product
// diagnostics are translated. Game strings and provider messages are opaque.
internal static class ComponentDiagnostic
{
    internal static string Runtime(string note) => string.Join(" · ",note.Split(" · ").Select(s=>UiLanguage.Text(Key(s)??s)));
    internal static string Reader(string reason) => Key(reason) is {} key
        ? UiLanguage.Text(key) : UiLanguage.Text("读取 Ren’Py 脚本失败。")+" "+SafeDiagnosticOutput.Summary(reason,250);

    internal static string? Key(string message) => message switch
    {
        "Custom font unavailable for this component; default translation font retained."=>"自定义字体不可用，已保留默认翻译字体。",
        "Some drawing surfaces exceeded the refresh limit; original text is retained."=>"部分绘制区域超过刷新上限，已保留原文。",
        "A display operation could not be refreshed; original text is retained."=>"画面刷新失败，已保留原文。",
        "unsupported archive header"=>"该资源包的文件头暂不支持。",
        "invalid archive directory"=>"该资源包的目录无效。",
        "truncated archive entry"=>"资源包条目不完整。",
        "script byte limit" or "script resource exceeds bounds"=>"脚本大小超过读取上限。",
        "invalid file record" or "invalid archive entry"=>"资源包中的文件记录无效。",
        "invalid stack mark" or "odd mapping state" or "invalid mapping" or "invalid constructor description"
            or "invalid argument tuple" or "incomplete object" or "invalid sequence" or "invalid memo number"
            or "invalid symbol name" or "invalid type state" or "incomplete document"
            or "compressed document exceeds bounds or is incomplete" or "compiled script lacks the main syntax tree"=>"脚本数据结构无效或不完整。",
        _ when message.StartsWith("unsupported data opcode ",StringComparison.Ordinal)=>"脚本使用了暂不支持的指令。",
        "script node limit" or "script directory limit" or "script file limit" or "localized table limit"
            or "display text byte limit" or "display record limit" or "data candidate record or byte limit"
            or "object table exceeds the reading limit" or "Catalog exceeds limit" or "Field attribute limit exceeded"
            or "Field schema field limit exceeded" or "Field schema output limit exceeded" or "Field schema type limit exceeded"
            or "Native catalogue size limit reached" or "Native display analysis budget reached" or "Native display output limit exceeded"
            or "Native method limit reached" or "Native resolution limit" or "Input limit exceeded" or "Output limit exceeded"
            or "Encoded image exceeds limit" or "Reply too large."=>"超过本次资源读取上限。",
        "Invalid field schema assembly name" or "Missing serialization attribute type" or "Missing value type base"
            or "Unavailable field attribute identity table" or "Unresolved field attribute identity"
            or "Unresolved field generic parameter owner" or "Unresolved field schema type"=>"无法解析游戏的字段类型或属性。",
        "Duplicate locres identity" or "Invalid locres count" or "Invalid locres entry count" or "Invalid locres key"
            or "Invalid locres namespace" or "Invalid locres size" or "Invalid locres string" or "Invalid locres string index"
            or "Invalid locres string table offset" or "Locres string crosses table boundary" or "Locres structure mismatch"
            or "Truncated locres string" or "Unexpected locres string table suffix" or "Unsupported locres version"=>"语言资源表无效或版本不受支持。",
        "Game window is unavailable" or "No game frame received" or "Window capture unavailable" or "Window too small"=>"无法捕获游戏窗口，请检查窗口是否可用。",
        "Unable to encode crop" or "Invalid source dialogue domain" or "Unsupported background device"
            or "Background model identity mismatch" or "Non-finite background output" or "Uncovered background authority"
            or "Mask dimensions mismatch"=>"图像处理失败，请检查输入图像和模型。",
        "CUDA provider is not installed" or "CUDA initialization failed; select CPU explicitly"=>"CUDA 不可用，请选择 CPU。",
        "The running engine could not load the selected font. The previous preference was retained."
            or "The running GameMaker engine could not load the selected font. The previous preference was retained."
            or "Invalid custom font file." or "Invalid custom font preference." or "Invalid font preference mode."
            or "This engine font interface is unavailable. The previous font and translations were retained."=>"所选字体无法载入，已保留原设置。",
        "Encoder: " or "Invalid recording destination"=> "无法录制视频，请检查编码器和保存位置。",
        "Engine time scale is unavailable in this runtime."=> "未找到可用的游戏计时接口，此游戏暂不支持调速。",
        "Game modification is not enabled." or "World speed control is not enabled"=> "游戏修改尚未开启。",
        "Invalid diagnostic source." or "binary metadata unityVersion output" or "Invalid diagnostic source"
            or "Invalid diagnostic sources" or "Invalid request"=> "请求无效。",
        "Invalid speed." or "The engine cannot represent the requested speed." or "Invalid game speed"=> "请输入有效的速度倍率。",
        "Invalid translated text." or "Invalid translation batch." or "Invalid translation entry."
            or "Unsupported narrative translation request" or "Unsupported translation request" or "Invalid translation"
            or "Invalid translation batch"=> "游戏未接受翻译请求。",
        "No prepared translation session." or "No prepared session"=> "翻译未开启",
        "The engine did not confirm restoring its original speed."=> "未确认恢复正常游戏速度。",
        "The engine did not confirm the requested speed." or "World clock write not acknowledged"=> "未确认游戏速度。请保存并退出游戏，再从新版启动后重试。",
        "The engine returned an invalid time scale."=> "游戏返回了无效的时间倍率。",
        "This Unity bridge provides translation only." or "Translation-only session" or "This bridge provides translation only"=> "当前连接仅支持翻译。",
        "Too many diagnostic sources." or "Translation cache limit exceeded." or "Receipt byte limit"
            or "Receipt pair limit" or "IPC size limit" or "Cache limit exceeded"=> "超过本次资源读取上限。",
        "Translation session changed; stale result rejected." or "Invalid session."=> "翻译会话已改变，请重试。",
        "Unsupported Construct 2 operation" or "Game data adapter unavailable" or "Game state adapter unavailable"
            or "Unknown operation" or "Unsupported request."=> "游戏未接受此操作。",
        "Filesystem path does not round-trip"=> "游戏无法使用此文件路径，请检查路径和字符编码。",
        "Invalid receipt UTF16" or "Invalid receipt string"=> "游戏未接受请求。",
        "Output already exists"=> "文件操作失败，请检查保存位置和可用空间。详情已记录到日志。",
        "Localization apply not confirmed" or "Binding return update not confirmed"=> "未能确认文字更新。",
        "Localization restoration identity unavailable" or "Localization restoration not confirmed" or "Slate text restoration incomplete"
            or "Widget text restoration incomplete" or "Widget restore not confirmed"=> "未能确认原文已全部恢复。请保存并正常退出游戏。",
        "Linked package directory" or "Linked package entry"=> "资源路径含链接，未跟随到其他目录。",
        "Duplicate player start." or "Launcher method missing." or "The original launcher did not start a player."
            or "Unsupported game launcher." or "Unsupported packaged player layout." or "Unsupported player entry point."
            or "Player update/data contract is unsupported."=> "此版本的游戏不支持当前启动方式。",
        "Player could not start." or "Hook failed: " or "Silent test audio hook unavailable."=> "启动失败",
        "The original RGSS runtime could not be loaded. Restore the Fusion component and check the game files."=> "无法加载原始 RGSS 运行库。请还原 Fusion 组件并检查游戏文件。",
        _=>GameFontRuntimeMessages.Canonical(message)
    };
}
