using System.Text.RegularExpressions;

// These FString values have no namespace or localization key. Prepare them
// only for a later exact visible match. Never generate writable FText keys.
internal static class DialogueLiteral
{
    static readonly Regex Include = new(@"(?:dialog(?:ue)?s?|conversation|scenario|story|(?:^|/)script/data/|/tutorial/|/quests?/|/missions?/|/inventory/|/notifications?/|(?:^|/)dt_(?:item|mission|tutorial|quest|notification|objective))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    static readonly Regex Exclude = new(@"(?:editor|material|shader|readme|debug|behavior|/dev/|/plugins/|/fx/|/ai/|/test/|test\.u(?:asset|exp)$|/locali[sz]|/l10n/)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    internal static bool Suitable(string asset)
    {
        int content=asset.IndexOf("/Content/",StringComparison.OrdinalIgnoreCase);
        return content>0 && asset.Length<=1024 && !asset.Any(char.IsControl) &&
            !Exclude.IsMatch(asset) && Include.IsMatch(asset[(content+9)..]);
    }
    internal static bool Sentence(string text) => text.Length is >=12 and <=1200 &&
        text.IndexOfAny(['_','=','{','}','%','@','$','|','[',']'])<0 &&
        text.IndexOfAny(['?','!','.','…','。','！','？','、','」'])>=0 &&
        !text.Contains(" is Is ",StringComparison.OrdinalIgnoreCase) &&
        !text.StartsWith("Compiling ",StringComparison.OrdinalIgnoreCase);
}
