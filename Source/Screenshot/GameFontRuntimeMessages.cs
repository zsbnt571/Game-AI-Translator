namespace ScreenshotTranslationUiTester;

// Exact software-owned protocol diagnostics only. Never translate substrings,
// font names, paths, provider replies, or other unrecognized external text.
internal static class GameFontRuntimeMessages
{
    internal static string? Coverage(string status)
    {
        var fields=status.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(fields.Length<2||!fields[1].StartsWith("component=",StringComparison.Ordinal))return null;
        string? reason=fields[0] switch
        {
            "missing-glyphs"=>"游戏字体和系统字体缺少所需字形",
            "font-load-unavailable"=>"未能载入可用字体",
            "font-coverage-unverified"=>"游戏未能确认字体是否包含所需字形",
            "fallback-apply-failed"=>"备用字体未能应用到此控件",
            _=>null
        };
        if(reason==null)return null;
        string component=fields[1]["component=".Length..];
        string glyphs=fields.FirstOrDefault(s=>s.StartsWith("glyphs=",StringComparison.Ordinal))?[7..]??"";
        return UiLanguage.Text(reason)+" · "+component+(glyphs.Length>0?" · "+glyphs:"");
    }
    // Only replies which explicitly guarantee that the previous live preference
    // survived may trigger the host's separate, acknowledged default fallback.
    internal static bool PreferenceWasRetained(string? message) => message is
        "The current scene has not loaded every required font. The previous fonts were retained." or
        "The running engine could not load the selected font. The previous preference was retained." or
        "This engine font interface is unavailable. The previous font and translations were retained." or
        "This engine requires a standalone TTF or OTF font. The previous preference was retained." or
        "The font preview limit for this game session was reached. Restart the game to select more fonts." or
        "GameMaker requires a standalone TTF or OTF font. The previous preference was retained." or
        "The running GameMaker engine could not load the selected font. The previous preference was retained." or
        "This game's TextMesh Pro version cannot load a custom font. The previous font and translations were retained." or
        "A current text component cannot use the selected font. The previous font and translations were retained." or
        "The selected font cannot draw all current text. The previous font and translations were retained." or
        "The selected font could not prepare the current text. The previous font and translations were retained." or
        "The selected font name is not available in this Unity runtime. Choose another installed font." or
        "This Unity runtime cannot use the selected font file directly. Select an installed font whose file matches the selection." or
        "The running Unity engine could not load the selected font. The previous preference was retained.";

