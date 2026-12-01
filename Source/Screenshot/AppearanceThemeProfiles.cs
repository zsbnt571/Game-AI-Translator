namespace ScreenshotTranslationUiTester;

// Immutable snapshots; day/night are defaults and Custom is independently saved.
public sealed record ThemeColorProfile(bool Enabled=false,string Main="",string Secondary="",string Text="",string Muted="",string Accent="",string Border="");

internal static class AppearanceThemeProfiles
{
    internal static ThemeColorProfile Default(ApplicationThemeMode mode)
    {
        var p=mode==ApplicationThemeMode.Day?ThemePalette.Day:ThemePalette.Night;
        return new(false,Hex(p.Main),Hex(p.Secondary),Hex(p.Text),Hex(p.SecondaryText),Hex(p.Accent),Hex(p.Border));
    }
    internal static string Hex(Color color)=>$"#{color.R:X2}{color.G:X2}{color.B:X2}";
    internal static bool Valid(string? value)=>value is {Length:7}&&value[0]=='#'&&value.Skip(1).All(Uri.IsHexDigit);
    internal static ThemeColorProfile Legacy(ApiSettings s)=>new(true,s.CustomThemeMainBackground,s.CustomThemeSecondaryBackground,s.CustomThemeText,s.CustomThemeSecondaryText,s.CustomThemeAccent,s.CustomThemeBorder);
    internal static ApplicationThemeMode LegacyMode(ApiSettings s)=>UiTheme.Parse(s.CustomThemeMainBackground,ThemePalette.Night.Main).GetBrightness()>=.5f?ApplicationThemeMode.Day:ApplicationThemeMode.Night;
    internal static ApplicationThemeMode ActiveMode(ApiSettings s)=>s.ThemeMode;
    internal static ThemeColorProfile Get(ApiSettings s,ApplicationThemeMode mode)
    {
        var stored=mode==ApplicationThemeMode.Day?s.DayThemeProfile:s.NightThemeProfile;
        if(stored is not null)return Normalize(stored,mode);
        var old=Legacy(s);
        bool edited=old!=Legacy(new ApiSettings());
        // Recover an older saved custom palette even if the quick toggle had bypassed it.
        if((s.ThemeMode==ApplicationThemeMode.Custom||edited)&&LegacyMode(s)==mode)return Normalize(old,mode);
        return Default(mode);
    }
    // 170: defaults are immutable; preserve old customized palettes in their original
    // fields and copy the active one into a separate custom slot exactly once.
    internal static ThemeColorProfile Custom(ApiSettings s) => Normalize(s.CustomThemeProfile ??
        (s.ThemeMode==ApplicationThemeMode.Custom ? Legacy(s) :
        s.ThemeMode==ApplicationThemeMode.Day && s.DayThemeProfile is {Enabled:true} d ? d :
        s.NightThemeProfile is {Enabled:true} n ? n :
        s.DayThemeProfile is {Enabled:true} other ? other : Legacy(s)), ApplicationThemeMode.Night) with {Enabled=true};
    internal static void Migrate(ApiSettings s)
    {
        if(s.CustomThemeProfile is not null){s.CustomThemeProfile=Custom(s);return;}
        bool activeCustom=s.ThemeMode==ApplicationThemeMode.Custom ||
            (s.ThemeMode==ApplicationThemeMode.Day?s.DayThemeProfile:s.NightThemeProfile) is {Enabled:true};
        s.CustomThemeProfile=Custom(s);
        if(activeCustom)s.ThemeMode=ApplicationThemeMode.Custom;
    }
    internal static ThemePalette ResolveActive(ApiSettings s) => s.ThemeMode switch
    {
        ApplicationThemeMode.Day=>ThemePalette.Day,
        ApplicationThemeMode.Night=>ThemePalette.Night,
        _=>Resolve(Custom(s),ApplicationThemeMode.Custom)
    };
    internal static ThemeColorProfile Normalize(ThemeColorProfile value,ApplicationThemeMode mode)
    {
        var d=Default(mode);string V(string x,string fallback)=>Valid(x)?x.ToUpperInvariant():fallback;
        return value with{Main=V(value.Main,d.Main),Secondary=V(value.Secondary,d.Secondary),Text=V(value.Text,d.Text),Muted=V(value.Muted,d.Muted),Accent=V(value.Accent,d.Accent),Border=V(value.Border,d.Border)};
    }
    internal static ThemePalette Resolve(ThemeColorProfile profile,ApplicationThemeMode mode)
    {
        if(!profile.Enabled)return mode==ApplicationThemeMode.Day?ThemePalette.Day:ThemePalette.Night;
        var p=Normalize(profile,mode);var main=ColorTranslator.FromHtml(p.Main);var secondary=ColorTranslator.FromHtml(p.Secondary);
        return new(main,secondary,Color.FromArgb((main.R+secondary.R)/2,(main.G+secondary.G)/2,(main.B+secondary.B)/2),ColorTranslator.FromHtml(p.Text),ColorTranslator.FromHtml(p.Muted),ColorTranslator.FromHtml(p.Accent),ColorTranslator.FromHtml(p.Border));
    }
}
