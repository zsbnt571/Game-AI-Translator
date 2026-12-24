using System.Diagnostics;

namespace ScreenshotTranslationUiTester;

public sealed partial class MainForm
{
    private sealed record ProfileChoice(string? Id,string Label){public override string ToString()=>Label;}
    internal static string InterfaceItemText(object? item)
    {
        if(item is InterfaceLanguageChoice language)return language.ToString();
        if(item is ProfileChoice {Id:not null} profile)
        {
            if(!UiLanguage.IsTranslated)return profile.Label;
            foreach(var suffix in new[]{"（未配置完成）","（未保存）"})
                if(profile.Label.EndsWith(suffix,StringComparison.Ordinal))return profile.Label[..^suffix.Length]+UiLanguage.Exact(suffix);
            return profile.Label;
        }
        return item?.ToString()=="关闭"?(UiLanguage.Current is ApplicationLanguage.SimplifiedChinese or ApplicationLanguage.English or ApplicationLanguage.Russian
            ?UiLanguage.Choose("关闭","Off","Выкл."):UiLanguage.SwitchText(false)):UiLanguage.Text(item?.ToString());
    }
    private ApiSettings? _draftOriginal;
    private string _draftOriginalName="",_draftOrigin="用户创建";
    private bool _draftNew,_guardingProfile;
    private int _lastSettingsCategory;
    private CancellationTokenSource? _profileTestCancellation;
    private string? _testedIdentity,_testedProfile;
    private ApiSettings ReadProfileDraft()
    {
        if (FreeTranslationProfiles.IsBuiltIn(_editingProfile)) return FreeTranslationProfiles.Create(_editingProfile!);
        return _profileDraft.Snapshot();
    }
    private bool ProfileHasChanges=>_draftOriginal is not null&&(_draftNew||ProfileDraftName.Trim()!=_draftOriginalName||FusionConfiguration.ConnectionIdentity(ReadProfileDraft())!=FusionConfiguration.ConnectionIdentity(_draftOriginal));
    private void PopulateProfiles()
    {
        _loadingFusion=true;
        var fusion=_fusion!;
        try{
            UpdateNativeProfileChoices();
        }
        finally{_loadingFusion=false;}
    }
    private void LoadFusionUi()
    {
        _editingProfile=_fusion!.State.CommonProfile;PopulateProfiles();
        _loadingFusion=true;var shortcut=GameShortcut.TryNormalize(_fusion.State.EmbeddedToggleKey,out var loadedKey)?loadedKey:"F8";_nativeEmbeddedShortcut=shortcut;_loadingFusion=false;
        // Restored game recognition runs asynchronously after the first paint.
        RefreshFusionChrome();
    }
    private void LoadEditedProfile()
    {
        if (_editingProfile is null) return;
        bool builtIn = FreeTranslationProfiles.IsBuiltIn(_editingProfile);
        var p = builtIn ? FreeTranslationProfiles.Create(_editingProfile) : _fusion!.State.Profiles.GetValueOrDefault(_editingProfile);
        if (p is null) return;
        _draftNew=false;_draftOrigin=builtIn ? "Fusion" : _fusion!.State.ProfileInfo[_editingProfile].Origin;LoadDraft(p,_fusion!.Name(_editingProfile));
    }
    private void LoadDraft(ApiSettings p,string name)
    {
        _loadingFusion=true;_applyingSettings=true;
        try{
            _draftOriginal=ApiSettingsSnapshot.Copy(p);_draftOriginalName=name;
            _profileDraft.Load(p,name);
        }finally{_loadingFusion=false;_applyingSettings=false;}
        PopulateProfiles();ProfileEdited();RefreshFusionChrome();
    }
    private void ProfileEdited()
    {
        if(_loadingFusion||_applyingSettings||_draftOriginal is null)return;
        var p=ReadProfileDraft();SafeDiagnosticOutput.RegisterCredential(p.ApiKey);
        var identity=FusionConfiguration.ConnectionIdentity(p);
        if(_testedIdentity!=identity||_testedProfile!=_editingProfile)
        { _profileTestCancellation?.Cancel();ProfileTestMessage="当前编辑内容尚未测试。测试不会保存或应用方案。"; }
        var missing=FusionConfiguration.MissingConnection(p);
        ProfileSaveMessage=(ProfileHasChanges?"未保存修改":"已保存")+(missing.Count>0?" · 草稿，缺少："+string.Join("、",missing):" · 配置完整，连接结果见上方");
        var host=Uri.TryCreate(p.ApiUrl,UriKind.Absolute,out var uri)?uri.Host:"尚未填写地址";
        _profileDraft.Origin=FreeTranslationProfiles.IsBuiltIn(_editingProfile) ? p.ApiUrl : $"来源：{_draftOrigin} · 接收服务：{host}\n协议：OpenAI 兼容格式（实际请求发送至上方接口地址）";
        var refs=_editingProfile is null?[]:_fusion!.References(_editingProfile);
        _profileDraft.Usage=refs.Length>0?"配置引用："+string.Join("；",refs)+"。保存会影响这些功能后续使用的方案，不表示任务正在运行。":"没有模式使用此方案，保存不会自动应用。";
    }
    private bool SaveProfileEditor()
    {
        if(_editingProfile is null)return false;
        if(FreeTranslationProfiles.IsBuiltIn(_editingProfile))return true;
        try{
            var p=ReadProfileDraft();ChatRequestParameters.Parse(p.AdvancedApiParameters);var missing=FusionConfiguration.MissingConnection(p);
            if(missing.Count>0&&AppDialog.Show(this,"保存未完成草稿","仍缺少："+string.Join("、",missing)+"。保存为草稿，补全前不能用于翻译。",AppDialogKind.Confirmation)!=DialogResult.Yes)return false;
            _fusion!.SaveProfile(_editingProfile,ProfileDraftName,p,_draftOrigin);LoadEditedProfile();
            ProfileSaveMessage="保存成功 · "+_fusion.Name(_editingProfile)+(missing.Count>0?"（未完成草稿）":" · 已从文件重载复核整份方案");
            return true;
        }catch(Exception ex){ProfileSaveMessage="保存失败，编辑内容已保留："+SafeDiagnosticOutput.ExceptionSummary(ex);return false;}
        finally{}
    }
    private bool ConfirmProfileLeave()
    {
        if(_guardingProfile||!ProfileHasChanges)return true;
        _guardingProfile=true;
        try{
            var result=FusionProfileDialogs.Unsaved(this,ProfileDraftName,UiSettings);
            if(result==DialogResult.Cancel)return false;
            if(result==DialogResult.Yes)return SaveProfileEditor();
            _profileTestCancellation?.Cancel();
            if(_draftNew)_editingProfile=_fusion!.State.CommonProfile;
            LoadEditedProfile();return true;
        }finally{_guardingProfile=false;}
    }
    private void NewProfile()
    {
        if(!ConfirmProfileLeave())return;
        var template=FusionProfileDialogs.Template(this,UiSettings);if(template is null)return;
        var p=ApiSettingsSnapshot.Copy(CurrentSettings);p.ApiKey="";p.CustomTranslationPrompt="";
        p.TranslationProviderKind=TranslationProviderKind.OpenAiCompatible;p.TranslationProvider="openai-compatible";p.ProviderDisplayName="";
        p.RefusalModel="";p.RefusalProfileId="";
        p.ApiUrl=FusionProfileDialogs.TemplateUrl(template.Value);
        p.Model=template.Value switch{0=>"deepseek-v4-flash",1=>"gpt-4.1-mini",_=>""};p.AllowEmptyApiKey=template.Value==3;p.AdvancedApiParameters="";
        _editingProfile=Guid.NewGuid().ToString("N");_draftNew=true;_draftOrigin="用户从接口模板新建";
        LoadDraft(p,UniqueProfileName(UiLanguage.Text("新方案")));FocusProfileName();
    }
    private string UniqueProfileName(string basis){var name=basis;var n=2;while(_fusion!.State.ProfileInfo.Values.Any(x=>x.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))name=basis+" "+n++;return name;}
    private void CopyProfile()
    {
        if(FreeTranslationProfiles.IsBuiltIn(_editingProfile))return;
        if(!ConfirmProfileLeave())return;
        var p=ApiSettingsSnapshot.Copy(_draftOriginal!);var name=UniqueProfileName(_draftOriginalName+UiLanguage.Text(" · 副本"));
        _editingProfile=Guid.NewGuid().ToString("N");_draftNew=true;_draftOrigin="用户复制";LoadDraft(p,name);
    }
    private void DeleteProfile()
    {
        if(_editingProfile is null||FreeTranslationProfiles.IsBuiltIn(_editingProfile))return;
        if(_draftNew){if(ConfirmProfileLeave())LoadEditedProfile();return;}
        var refs=_fusion!.References(_editingProfile);string? replacement=null;
        if(refs.Length>0)
        {
            var choices=_fusion.State.Profiles.Keys.Where(id=>id!=_editingProfile).Select(id=>(Id:id,Name:_fusion.Name(id))).ToArray();
            if(choices.Length==0){ProfileSaveMessage="这是唯一的 API 方案。请先新建一个替代方案，再删除当前方案。";return;}
            {
                using var dialog=new NativeProfileDeleteDialog(_fusion.Name(_editingProfile),refs,choices);
                if(dialog.ShowDialog(this)!=DialogResult.OK){ProfileSaveMessage=UiLanguage.Text("没有删除。");return;}
                replacement=dialog.ReplacementId;
            }
        }
        else if(AppDialog.Show(this,"删除方案","删除“"+ProfileDraftName+"”？当前没有模式或公共默认引用它。",AppDialogKind.DestructiveConfirmation,actionLabel:"删除方案")!=DialogResult.Yes)
        {ProfileSaveMessage=UiLanguage.Text("没有删除。");return;}
        try{_fusion.DeleteProfile(_editingProfile,replacement);_profileTestCancellation?.Cancel();_editingProfile=replacement??_fusion.State.CommonProfile;LoadEditedProfile();ProfileSaveMessage=replacement is null?"方案已删除，其他方案保持不变。":"方案已删除，原有引用已改用所选方案。运行中的翻译任务保留原配置。";}
        catch(Exception ex){ProfileSaveMessage=SafeDiagnosticOutput.ExceptionSummary(ex);}
    }
    private void PersistProfileChoice(string? id,bool common,bool embedded)
    {
        try{
            if(embedded&&_selectedGame is { } game)
            {
                if(id is null)throw new InvalidOperationException("请选择此游戏的翻译方案。");
                _=SelectGameServiceAsync(game,id);
                return;
            }
            else _fusion!.Change(next=>{FreeTranslationProfiles.Materialize(next,id);if(common){if(id is null)throw new InvalidOperationException("请选择公共默认方案。");next.CommonProfile=id;}else if(!embedded)next.ScreenshotProfile=id;else next.EmbeddedProfile=id;});
            PopulateProfiles();RefreshFusionChrome();ProfileEdited();DesktopStatus="方案选择已保存；截图新任务使用，游戏配置需应用后生效。";
        }catch(Exception ex){PopulateProfiles();DesktopStatus="选择保存失败："+SafeDiagnosticOutput.ExceptionSummary(ex);}
    }
    private void EditModeProfile(bool embedded)
    {
        EnsureSettingsCategory(3);
        if(!ConfirmProfileLeave())return;
        _profileReturnPage=embedded?"内嵌翻译":"主页";
        _profileDraft.Returning=true;_profileDraft.ReturnLabel=embedded?"保存并返回游戏":"保存并返回截图";
        _editingProfile=embedded&&_selectedGame is { } game?_fusion!.GameProfileId(game.ExePath):_fusion!.SelectedId(embedded);LoadEditedProfile();ShowPage("设置");WpfSelectSettings(3);
    }
    private void SaveFusionState()
    {
        if(_fusion is null)return;var key=_nativeEmbeddedShortcut;
        if(_fusion.State.EmbeddedToggleKey!=key)_fusion.Change(next=>next.EmbeddedToggleKey=key);
    }
    private async Task TestProfileAsync()
    {
        if(_profileDraft.Testing)return;
        var snapshot=ReadProfileDraft();var missing=FusionConfiguration.MissingConnection(snapshot);
        if(missing.Count>0){ProfileTestMessage="无法测试，请填写："+string.Join("、",missing);return;}
        try{ChatRequestParameters.Parse(snapshot.AdvancedApiParameters);}catch(Exception ex){ProfileTestMessage=SafeDiagnosticOutput.ExceptionSummary(ex);return;}
        _testedIdentity=FusionConfiguration.ConnectionIdentity(snapshot);_testedProfile=_editingProfile;
        var identity=_testedIdentity;var id=_editingProfile;var sw=Stopwatch.StartNew();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(Math.Clamp(snapshot.RequestTimeoutSeconds,1,45)));
        _profileTestCancellation=cancel;_profileDraft.Testing=true;ProfileTestMessage="正在测试当前编辑内容…";
        try{
            var response=await _translationService.TestConnectionAsync(snapshot,cancel.Token);
            if(string.IsNullOrWhiteSpace(response.Text))throw new InvalidDataException("服务返回空译文。");
            if(id==_editingProfile&&identity==FusionConfiguration.ConnectionIdentity(ReadProfileDraft()))ProfileTestMessage=$"测试成功 · 收到有效译文 · {sw.Elapsed.TotalSeconds:0.00} 秒 · 未自动保存";
        }catch(Exception ex){if(id==_editingProfile&&identity==FusionConfiguration.ConnectionIdentity(ReadProfileDraft()))ProfileTestMessage=$"测试失败 · {sw.Elapsed.TotalSeconds:0.00} 秒："+SafeDiagnosticOutput.ExceptionSummary(ex);}
        finally{_profileTestCancellation=null;if(!IsDisposed){_profileDraft.Testing=false;}}
    }
}

