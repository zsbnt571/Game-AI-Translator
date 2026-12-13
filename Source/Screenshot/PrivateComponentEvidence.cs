using System.Text;
using System.Text.RegularExpressions;

namespace ScreenshotTranslationUiTester;

internal static class PrivateComponentEvidence
{
    // Callers establish the adapter's private location before examining the protocol.
    internal static bool Matches(string name,byte[] bytes)
    {
        var body=Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
        bool Has(string expression)=>Regex.IsMatch(body,expression,RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
        return name switch
        {
            RenpyGameAdapter.ScriptName =>
                Has("""os\.environ(?:\.get\(\s*|\[\s*)['"]FUSION_RENPY_PIPE['"]""") &&
                Has("""os\.environ(?:\.get\(\s*|\[\s*)['"]FUSION_RENPY_SECRET['"]""") &&
                Has("""\bsend\(\s*\{\s*['"]hello['"]\s*:\s*1\s*,\s*['"]secret['"]\s*:\s*(?:secret\b|os\.environ\[\s*['"]FUSION_RENPY_SECRET['"])"""),
            "main.lua" =>
                Has("""os\.getenv\(\s*['"]FUSION_UNREAL_SESSION['"]""") &&
                Has("""os\.getenv\(\s*['"]FUSION_UNREAL_SECRET['"]""") &&
                Has("""\bwrite\(\s*['"]hello\.json['"]\s*,\s*\{[^}]{0,500}\bsecret\s*=\s*secret\b"""),
            GodotGameAdapter.Script =>
                Has(@"(?m)^\s*extends\s+Node\s*$") &&
                Has("""OS\.get_environment\(\s*['"]FUSION_GODOT_SESSION['"]""") &&
                Has("""OS\.get_environment\(\s*['"]FUSION_GODOT_SECRET['"]""") &&
                Has("""_write\(\s*['"]hello\.json['"]\s*,\s*\{[^}]{0,500}['"]secret['"]\s*:\s*secret\b"""),
            RpgMakerDataAdapter.ScriptName =>
                body.Contains("function createFusionRpgTranslation(") && body.Contains("function createFusionRpgAdvanced(") &&
                Has(@"env\.FUSION_RPG_PIPE\b") && Has(@"env\.FUSION_RPG_SECRET\b") &&
                Has(@"socket\.write\(\s*JSON\.stringify\(\s*\{\s*hello\s*:\s*1\s*,\s*secret\s*:\s*secret\b"),
            _=>false
        };
    }
}
