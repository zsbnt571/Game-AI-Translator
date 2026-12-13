namespace ScreenshotTranslationUiTester;

// A trial keeps the original per-line keys, including authored line breaks.
// The text box is only a preview. It cannot change the speaker of another line.
internal sealed record CharacterTrial(GameInfo Game,ApiSettings Settings,string Id,string Name,string[] Lines,int Available)
{
    internal const int Limit=4000;
    internal const int BatchSize=10;
    internal string Text=>string.Join("\r\n",Lines);
    internal int RequestsPerSide=>(Lines.Length+BatchSize-1)/BatchSize;

    internal static CharacterTrial? Create(GameInfo game,ApiSettings settings,GamePeoplePanel.Person? person)
    {
        if(person==null)return null;
        var sources=person.Lines.Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal).ToArray();
        if(sources.Length==0)return null;
        var lines=new List<string>();int remaining=Limit;
        foreach(string source in sources)
        {
            int length=source.ReplaceLineEndings("\r\n").Length;
            if(lines.Count!=0)remaining-=2;
            if(length>remaining)
            {
                if(lines.Count==0)
                {
                    var text=source.ReplaceLineEndings("\r\n");
                    int end=System.Globalization.StringInfo.ParseCombiningCharacters(text).LastOrDefault(i=>i<=Limit);
                    if(end>0)lines.Add(text[..end].TrimEnd());
                }
                break;
            }
            lines.Add(source);remaining-=length;
        }
        if(lines.Count==0||string.IsNullOrWhiteSpace(lines[0]))return null;
        return new(game,ApiSettingsSnapshot.Copy(settings),person.Id,person.Name,lines.ToArray(),sources.Length)
            {Truncated=lines.Count!=sources.Length||lines[0]!=sources[0]};
    }
    internal bool Truncated{get;init;}

    internal sealed record Choice(CharacterGenderSelection Gender);

    // Both the persisted retranslation and the in-memory trial pass through
    // the same term selection, prompt assembly, attribution and batch rules.
    internal static Task<Dictionary<string,string>> TranslateGroup(GameInfo game,ApiSettings settings,
        TranslationWorkspaceStore.Document doc,string[] group,string? characterId,Choice? trial,
        Func<string,ApiSettings,CancellationToken,Task<string>> provider,CancellationToken token)
    {
        var profiles=GameCharacterProfiles.For(game.ExePath);
        var syntax=EmbeddedGameAdapters.TextSyntax(game);
        var a=ApiSettingsSnapshot.Copy(settings);var b=ApiSettingsSnapshot.Copy(settings);
        RpgTranslationPrompts.Configure(settings,a,b);
        var prompts=TranslationWorkspaceStore.WithTerms(doc,group,a,b,syntax);
        var contexts=GameCharacterAgreement.Combine(profiles,settings,group,new Dictionary<string,GameDialogueContext>(),allowCatalog:true);
        if(characterId!=null)
        {
            var attributed=new Dictionary<string,GameDialogueContext>(contexts,StringComparer.Ordinal);
            foreach(string source in group)
            {
                GameDialogueContext? verified=null;
                if(game.AdapterId=="unreal")verified=profiles.UnrealReview(source,characterId,settings);
                if(verified is null&&profiles.TryResolve(source,out var role,allowCatalog:true)&&role.CharacterId==characterId)
                    verified=GameCharacterAgreement.ForSpeaker(role,settings);
                // Related lines can also just mention this name. Only override
                // a verified speaker, never assign the role to a bystander.
                if(verified?.Character is not {} actor)continue;
                if(trial!=null)
                {
                    string gender=trial.Gender switch {CharacterGenderSelection.Male=>"male",CharacterGenderSelection.Female=>"female",_=>"unknown"};
                    actor=actor with{Gender=gender,Selection=trial.Gender,Revision=GameCharacterBinding.Hash(characterId+"|"+gender)};
                }
                if(GameDialogueContext.Create(verified.Previous,character:actor) is {} context)attributed[source]=context;
            }
            contexts=attributed;
        }
        return RpgTranslationBatch.Translate(group,prompts.Single,prompts.Batch,provider,token,syntax:syntax,terms:doc.Terms,dialogueContexts:contexts);
    }

    internal async Task<string> Run(ApiSettings settings,CharacterGenderSelection gender,
        Func<string,ApiSettings,CancellationToken,Task<string>> provider,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var doc=TranslationWorkspaceStore.For(Game.ExePath,settings).Snapshot(true);
        using var lit=GameTranslationLiterals.ForGame(Game.ExePath);
        using var ren=RenpyTranslationText.ForGame(Game.ExePath);
        var output=new List<string>();
        foreach(var group in Lines.Chunk(BatchSize))
        {
            token.ThrowIfCancellationRequested();
            var replies=await TranslateGroup(Game,settings,doc,group,Id,new(gender),provider,token);
            token.ThrowIfCancellationRequested();
            foreach(var source in group)
            {
                if(!replies.TryGetValue(source,out string? text)||!TranslationLineLayout.PreservesAuthoredLines(source,text,null))
                {
                    if(replies is RpgTranslationBatchResult details&&details.Failures.TryGetValue(source,out var reason))
                        throw new IOException(UiLanguage.Text(TranslationAttemptStatus.Reason(reason)));
                    throw new IOException(UiLanguage.Text("未收到完整译文。"));
                }
                output.Add(text);
            }
        }
        return string.Join("\r\n",output);
    }
}
