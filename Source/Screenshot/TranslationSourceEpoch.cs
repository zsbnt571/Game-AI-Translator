namespace ScreenshotTranslationUiTester;

internal sealed class TranslationSourceEpoch
{
    private string lastKnown="";
    internal long Generation {get;private set;}
    internal long Observe(string current)
    {
        if(current.Length>0)
        {
            if(lastKnown.Length>0 && current!=lastKnown)Generation++;
            lastKnown=current;
        }
        return Generation;
    }
    internal bool Accept(string sent,long generation,string current)=>
        generation==Observe(current) && (sent.Length==0 || sent==current);
}
