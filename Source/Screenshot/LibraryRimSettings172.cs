namespace ScreenshotTranslationUiTester;

internal enum LibraryRimMaterial { Plain, Metallic }
internal enum LibrarySunDirection { NorthEast, SouthWest, SouthEast, NorthWest, East, West, South, North }

// Each effect retains its own timing/strength. Existing libraries keep the metallic finish.
internal sealed record LibraryRimSettings(
    LibraryRimMaterial Material=LibraryRimMaterial.Metallic, double Width=2.7,
    double FlowCycle=4, double FlowStrength=.85, double WaterCycle=5, double WaterStrength=.8,
    double SweepCycle=3, double SweepStrength=.85, double BreatheCycle=3, double BreatheStrength=.7,
    double SeaAmplitude=3.25, double SeaFloor=2.4, double SeaCycle=2,
    string WaveColor="#00B3FF", double WaveWidth=7, bool WaveOuterMoving=false, bool WaveHighlightMoving=true,
    double WaveOuterCycle=4, double WaveHighlightCycle=3.6, double WaveAmplitude=3.25,
    double WaveHighlightAmplitude=1.8, double WaveHighlightWidth=1.6,
    string SunlightColor="#00B3FF", double SunlightWidth=3.1, bool SunlightMoving=true,
    LibrarySunDirection SunlightDirection=LibrarySunDirection.NorthEast, double SunlightCycle=7.4,
    int SunlightCount=3, double SunlightSpread=12, double SunlightIntensity=1.8, double SunlightSoftness=.7,
    bool GlassEnabled=true, double GlassStrength=26)
{
    public bool HideBorder { get; init; }

    internal static LibraryRimSettings Normalize(LibraryRimSettings? value)
    {
        var s=value??new();
        static double Limit(double v,double min,double max,double fallback)=>double.IsFinite(v)?Math.Clamp(v,min,max):fallback;
        return s with {
            Material=Enum.IsDefined(s.Material)?s.Material:LibraryRimMaterial.Metallic,
            Width=Limit(s.Width,1.5,5,2.7),
            FlowCycle=Limit(s.FlowCycle,1,8,4),WaterCycle=Limit(s.WaterCycle,1,8,5),
            SweepCycle=Limit(s.SweepCycle,1,8,3),BreatheCycle=Limit(s.BreatheCycle,1,8,3),
            FlowStrength=Limit(s.FlowStrength,.15,1,.85),WaterStrength=Limit(s.WaterStrength,.15,1,.8),
            SweepStrength=Limit(s.SweepStrength,.15,1,.85),BreatheStrength=Limit(s.BreatheStrength,.15,1,.7),
            SeaAmplitude=Limit(s.SeaAmplitude,1,5,3.25),SeaFloor=Limit(s.SeaFloor,2.4,4,2.4),SeaCycle=Limit(s.SeaCycle,2,6,2),
            WaveColor=AppearanceThemeProfiles.Valid(s.WaveColor)?s.WaveColor:"#00B3FF",
            WaveWidth=Limit(s.WaveWidth,2.4,7,7),WaveOuterCycle=Limit(s.WaveOuterCycle,.8,20,4),
            WaveHighlightCycle=Limit(s.WaveHighlightCycle,.8,20,3.6),WaveAmplitude=Limit(s.WaveAmplitude,0,5,3.25),
            WaveHighlightAmplitude=Limit(s.WaveHighlightAmplitude,0,3,1.8),WaveHighlightWidth=Limit(s.WaveHighlightWidth,.8,2.4,1.6),
            SunlightColor=AppearanceThemeProfiles.Valid(s.SunlightColor)?s.SunlightColor:"#00B3FF",
            SunlightWidth=Limit(s.SunlightWidth,2.4,7,3.1),SunlightCycle=Limit(s.SunlightCycle,.8,20,7.4),
            SunlightDirection=Enum.IsDefined(s.SunlightDirection)?s.SunlightDirection:LibrarySunDirection.NorthEast,
            SunlightCount=Math.Clamp(s.SunlightCount,1,4),SunlightSpread=Limit(s.SunlightSpread,4,28,12),
            SunlightIntensity=Limit(s.SunlightIntensity,.2,3,1.8),SunlightSoftness=Limit(s.SunlightSoftness,0,1,.7),
            GlassStrength=Limit(s.GlassStrength,0,100,26)};
    }
    internal double Cycle(LibraryRunningBorder mode)=>mode switch {
        LibraryRunningBorder.Flow=>FlowCycle,LibraryRunningBorder.Water=>WaterCycle,
        LibraryRunningBorder.Sweep=>SweepCycle,LibraryRunningBorder.Breathe=>BreatheCycle,
        LibraryRunningBorder.ThinStream=>SeaCycle,_=>1};
    internal double Strength(LibraryRunningBorder mode)=>mode switch {
        LibraryRunningBorder.Flow=>FlowStrength,LibraryRunningBorder.Water=>WaterStrength,
        LibraryRunningBorder.Sweep=>SweepStrength,LibraryRunningBorder.Breathe=>BreatheStrength,_=>1};
    internal LibraryRimSettings WithCycle(LibraryRunningBorder mode,double value)=>mode switch {
        LibraryRunningBorder.Flow=>this with{FlowCycle=value},LibraryRunningBorder.Water=>this with{WaterCycle=value},
        LibraryRunningBorder.Sweep=>this with{SweepCycle=value},LibraryRunningBorder.Breathe=>this with{BreatheCycle=value},
        LibraryRunningBorder.ThinStream=>this with{SeaCycle=value},_=>this};
    internal LibraryRimSettings WithStrength(LibraryRunningBorder mode,double value)=>mode switch {
        LibraryRunningBorder.Flow=>this with{FlowStrength=value},LibraryRunningBorder.Water=>this with{WaterStrength=value},
        LibraryRunningBorder.Sweep=>this with{SweepStrength=value},LibraryRunningBorder.Breathe=>this with{BreatheStrength=value},_=>this};
    // The content clip stays fixed while waves move. Reserve room for the largest permitted crest.
    internal double InnerInset(LibraryRunningBorder mode)=>HideBorder ? 0 : mode switch {
        LibraryRunningBorder.ThinStream=>9,
        // Reserve the maximum allowed crest so amplitude/phase changes never
        // move content, names or the running indicator.
        LibraryRunningBorder.SurfaceWave=>1+Math.Max(2.9,1.6+5*.8904676515)*WaveWidth/3.6,
        LibraryRunningBorder.Sunlight=>.9+SunlightWidth,_=>.9+Width};
    internal double InnerRadius(LibraryRunningBorder mode)=>mode is LibraryRunningBorder.ThinStream or LibraryRunningBorder.SurfaceWave or LibraryRunningBorder.Sunlight?12:Math.Max(0,12-InnerInset(mode));
}
