namespace ScreenshotTranslationUiTester;

// Null means inherit. An explicit Off is a per-state override, never inheritance.
internal sealed record LibraryBorderProfile(LibraryRunningBorder Mode=LibraryRunningBorder.Off,
    string Color="#D6A83F",LibraryRimSettings? Rim=null)
{
    private static readonly HashSet<LibraryRunningBorder> interiorLights = Enum.GetValues<LibraryRunningBorder>()
        .Where(mode => typeof(LibraryRunningBorder).GetField(mode.ToString())!.IsDefined(typeof(InteriorLightAttribute), false)).ToHashSet();
    internal bool HasInteriorLight => interiorLights.Contains(Mode);
    internal bool HasColoredRim => Mode != LibraryRunningBorder.Off && Rim?.HideBorder != true;
    internal bool HasVisibleEffect => HasColoredRim || (HasInteriorLight && Rim is { GlassEnabled: true, GlassStrength: > 0 });
    internal string EffectColor=>Mode switch {LibraryRunningBorder.SurfaceWave=>Rim?.WaveColor??"#00B3FF",LibraryRunningBorder.Sunlight=>Rim?.SunlightColor??"#00B3FF",_=>Color};
    internal static LibraryBorderProfile Normalize(LibraryBorderProfile? value)
    {
        value??=new();
        return value with {Mode=Enum.IsDefined(value.Mode)?value.Mode:LibraryRunningBorder.Off,
            Color=AppearanceThemeProfiles.Valid(value.Color)?value.Color:"#D6A83F",
            Rim=LibraryRimSettings.Normalize(value.Rim)};
    }
}
internal enum LibraryBorderState { Idle, Running, Hover }

internal sealed record LibraryGameBorders(string GameId, LibraryBorderProfile? Idle=null,
    LibraryBorderProfile? Running=null, LibraryBorderProfile? Hover=null)
{
    internal LibraryBorderProfile? For(LibraryBorderState state) => state switch
    {
        LibraryBorderState.Running => Running,
        LibraryBorderState.Hover => Hover,
        _ => Idle
    };
}

internal static class LibraryBorderProfiles
{
    internal static LibraryBorderState State(bool running, bool hovered, bool hoverWhileRunning) =>
        hovered && (!running || hoverWhileRunning) ? LibraryBorderState.Hover :
        running ? LibraryBorderState.Running : LibraryBorderState.Idle;

    internal static LibraryBorderProfile Resolve(LibraryPreferences p,string gameId,bool running) =>
        Resolve(p,gameId,running ? LibraryBorderState.Running : LibraryBorderState.Idle);
    internal static LibraryPreferences Set(LibraryPreferences p,string? gameId,bool running,LibraryBorderProfile? profile) =>
        Set(p,gameId,running ? LibraryBorderState.Running : LibraryBorderState.Idle,profile);
    internal static LibraryBorderProfile Resolve(LibraryPreferences p,string gameId,LibraryBorderState state) =>
        Resolve(p,p.GameBorders?.FirstOrDefault(x=>x.GameId==gameId),state);

    internal static LibraryBorderProfile Resolve(LibraryPreferences p,LibraryGameBorders? game,LibraryBorderState state)
    {
        var own = game?.For(state);
        if (own is not null) return LibraryBorderProfile.Normalize(own);
        var profile = state switch
        {
            LibraryBorderState.Running => new LibraryBorderProfile(p.RunningBorder,p.RunningBorderColor,p.RunningRim),
            // Before a hover style is configured, every card keeps its own idle appearance.
            LibraryBorderState.Hover => p.HoverBorder ?? game?.Idle ?? p.IdleBorder,
            _ => p.IdleBorder
        };
        return LibraryBorderProfile.Normalize(profile);
    }

    private static LibraryBorderProfile? NormalizeOverride(LibraryBorderProfile? profile) =>
        profile is null ? null : LibraryBorderProfile.Normalize(profile);

    internal static LibraryGameBorders[] Normalize(LibraryGameBorders[]? items)=>(items??[])
        .Where(x=>x is not null&&!string.IsNullOrWhiteSpace(x.GameId)).GroupBy(x=>x.GameId,StringComparer.Ordinal)
        .Select(g=>g.Last()).Select(x=>x with{Idle=NormalizeOverride(x.Idle),Running=NormalizeOverride(x.Running),Hover=NormalizeOverride(x.Hover)})
        .Where(x=>x.Idle is not null||x.Running is not null||x.Hover is not null).ToArray();

    internal static LibraryPreferences Set(LibraryPreferences p,string? gameId,LibraryBorderState state,LibraryBorderProfile? profile)
    {
        if(gameId is null)
        {
            var value=LibraryBorderProfile.Normalize(profile);
            return state switch
            {
                LibraryBorderState.Running => p with{RunningBorder=value.Mode,RunningBorderColor=value.Color,RunningRim=value.Rim},
                LibraryBorderState.Hover => p with{HoverBorder=NormalizeOverride(profile)},
                _ => p with{IdleBorder=value}
            };
        }
        var items=Normalize(p.GameBorders).ToList();
        var old=items.FirstOrDefault(x=>x.GameId==gameId)??new(gameId);
        var next=state switch
        {
            LibraryBorderState.Running => old with{Running=profile},
            LibraryBorderState.Hover => old with{Hover=profile},
            _ => old with{Idle=profile}
        };
        items.RemoveAll(x=>x.GameId==gameId);
        if(next.Idle is not null||next.Running is not null||next.Hover is not null)items.Add(next);
        return p with{GameBorders=items.ToArray()};
    }

    internal static int GeometryKey(LibraryPreferences p)
    {
        var hash=new HashCode();
        void Add(LibraryBorderProfile? raw){hash.Add(raw is null);var x=LibraryBorderProfile.Normalize(raw);hash.Add(x.Mode);hash.Add(x.Rim!.InnerInset(x.Mode));}
        Add(p.IdleBorder);Add(new(p.RunningBorder,p.RunningBorderColor,p.RunningRim));Add(p.HoverBorder);hash.Add(p.UseHoverBorderWhileRunning);
        foreach(var item in p.GameBorders??[]){hash.Add(item.GameId);Add(item.Idle);Add(item.Running);Add(item.Hover);}
        return hash.ToHashCode();
    }
}