internal static class FusionProfileDialogs
{
    internal static string TemplateUrl(int index)=>index switch{0=>"https://api.deepseek.com",1=>"https://api.openai.com/v1",_=>""};
    internal static string AddressHelp(string? address)
    {
        string sample=Enumerable.Range(0,2).Select(TemplateUrl).FirstOrDefault(url=>url.Equals(address?.TrimEnd('/'),StringComparison.OrdinalIgnoreCase))??TemplateUrl(1);
        return UiLanguage.FormatTemplate("填写服务商提供的 OpenAI 兼容地址，例如 {0}。",sample);
    }
    internal static DialogResult Unsaved(IWin32Window owner,string name,ApiSettings settings)
    {
            using var dialog=new NativeProfileDialog("方案有未保存修改","方案有未保存修改","“"+name+"”的 API 连接尚未保存。保存连接、放弃修改，或取消并继续编辑；下方翻译内容单独保存。",false);
            return dialog.ShowDialog(owner);
    }
    internal static int? Template(IWin32Window owner,ApiSettings settings)
    {
            using var dialog=new NativeProfileDialog("新建翻译方案","选择接口模板","模板仅预填接口地址和模型，继续后可编辑。",true);
            return dialog.ShowDialog(owner)==DialogResult.OK?dialog.TemplateBox!.SelectedIndex:null;
    }
}
