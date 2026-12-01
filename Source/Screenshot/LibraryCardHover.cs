using M = System.Windows.Media;

namespace ScreenshotTranslationUiTester;

internal static class LibraryCardHover
{
    internal const string None = "none";
    internal const double TiltYawDegrees = 8, TiltPitchDegrees = 6;
    internal const double CameraDistanceFactor = 1.4;
    internal const double ShadowSides = 12, ShadowAbove = 4, ShadowBelow = 24;
    internal const int DurationMs = 180;
    internal readonly record struct Pose(M.Matrix Transform,double Shadow);
    internal sealed record Effect(string Id, string Label, bool FollowsPointer, Func<double,double,double,Pose> PoseAt);
    internal static readonly Effect[] Effects =
    [
        new(None, "无", false, (_,_,_) => new(M.Matrix.Identity,0)),
        new("zoom", "放大", false, (t,_,_) => Lift(t,.052,0)),
        new("lift", "上浮", false, (t,_,_) => Lift(t,0,7)),
        new("zoom-lift", "放大 + 上浮", false, (t,_,_) => Lift(t,.052,7)),
        new("tilt", "3D 倾斜", true, (t,_,_) => new(new M.Matrix(1,0,0,1,0,-2*t),.65*t))
    ];
    internal static int Index(string? id)=>Math.Max(0,Array.FindIndex(Effects,x=>x.Id==id));
    internal static Effect Get(string? id)=>Effects[Index(id)];
    internal readonly record struct Insets(int Side, int Top, int Bottom);

    internal static Insets EndPadding(Effect effect, double width, double height)
    {
        if (effect.Id == None) return default;
        double w = width / 2, h = height / 2;
        var full = effect.PoseAt(1, 0, 0);
        double scale = full.Transform.M11, rise = -full.Transform.OffsetY;
        double sides = full.Shadow > 0 ? ShadowSides : 0;
        double above = full.Shadow > 0 ? ShadowAbove : 0;
        double below = full.Shadow > 0 ? ShadowBelow : 0;
        if (effect.FollowsPointer)
        {
            double yaw = Math.Sin(TiltYawDegrees * Math.PI / 180);
            double pitch = Math.Sin(TiltPitchDegrees * Math.PI / 180);
            double distance = Math.Max(width, height) * CameraDistanceFactor;
            scale = distance / Math.Max(1, distance - (w+sides)*yaw - (h+below)*pitch);
            // Pitch followed by yaw contributes a small horizontal displacement.
            sides += (h+below)*pitch*yaw;
        }
        return new((int)Math.Ceiling((w+sides)*scale-w),
            (int)Math.Ceiling((h+above)*scale-h+rise),
            (int)Math.Ceiling(Math.Max(below,(h+below)*scale-h-rise)));
    }
    private static Pose Lift(double t,double zoom,double rise)=>new(new(1+zoom*t,0,0,1+zoom*t,0,-rise*t),rise>0?t:0);
}
