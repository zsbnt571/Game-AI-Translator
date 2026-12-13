namespace ScreenshotTranslationUiTester;

// SHA-256 of scripts emitted by the retained 1.1.240–1.1.253 desktop installers.
internal static class ArchivedTranslationComponents
{
    // These release payloads are used only to verify a previously generated resource against its original.
    private static readonly Lazy<Dictionary<string,Dictionary<string,string>>> Scripts=new(()=>
    {
        using var stream=typeof(ArchivedTranslationComponents).Assembly.GetManifestResourceStream("Fusion.HistoricalScripts.json")
            ??throw new InvalidDataException("内嵌组件缺失。");
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,string>>>(stream)!;
    });
    internal static string? Release(string name,string digest)=>Scripts.Value.GetValueOrDefault(name)?.GetValueOrDefault(digest);

    internal static string WithNumericFields(string bridge)
    {
        using var stream=typeof(ArchivedTranslationComponents).Assembly.GetManifestResourceStream("Fusion.UnrealFieldFormats.lua")!;
        using var reader=new StreamReader(stream);
        return "local fusionFields=(function()\n"+reader.ReadToEnd()+"\nend)().new()\n"+bridge;
    }
    internal static string ReferenceSource(string name)
    {
        using var input=typeof(ArchivedTranslationComponents).Assembly.GetManifestResourceStream("Fusion.Legacy."+name+".gz")
            ??throw new InvalidDataException("内嵌组件缺失。");
        using var stream=new System.IO.Compression.GZipStream(input,System.IO.Compression.CompressionMode.Decompress);
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }
    internal static readonly IReadOnlySet<string> Rgss=new HashSet<string>(StringComparer.Ordinal)
    {
        "15220BEB325421972DFBDA431A3067D2CA76662F98FB8FBB2E402F8991B3D1E5", // 1.2.10-beta
        "E5F4AD54DF809ED6C02D9763EF64691249E7A425F8BAF12B09CC7B04D6B74487",
        "444100DDB5F0B720B7B897593BCED9FEC29237FE7CB4588DFB76B4D36D1AD6A9",
        "DE2A02D1067B6A3FC3A0DEDD475797A5F10F1A27FB3D8ECE4B80E233DC9967E4",
        "85E7861311ACE2F9D632FF1337416B4BBD757908D9D4E1170F4DDC73356ED8BB",
        "F12CDDA05D90E529F62104F6C7E8A6E1900887B46245458BA9DFABDE7ADA717D",
        "E5D21A3332D5C38092F9221A7D53E7C8864906690629E775C374A3524C426DA6"
    };
    internal static readonly IReadOnlySet<string> Renpy=new HashSet<string>(StringComparer.Ordinal)
    {
        "974490E57BA74A0643979EE419ABC2A479599CC6B89B702176E8DF2A442C5BD5", // 240–245
        "E94F4BBE44D676FA187DA1FBE94AE296F0A047F6782CC4A578B0B9BA53958CCD", // 246
        "0E729C404A741EC1E09796176D6746C81E97E4BD49341DB3AFF03B87CDD45BF7", // 247–248
        "AFF472AA928341BC0DC58390B144922450904D21C5A0E622F4DFCDDE7821F016", // 249
        "94F3FF6F662710E4629CA4A1EE7CA32691730CE4F76E600E50EEAB39B3BC0AC8", // 250
        "4992DA04FF6181104FCBF868BA5B0F50E4000AE4BE3200C638AD0C21D4D8B40D", // 251–253
    };
    internal static readonly IReadOnlySet<string> RpgMaker=new HashSet<string>(StringComparer.Ordinal)
    {
        "B385B7595354BF998ED7B2BDE52A53B6209D0B5B84BBEE44263F5F6F9288C86C", // 240–241
        "0C755D8E3969B155E21BFC30544A8055E7285B4F009E27D8EB057742E9337774", // 242
        "AB90A7D38059AA310511C0E240D42E258D2502C3A91CBB2161F5FB6DA7DE48B7", // 243
        "0C7F93D956875555C9A64DDFA84A96201E6AE0DCD6E43C9CBED92CD80237AA5B", // 244
        "8C128C458B03EDE97F6E12B8758573D7FE21BEFE7C847660C9B008846DD7A8B2", // 245
        "3616A95BCD44EFD8135E8FB1B6E5AEC595F6FC37970C74AD8BB1342E42F10024", // 246
        "228306546ACBCD01C766C334714EA2D775BA3F5EAB0382A18C0F1FBBE428A3A3", // 247–248
        "49273B74C3098AC683C5FB2D6DB1F04AFD44AC2B98EE9267D6B925B86BB593C0", // 249
        "E09B4BC4ABBA187185B14F0AA649BFEB42A21743AF9ED1F575A0D61385100A6C", // 250
        "34698FBBFCA297FE18FA67538F5399B51FBDA2F526B683B40C5F81842B353514", // 251
        "648099CB274C9B35B332A653CA18651F7C5C6DC2F0C809591A6E9FAAEA51DC6E", // 252
        "9C25636507D778BAD2598271B8596F1FB0D4328D3BEBF7C87DD30109D55ADECC", // 253
    };
    internal static readonly IReadOnlySet<string> UnityPlugins=new HashSet<string>(StringComparer.Ordinal)
    {
        "A30019F059C8F00B68FB10B68890B0E94125EC4364288AA162D59B67A78549C6", // original 1.1.x UnityEmbeddedIl2Cpp64
        "D99756C44D757462828A2D8A730BD0F8F587D2924F2AE9B901D55AEB09C7770F", // original 1.1.x UnityEmbeddedMono6
        "48537C0FFD390985D4E6F5AC82708FD87B9BA1701BB209CF42D57A04AD8A8EE0",
        "7D80AE5782E7A9EF93BB121727E50831AEE3EC212DE40B1565C05EBD188C1D91",
        "E3BE1F2FE8B1B2ADA5AD1FF14A24304D289115C39B6049D1AE77C3DE467E0D13",
    };
    internal static readonly Dictionary<string,HashSet<string>> UnrealScripts=new(StringComparer.OrdinalIgnoreCase)
    {
        ["main.lua"]=["C5B1A40B9FACFDEE3FE5D07EEFAE4E7CA1706EA06BE0E0104A6608ECB5DD2E29","5B74AF31506F1725CB0AE141C070A644ED3F1D9841CDCD04BC74BE842BC2332F","8DBD54FEEE0D8584B76EAE78D1F005A269D2D48CF1827FEECE75E48E465B8D6C"],
        ["runtime.lua"]=["79317D3D286737029FBE54CBBD633B6C895BB84DCC0DFE623E362C96E23E6D6D"],
        ["option_labels.lua"]=["E5868BB7C4D913B2C8B6C8B42B2BF549683E584DEB80F3907B3C3F79562021D8"],
        ["widget_text.lua"]=["92A3AB1562E6C63D4C320FD1C4ADE7A7F4F5560D684A8D3492AA41A1D21597C9","06D200040EC38ACE7F727F6FBDFBBFD8D8C2804EEEB9B68EB533F7D49EDA67CF"],
    };
}