    internal static string? Canonical(string? message) => message switch
    {
        "Unreal custom font request was not accepted; current fonts and translation remain unchanged." => "当前游戏无法加载所选字体，已保留之前的选择。",
        "The current scene has not loaded every required font. The previous fonts were retained." => "当前场景尚未加载全部所需字库，已保留之前的字体；可在进入游戏场景后重试。",
        "Game font restoration could not be confirmed. Normal translation remains available." => "尚未确认原有字体全部恢复；翻译仍可继续，请正常重启游戏后再试。",
        "The running engine could not load the selected font. The previous preference was retained." => "当前游戏无法加载所选字体，已保留之前的选择。",
        "This engine font interface is unavailable. The previous font and translations were retained." => "当前引擎版本不支持此字体接口，已保留原有字体和译文。",
        "This engine requires a standalone TTF or OTF font. The previous preference was retained." => "此游戏需要独立的 TTF 或 OTF 字体文件，已保留之前的字体选择。",
        "The font preview limit for this game session was reached. Restart the game to select more fonts." => "本次游戏中切换字体已达到上限，请重启游戏后继续选择。当前字体保持不变。",
        "The previous font is still being restored. Try again after the game resumes." => "游戏仍在恢复原有字体，请等待游戏继续运行后重试。",
        "GameMaker requires a standalone TTF or OTF font. The previous preference was retained." => "此游戏需要独立的 TTF 或 OTF 字体文件，已保留之前的字体选择。",
        "The running GameMaker engine could not load the selected font. The previous preference was retained." => "当前游戏无法加载所选字体，已保留之前的选择。",
        "This game's TextMesh Pro version cannot load a custom font. The previous font and translations were retained." => "此游戏的文字组件版本不支持自定义字体，已保留原有字体和译文。",
        "A current text component cannot use the selected font. The previous font and translations were retained." => "当前部分文字无法使用所选字体，已保留原有字体和译文。",
        "The selected font cannot draw all current text. The previous font and translations were retained." => "所选字体无法显示当前全部文字，已保留原有字体和译文。",
        "The selected font could not prepare the current text. The previous font and translations were retained." => "所选字体未能完成当前文字的显示准备，已保留原有字体和译文。",
        "The selected font name is not available in this Unity runtime. Choose another installed font." => "此游戏无法使用所选字体名称，请改选其他已安装字体。已保留之前的字体选择。",
        "This Unity runtime cannot use the selected font file directly. Select an installed font whose file matches the selection." => "此游戏不能直接加载所选字体文件，请选择文件内容一致的已安装字体。已保留之前的字体选择。",
        "Invalid custom font file." => "所选字体文件无效。",
        "Invalid font preference mode." => "字体方式无效，未应用字体。",
        "Invalid custom font preference." => "自定义字体设置无效，未应用字体。",
        "Select an absolute TTF, OTF or TTC font path." => "请选择完整路径的 TTF、OTF 或 TTC 字体文件。",
        "The selected font file is unavailable or exceeds 32 MiB." => "所选字体文件不可用或超过 32 MiB，未应用字体。",
        "The running Unity engine could not load the selected font. The previous preference was retained." => "当前游戏无法加载所选字体，已保留之前的选择。",
        "Unity bridge operation failed." => "游戏组件未能应用字体，请稍后重试。",
        "Custom font unavailable for this component; default translation font retained." => "此处文字暂不支持所选字体，已保留当前翻译字体。",
        "font transfer limit"=> "超过本次资源读取上限。",
        "font empty" or "font resource" or "Unsupported font file"
            or "Invalid custom font selection."=> "所选字体文件无效。",
        "font missing" or "Font file unavailable" or "Font file changed while loading."
            or "Font file unavailable."=> "自定义字体文件缺失或已改变，请重新选择或恢复默认。",
        "font path" or "Font path must be absolute"=> "请选择完整路径的 TTF、OTF 或 TTC 字体文件。",
        "font size" or "Font file size limit" or "Font file exceeds size limit"=> "字体文件大小不在支持范围。",
        "Font file loading unavailable" or "Font switching unavailable" or "Font connection unavailable"
            or "RenPy font loader signature unavailable" or "Unsupported RenPy font loader signature" or "This TMP version cannot create a selected font atlas."
            or "This Unity runtime cannot safely prepare a custom font."=> "此游戏暂不支持自定义内嵌字体。",
        "Font selection was superseded" or "A font request is already pending"=> "字体请求正在处理中，请稍后重试。",
        "Invalid font mode" or "Invalid font mode."=> "字体方式无效，未应用字体。",
        "RenPy did not load a usable font face" or "Font scratch unavailable" or "Custom font allocation failed."
            or "Custom font lifetime could not be retained." or "Font family array unavailable." or "Font fingerprint failed."
            or "Font fingerprint unavailable." or "Font lifetime handle unavailable." or "TMP font could not be rooted."
            or "The selected TMP font could not be validated." or "The selected family is not installed in this Unity runtime." or "The selected font lacks a usable legacy Unity font face."
            or "Unity rejected the selected font family." or "Unity rejected the selected font file."=> "未能载入可用字体",
        "Font update not confirmed" or "Shared fallback not confirmed"=> "游戏组件未确认字体更新。",
        "Shared fallback restoration not confirmed" or "Font restoration incomplete"=> "尚未确认原有字体全部恢复；翻译仍可继续，请正常重启游戏后再试。",
        "Eight custom font selections are retained for this session; restart before adding another."=> "本次游戏中切换字体已达到上限，请重启游戏后继续选择。当前字体保持不变。",
        "Select an available absolute TTF/OTF file up to 32 MiB."=> "所选字体文件不可用或超过 32 MiB，未应用字体。",
        _ => null
    };
}
