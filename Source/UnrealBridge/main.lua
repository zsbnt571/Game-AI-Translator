-- Fusion Unreal bridge, protocol 76. Native localization identities are updated
-- through initialized FPolyglotTextData. A live-unbound-widget fallback preserves
-- dynamic delegates when native identity lookup cannot support a label.
local bridgeStarted=os.clock()
local folder,secret=os.getenv('FUSION_UNREAL_SESSION'),os.getenv('FUSION_UNREAL_SECRET')
local function steamSession()
 local id=os.getenv('SteamAppId')
 if not id or not id:match('^[1-9]%d*$') or #id>10 then return end
 local pipe=io.open('\\\\.\\pipe\\fusion-ue-steam-'..id,'r+b')
 if not pipe then return end
 local ok,payload=pcall(function()
  pipe:setvbuf('no')
  local header=pipe:read(4)
  if not header or #header~=4 then return end
  local a,b,c,d=header:byte(1,4)
  local n=a+b*256
  if c~=0 or d~=0 or n==0 or n>16384 then return end
  local body=pipe:read(n)
  if body and #body==n then return body end
 end)
 pipe:close()
 if ok then return payload end
end
local pending
if not folder and not secret then
 pending=steamSession()
 if not pending then return end
elseif not folder or not secret or #secret~=64 then return end
local reported=debug.getinfo(1,'S').source:sub(2):match('^(.*[/\\])')
local script=(pending and reported) or 'ue4ss/Mods/FusionTranslation/Scripts/'
local jsonChunk=loadfile(script..'json.lua','t')
if not jsonChunk then
 script=pending and 'ue4ss/Mods/FusionTranslation/Scripts/' or os.getenv('FUSION_UNREAL_SCRIPTS') or reported
 jsonChunk=assert(loadfile(script..'json.lua','t'))
end
local json=jsonChunk()
local translationStart=os.getenv('FUSION_UNREAL_TRANSLATION')
local engineVersion=os.getenv('FUSION_UNREAL_ENGINE') or ''
if pending then
 local ok,values=pcall(json.decode,pending)
 if not ok or type(values)~='table' then return end
 folder,secret=values.FUSION_UNREAL_SESSION,values.FUSION_UNREAL_SECRET
 if type(folder)~='string' or type(secret)~='string' or #secret~=64 then return end
 translationStart=values.FUSION_UNREAL_TRANSLATION
 engineVersion=values.FUSION_UNREAL_ENGINE or ''
 pending=nil
end
if not engineVersion:match('^[45]%.%d%d?$') then engineVersion='unreported' end
local function module(name)
 return assert(loadfile(script..name,'t'))()
end
local fonts=module('fonts.lua')
local runtimeFactory=module('runtime.lua')
local textApiFactory=module('text_api.lua')
local widgetTextFactory=module('widget_text.lua')
local fieldFormats=module('field_formats.lua').new()
local optionFactory=module('option_labels.lua')
local textStream=module('text_stream.lua').new()
local firstCached,cacheRevision={},0
local slateFactory=module('slate.lua')
local function read(name,limit)
 local f=io.open(folder..'/'..name,'rb');if not f then return nil end
 local size=f:seek('end');f:seek('set');if not size or size>limit then f:close();error('IPC size limit') end
 local s=f:read('*a');f:close();return s
end
local function parse(name,limit) local s=read(name,limit);if s then return json.decode(s) end end
local function write(name,value)
 local encoded=json.encode(value)
 local path=folder..'/'..name;local f=assert(io.open(path..'.tmp','wb'))
 f:write(encoded);f:close();assert(os.rename(path..'.tmp',path))
end
local lib,intl,culture,textApi
local scratchPath
local scratchRowName='FusionScratch_'..(folder:match('([^/\\]+)[/\\]*$') or 'Session'):gsub('[^%w_]','')
local ready=false
local function objectPath(object) return object:GetFullName():match('%s(.+)$') end
local function scratchRow(path)
 local current=StaticFindObject(path)
 if not current or not current:IsValid() or objectPath(current)~=path or not current:IsA('/Script/Engine.DataTable') then return nil end
 local structure=current:GetRowStruct()
 if not structure or not structure:IsValid() or objectPath(structure)~='/Script/CoreUObject.PolyglotTextData' then return nil end
 -- FindRow returns borrowed memory. Resolve it anew in this game-thread
 -- callback; a previous wrapper's IsValid can survive UObject address reuse.
 return current:FindRow(scratchRowName)
end
local function ensureScratch()
 if scratchPath then
  local ok,currentRow=pcall(scratchRow,scratchPath)
  if ok and currentRow then return currentRow end
  scratchPath=nil
 end
 -- Use the engine's reflected NewObject path. The loader's direct native
 -- StaticConstructObject call has a different ABI on some UE builds.
 local gameplay=StaticFindObject('/Script/Engine.Default__GameplayStatics')
 local created=gameplay:SpawnObject(StaticFindObject('/Script/Engine.DataTable'),lib)
 assert(created:IsValid(),'Localization scratch construction failed')
 local path=assert(objectPath(created),'Localization scratch path unavailable')
 local current=StaticFindObject(path)
 assert(current and current:IsValid() and objectPath(current)==path and current:IsA('/Script/Engine.DataTable'),'Localization scratch type mismatch')
 current.RowStruct=StaticFindObject('/Script/CoreUObject.PolyglotTextData')
 current:AddRow(scratchRowName,{})
 local currentRow=assert(scratchRow(path),'Localization scratch row unavailable')
 -- Only a path and a private row-name marker survive the callback. Do not
 -- root the temporary object or retain a raw table/row wrapper between uses.
 scratchPath=path
 return currentRow
end
local entries,bySource,catalog,translations,changed={},{},{},{},{}
local preparedSources,preparedCount={},0
local seenDisplay,seenCount={},0
local function rememberDisplay(source)
 if seenCount<50000 and type(source)=='string' and #source>0 and #source<=24000 and not seenDisplay[source] then
  seenDisplay[source]=true;seenCount=seenCount+1
 end
end
local resourceProof={}
local preserved={}
local identities,blockedIdentities,protectedCultures,identityOwners={},{},{},{}
local candidates,candidateConflicts,retryCursor={},{},1
local function isCandidate(e) return e.provenance=='blueprintLocalizedCandidate' or e.provenance=='nativeLocalizedCandidate' end
local function bounded(value,maximum,empty)
 return type(value)=='string' and (empty or #value>0) and #value<=maximum and not value:find('\0',1,true)
end
local function validIdentity(e)
 return type(e)=='table' and bounded(e.ns,4096,true) and bounded(e.key,4096,false) and bounded(e.source,24000,false)
end
local runtime,widgetText,slate,optionLabels
local displayTranslations,blueprintSources,blueprintCatalog={},{},{}
-- A prompt can localize either half first. An ambiguous translation may
-- still identify a displayed action, but cannot recover a unique source.
local displayOrigins={}
local function indexDisplay(source,value)
 if #source>600 or #value>600 or value==source then return end
 local old=displayOrigins[value]
 if old==nil then displayOrigins[value]=source
 elseif type(old)=='string' and old~=source then displayOrigins[value]={sample=source}
 elseif type(old)=='table' then old.sample=source end
end
local blueprintReceipts,blueprintOrder,blueprintCursor={},{},1
local function confirmBlueprint(source)
 if source and blueprintCatalog[source] and not blueprintReceipts[source] and #blueprintOrder<100000 then
  blueprintReceipts[source]=true;blueprintOrder[#blueprintOrder+1]=source
 end
end
local function blueprintReadback()
 local rows,bytes={},0
 for _=1,math.min(64,#blueprintOrder) do
  local source=blueprintOrder[blueprintCursor]
  if bytes+#source>65536 then break end
  bytes=bytes+#source;rows[#rows+1]=source;blueprintCursor=blueprintCursor%#blueprintOrder+1
 end
 return rows
end
local nextRuntimeScanAt=0
local timing={callbacks=0,requestReads=0,lastPumpMs=0,maxPumpMs=0,timeBasis='os.clock'}
local resumeAfterCulture=false
local enabled=false;local epoch,lastId,busy,stopped=0,0,false,false
local fontTexts,protectedFontTexts={},{}
local function protectDisplay(value)
 if bounded(value,48000,false) then protectedFontTexts[value]=true end
end
local integration={conflictingIdentities=0,invalidIdentities=0,duplicateIdentities=0,visibleCacheRefreshes=0,
 maintenanceCachePasses=0,incrementalFontPasses=0}
local fontUpdateNeeded=false
local lastRequest=os.time();local skipped=0
local jobs={};local enqueue=function(action) jobs[#jobs+1]=action end
local restore,batch
local deferredCultures={}
local function changeKey(e,language) return e.ns..'\0'..e.key..'\0'..language end
local function clearChange(key)
 local record=changed[key];if not record then return end
 local id=record.e.ns..'\0'..record.e.key
 if identityOwners[id] then identityOwners[id][key]=nil;if not next(identityOwners[id]) then identityOwners[id]=nil end end
 changed[key]=nil
end
local function releaseIdentity(id)
 for key in pairs(identityOwners[id] or {}) do changed[key]=nil end
 identityOwners[id]=nil
end
local function cultureProtected(id,language) return protectedCultures[id] and protectedCultures[id][language] end
local function protectCulture(id,language)
 protectedCultures[id]=protectedCultures[id] or {};protectedCultures[id][language]=true
end
local deferredRestoreCode='restore-culture-not-active'
local function deferredRestore()
 error({code=deferredRestoreCode,message='Localization restoration culture not active'},0)
end
local function restorationSummary(allChanges)
 local count,cultures=0,{}
 local pendingByCulture=deferredCultures
 if allChanges then
  pendingByCulture={}
  for _,change in pairs(changed) do pendingByCulture[change.culture]=(pendingByCulture[change.culture] or 0)+1 end
 end
 for language,pending in pairs(pendingByCulture) do count=count+pending;cultures[#cultures+1]=language end
 table.sort(cultures);return count,cultures
end
local lastStatusLog=0
local function statusLog(state,kind)
 -- Only fixed states and numeric counters enter the loader log: no source
 -- text, exception strings, identity keys, paths, or session credentials.
 local now=os.time()
 if state=='running' and now-lastStatusLog<30 then return end
 lastStatusLog=now
 local ok,count=pcall(fonts.count)
 local detailOk,details=pcall(function() return fonts.diagnostics and fonts.diagnostics() or {} end)
 local errors=detailOk and type(details)=='table' and tonumber(details.errors) or 0
 local runtimeOk,runtimeDetail=pcall(function() return runtime and runtime.status() or {} end)
 local apiOk,apiDetail=pcall(function() return textApi and textApi.status() or {} end)
 local apiStates={['out-last-3']=true,['out-last-4']=true,['out-middle-4']=true,['metadata-unavailable']=true,
  ['missing-function']=true,['unsupported-signature']=true,['native-out-argument-not-consumed']=true,
  ['call-failed']=true,['invalid-return-type']=true,['invalid-out-value']=true,['not-found']=true,['ready']=true,
  ['identity-not-returned']=true,['identity-changed-or-lost']=true,['source-changed-or-lost']=true,
  ['two-identities-and-sources-confirmed']=true}
 local function apiState(v) return apiStates[v] and v or 'not-tested' end
 local query=apiOk and apiDetail.metadata and apiDetail.metadata.FindTextInLocalizationTable or {}
 local queryResult=apiOk and apiDetail.results and apiDetail.results.FindTextInLocalizationTable
 local function numeric(t,key) return type(t)=='table' and tonumber(t[key]) or 0 end
 pcall(print,string.format('[FusionBridge] state=%s kind=%s pending=%d fontRecords=%d fontErrors=%d maxPumpMs=%.2f maxEnumerationMs=%.2f maxTableMs=%.2f maxFontUpdateMs=%.2f scans=%d fontHints=%d eventApplied=%d eventErrors=%d shownApplied=%d shownPending=%d shownErrors=%d maxShownMs=%.2f queryLayout=%s queryStage=%s identityDetail=%s\n',
  state,kind or 'none',batch and math.max(0,#jobs-batch.index+1) or 0,ok and tonumber(count) or -1,errors or 0,
  timing.maxPumpMs,numeric(runtimeOk and runtimeDetail,'maxEnumerationMs'),numeric(runtimeOk and runtimeDetail,'maxTableMs'),
  numeric(detailOk and details,'maxUpdateMs'),numeric(runtimeOk and runtimeDetail,'scanCalls'),numeric(detailOk and details,'hintVisits'),
  numeric(details,'eventApplied'),numeric(details,'eventErrors'),numeric(details,'shownApplied'),numeric(details,'shownPending'),numeric(details,'shownErrors'),numeric(details,'maxShownMs'),
  apiState(query.layout),apiState(queryResult),apiState(runtimeOk and runtimeDetail.identityDetail)))
end
-- One persistent game-thread callback owns all bridge state. The pinned loader
-- shares a Lua registry between its async and hook stacks, so bouncing between
-- LoopAsync/ExecuteWithDelay and game-thread callbacks is not safe even when a
-- Lua 'busy' flag prevents two translation batches from running together.
local function schedule(action,finished,restoring)
 assert(not batch,'Localization batch already active')
 busy=true;jobs={};batch={index=1,finished=finished,rollingBack=restoring or false}
 local current=batch
 enqueue(function() current.result=action() end)
end
local function failureText(current,err)
 local message=tostring(type(err)=='table' and err.message or err):sub(1,512)
 current.failure=current.failure and (current.failure..'; '..message):sub(1,1024) or message
end
local function rollback(current,err)
 if not current.failure then statusLog('failed',current.rollingBack and 'restoration' or 'batch') end
 failureText(current,err);enabled=false
 if type(err)=='table' and err.code==deferredRestoreCode then current.deferredFailure=true
 else current.nonDeferredFailure=true end
 if current.rollingBack then return end
 current.rollingBack=true;jobs={};current.index=1
 -- Queue even the restoration setup; an error in it must not escape the pump.
 enqueue(function() if restore then restore() end end)
end
local function advanceBatch(deadline)
 local current=batch;if not current then return end
 -- A cold catalog can contain thousands of lookups. Do not charge those
 -- against the quota for write/restore jobs. Both share the same deadline,
 -- and the extra allowance applies only to the original admission range.
 local count,admissions=0,0
 -- On large cold catalogues, a fixed entry limit can waste most of the
 -- 3 ms slice while the next game-thread callback may be many frames away.
 -- Scale only admission work. Native writes and rollback keep their quota.
 local limit=current.admissionLimit or 256
 while current.index<=#jobs and count<32 and admissions<limit and os.clock()<deadline do
  local job=jobs[current.index]
  if not current.failure and current.catalogFirst and current.index>=current.catalogFirst and current.index<=current.catalogLast then
   admissions=admissions+1
  else count=count+1 end
  local ok,result=pcall(job)
  if ok then
   -- A bounded restoration step can keep its place until its records drain.
   if result==false then break end
   current.index=current.index+1
  else
   if current.rollingBack then current.index=current.index+1 end
   rollback(current,result)
  end
 end
 -- A catalog/apply batch can span many game frames. Newly written Chinese
 -- needs its font opportunity before yielding this frame, not only once the
 -- entire catalog finishes. Ownership and the font module's bounds still apply.
 local finished=current.index>#jobs
 if enabled and (fontUpdateNeeded or finished) then
   local ok,err=pcall(fonts.update,fontTexts,protectedFontTexts,fontUpdateNeeded)
   if not ok then rollback(current,err);return end
   if fontUpdateNeeded and not finished then integration.incrementalFontPasses=integration.incrementalFontPasses+1 end
   fontUpdateNeeded=false
 end
 if finished then
  batch=nil;busy=false;jobs={}
  -- The outer pump guard also covers completion/IPC errors. A job failure is
  -- never converted into a successful disable or restored acknowledgement.
   current.finished(not current.failure,current.failure or current.result,nil,
    current.deferredFailure and not current.nonDeferredFailure)
 end
end
local function existingChinese(e)
 local declared=(e.culture or ''):lower():gsub('_','-')
 if declared:match('^ja$') or declared:match('^ja%-') or declared:match('^ko$') or declared:match('^ko%-') then
  local native
  for language,value in pairs(e.localized or {}) do
   local normalized=language:lower():gsub('_','-')
   if normalized==declared then native=value;break end
  end
  -- A patched resource can retain Japanese/Korean package metadata while its
  -- actual source has already changed. Preserve that conflicting identity;
  -- declaring the whole package Japanese is not proof this string is original.
  if native and native~=e.source then return true end
  for language,value in pairs(e.localized or {}) do
   local normalized=language:lower():gsub('_','-')
   if (normalized=='zh' or normalized:match('^zh%-')) and value==e.source and value~=native then return true end
  end
  -- Unchanged Japanese/Korean source remains eligible, including Han-only
  -- words shared with Chinese. Do not guess their language from script alone.
  return false
 end
 local han=false
 for _,code in utf8.codes(e.source) do
  if code>=0x3040 and code<=0x30ff then return false end
  if code>=0x3400 and code<=0x9fff then han=true end
 end
 return han
end
-- A translated name inside a larger sentence does not identify that sentence.
-- Keep culture/resource protection separate from exact display receipts.
local function isDisplay(source)
 local origin=displayOrigins[source]
 local key=type(origin)=='table' and origin.sample or origin
 if key and (displayTranslations[key] or translations[key])==source then return true end
 return not source:find('[A-Za-z]') and existingChinese({source=source})
end
-- A lookup candidate remains available for instant cache hits and live
-- confirmation. Its mere presence in an executable does not justify sending
-- editor descriptions or internal diagnostics to a translation provider.
local function enqueueText(source)
 if not catalog[source] then catalog[source]=true;catalog[#catalog+1]=source end
end
local function prepareSource(source)
 if bounded(source,24000,false) then textStream.add(source,false) end
 if catalog[source] or preparedCount>=100000
  or not bounded(source,24000,false) or existingChinese({source=source}) then return end
 preparedSources[source]=true;preparedCount=preparedCount+1;enqueueText(source)
end
slate=slateFactory.new({folder=folder,script=script,secret=secret,engine=engineVersion,
 parse=parse,write=write,prepare=prepareSource})
local sourceArgument=false
local candidateLookup='not-tested'
local references={}
local function existingLookup(e)
 -- Candidate byte patterns are not proof of an identity. This string-only
 -- query may observe an existing identity, but must never create one to test it.
 if candidateLookup=='unavailable' then return nil end
 local value,ok=textApi.find(e)
 -- Failed query capabilities are remembered once, never worked around by
 -- creating a candidate identity or matching a rendered string to a key.
 candidateLookup=ok and 'available' or 'unavailable'
 return ok and value or nil
end
local function reference(e)
 assert(not isCandidate(e),'Candidate identity cannot use the registration fallback')
 local id=e.ns..'\0'..e.key
 if not references[id] then
  local row=ensureScratch()
  -- Newer UE adds a parameter after an out FText. This UE4SS build cannot
  -- marshal it. An empty minimal patch obtains an identity-backed FText without
  -- replacing its active display string; retain it before registering updates.
  row.Category=0;row.NativeCulture=e.culture or 'en';row.Namespace=e.ns;row.Key=e.key
  row.NativeString=e.source;row.bIsMinimalPatch=true;row.LocalizedStrings:Empty()
  references[id]=lib:PolyglotDataToText(row)
 end
 local value=references[id]:ToString()
 -- A minimal patch intentionally returns empty for an identity which has not
 -- been loaded yet. It is not evidence that the game's original text is empty.
 if value=='' then references[id]=nil;return nil end
 return value
end
local function lookup(e)
 if isCandidate(e) then return existingLookup(e) end
 if sourceArgument then return reference(e)
 else
  local value,ok=textApi.find(e)
  if not ok then sourceArgument=true;return reference(e) end
  return value
 end
end
local function native(e,text,language)
 local row=ensureScratch()
 row.Category=0;row.NativeCulture=e.culture or 'en';row.Namespace=e.ns;row.Key=e.key
 row.NativeString=e.source;row.bIsMinimalPatch=true;row.LocalizedStrings:Empty()
 for languageCode,value in pairs(e.localized or {}) do row.LocalizedStrings:Add(languageCode,value) end
 row.LocalizedStrings:Add(language,text);return lib:PolyglotDataToText(row)
end
local function original(e,language)
 local current=lookup(e);if current then return current end
 if isCandidate(e) then return nil end
 local localized=e.localized or {};return localized[language] or localized[language:match('^[^-]+')] or e.source
end
-- A native pack can contain a translated display value, or the original
-- FString. UE hashes each TCHAR as four little-endian bytes for LocRes.
local function authoredFallback(e, language)
 local native=(e.culture or ''):lower():gsub('_','-')
 if native=='' or native==language or language:sub(1,#native+1)==native..'-' then return e.source end
 if e.fusionFallbackKnown~=nil then return e.fusionFallbackKnown and e.source or nil end
 local resources={}
 for _,o in ipairs(e.origins or {}) do if o.kind=='native-locres' then resources[#resources+1]=o end end
 if #resources==0 then return e.source end
 for _,value in pairs(e.localized or {}) do
  if type(value)=='string' and value~=e.source then e.fusionFallbackKnown=false;return nil end
 end
 local crc=0xffffffff
 local function unit(c)
  for _=1,4 do
   crc=crc~(c&255);c=c>>8
   for _=1,8 do crc=(crc>>1)~((crc&1)==1 and 0xedb88320 or 0) end
  end
 end
 if not utf8.len(e.source) then return nil end
 for _,c in utf8.codes(e.source) do
  if c>0xffff then c=c-0x10000;unit(0xd800+(c>>10));unit(0xdc00+(c&1023)) else unit(c) end
 end
 local hash=string.format('%08X',(~crc)&0xffffffff)
 e.fusionFallbackKnown=false
 for _,o in ipairs(resources) do if type(o.sourceHash)=='string' and o.sourceHash:upper()==hash then e.fusionFallbackKnown=true;break end end
 return e.fusionFallbackKnown and e.source or nil
end
local function activeSource(e,language)
 if existingChinese(e) then return nil end
 local normalized=language:lower():gsub('_','-');local base=normalized:match('^[^-]+')
 local fallback,fallbackLanguage
 for locale,value in pairs(e.localized or {}) do
  local code=locale:lower():gsub('_','-')
  if code==normalized then
   if not bounded(value,24000,false) then return nil end
   if existingChinese({source=value,culture=locale,localized={[locale]=value}}) then return nil end
   return value
  elseif code==base then fallback=value;fallbackLanguage=locale end
 end
 if fallback then
  if not bounded(fallback,24000,false) then return nil end
  if existingChinese({source=fallback,culture=fallbackLanguage,localized={[fallbackLanguage]=fallback}}) then return nil end
  return fallback
 end
 return authoredFallback(e,normalized)
end
restore=function()
 if optionLabels then enqueue(function() optionLabels.restore() end) end
 fontTexts={}
 deferredCultures={}
 local started,steps=os.time(),0
 enqueue(function()
  if slate.restoreStep() then return end
  if os.time()-started>=5 then error('Slate text restoration incomplete') end
  return false
 end)
 enqueue(function()
  if not widgetText or widgetText.restoreStep() then return end
  if os.time()-started>=5 then error('Widget text restoration incomplete') end
  return false
 end)
 enqueue(function()
  steps=steps+1
  local done=fonts.restoreStep(32)
  if done and fonts.count()==0 then return end
  if steps>=256 or os.time()-started>=5 then error('Font restoration incomplete') end
  return false
 end)
 for id,change in pairs(changed) do
  enqueue(function()
    -- Active-culture lookup cannot prove ownership or readback for another
    -- culture. Keep the recovery record and never change the game's language.
   if intl:GetCurrentLanguage():ToString()~=change.culture then
     deferredCultures[change.culture]=(deferredCultures[change.culture] or 0)+1
     -- Keep the old culture's ownership until it can be read back. Its
     -- invisible entries must not freeze work in the currently active culture.
     return
   end
   local value=lookup(change.e)
   if value==nil then error('Localization restoration identity unavailable') end
   -- A later game or third-party write relinquishes our ownership. Do not
   -- restore a stale snapshot over that newer display value.
   if value==change.applied then
    native(change.e,change.original,change.culture)
    if lookup(change.e)~=change.original then error('Localization restoration not confirmed') end
   end
   clearChange(id)
  end)
 end
end
local function apply(e,text,result,requestSource)
 local function mark(key)if result then result[key]=result[key]+1 end end
 local source=activeSource(e,culture)
 if not source or requestSource and requestSource~=source then mark('protected');return end
 if not bounded(text,48000,false) then mark('unresolved');return end
 if text==source then mark('unchanged');return end
 local language=culture
 mark('queued')
 enqueue(function()
  local id=e.ns..'\0'..e.key;local ownerKey=changeKey(e,language);local prior=changed[ownerKey]
   if blockedIdentities[id] or candidateConflicts[id] or cultureProtected(id,language) then mark('protected');return end
   if not enabled or intl:GetCurrentLanguage():ToString()~=language then mark('unresolved');return end
  if isCandidate(e) then
   -- Recheck in the callback that performs the write, including on enable or
   -- cache delivery. A previous culture/visible scan is not authorization.
    if candidateConflicts[id] then mark('protected');return end
  end
  if not prior then
   local value=original(e,language)
   -- Preserve the game's existing Chinese and third-party localized display.
    if value~=source then
     if value then protectedFontTexts[value]=true;mark('protected') else mark('unresolved') end
     return
    end
   prior={e=e,original=value,culture=language};changed[ownerKey]=prior
   identityOwners[id]=identityOwners[id] or {};identityOwners[id][ownerKey]=true
  else
   local value=lookup(e)
   if value~=prior.applied and value~=prior.original then
    if value then protectedFontTexts[value]=true end
     protectCulture(id,language);clearChange(ownerKey);mark('protected');return
   end
    if value==text then mark('unchanged');return end
  end
  prior.applied=text
  native(e,text,language)
   if lookup(e)~=text then mark('failed');error('Localization apply not confirmed') end
   mark('applied');confirmBlueprint(source)
  fontTexts[text]=true
  fontUpdateNeeded=true
 end)
end
local function nativeTranslation(e,source)
 if translations[source] then return translations[source] end
 -- A display-only cache never creates a localization identity. A lookup
 -- which already resolved this particular key to the exact source is the
 -- independent native route supported by older games.
 if displayTranslations[source] and isCandidate(e) and
  (changed[changeKey(e,culture)] or existingLookup(e)==source) then return displayTranslations[source] end
end
local function applyAll()
 if not next(translations) and not next(displayTranslations) then return end
 for _,e in ipairs(entries) do
  local source=activeSource(e,culture)
  local text=source and nativeTranslation(e,source)
  if text then apply(e,text,nil,source) end
 end
end
local function retryCachedIdentities(visible)
 if not enabled then return end
 local attempted,count={},0
 -- A widget can be recreated or a game can reset a localization display after
 -- the initial apply. Retry *all* known identities, not only Blueprint hints.
 -- Display text selects work; only its catalogued identity enters apply, whose
 -- live ownership check still protects unrelated/third-party localized values.
 for _,source in ipairs(visible) do
  if translations[source] or displayTranslations[source] then
   for _,e in ipairs(bySource[source] or {}) do
    local id=e.ns..'\0'..e.key
    if not attempted[id] then
     attempted[id]=true;count=count+1;apply(e,nativeTranslation(e,source),nil,source)
     if count>=32 then break end
    end
   end
  end
  if count>=32 then break end
 end
 -- Bound visited slots as well as writes so unresolved entries cannot cause
 -- an unbounded callback. Rotation continues past unloaded candidates.
 for _=1,math.min(16,#entries) do
  local e=entries[retryCursor];retryCursor=retryCursor%#entries+1
  local id=e.ns..'\0'..e.key
  if not attempted[id] then attempted[id]=true;apply(e,nativeTranslation(e,activeSource(e,culture) or '')) end
 end
 -- Keep the lookup cursor independent. Advancing sixteen slots for a
 -- two-probe quota would permanently starve later unloaded candidates.
 if candidateLookup=='unavailable' then return end
 local probes=0
 for _=1,math.min(16,#candidates) do
  local pos=candidates.cursor or 1
  local e=candidates[pos];candidates.cursor=pos%#candidates+1
  if e.provenance=='nativeLocalizedCandidate' then
   local id=e.ns..'\0'..e.key;local source=activeSource(e,culture)
   if source and not catalog[source] and not blockedIdentities[id] and not candidateConflicts[id] and
      not cultureProtected(id,culture) then
    probes=probes+1
    if existingLookup(e)==source then enqueueText(source) end
    if probes==2 or candidateLookup=='unavailable' then break end
   end
  end
 end
end
local function admitEntry(e,resolvedSource,pendingNative)
 local source=resolvedSource or activeSource(e,culture)
 if not source or not bounded(source,24000,false) then return end
 -- Only a game localization resource whose current display was resolved can be prefetched.
 -- Executable candidates, generic FString scans and unrelated language packs have no such evidence.
 if not isCandidate(e) then
  for _,origin in ipairs(e.origins or {}) do
   if origin.kind=='native-locres' and type(origin.file)=='string' and origin.file:lower():match('%.locres$')
    and type(origin.hash)=='string' and #origin.hash==64 and not origin.hash:find('[^%x]') then
    resourceProof[source]=culture;break
   end
  end
 end
 if not e.fusionAdmitted then
  if #entries>=100000 then return end
  e.fusionAdmitted=true;entries[#entries+1]=e
  if isCandidate(e) then candidates[#candidates+1]=e end
 end
 if not pendingNative then enqueueText(source) end
 e.fusionSources=e.fusionSources or {};if e.fusionSources[source] then return end
 e.fusionSources[source]=true;textStream.add(source)
 if not bySource[source] then
  bySource[source]={}
 end
 table.insert(bySource[source],e)
end
local function registerRuntime(e,display)
 if not validIdentity(e) then integration.invalidIdentities=integration.invalidIdentities+1;return false end
 local id=e.ns..'\0'..e.key;local existing=identities[id]
 if existing then
  if existing.source~=e.source then
   if not blockedIdentities[id] then integration.conflictingIdentities=integration.conflictingIdentities+1 end
   -- The same namespace/key now names another source. Our old ownership and
   -- cached FText must not later restore/register that stale source over it.
   blockedIdentities[id]=true;releaseIdentity(id);references[id]=nil
   protectDisplay(display);return 'conflict'
  end
  if blockedIdentities[id] or candidateConflicts[id] then return 'conflict' end
  local source=activeSource(existing,culture)
  if display and display~=source then
   local owned=changed[changeKey(existing,culture)]
   if not owned or display~=owned.applied then
    protectCulture(id,culture);protectedFontTexts[display]=true;clearChange(changeKey(existing,culture))
    return 'protected'
   end
  end
  if source and display==source then admitEntry(existing) end
  if enabled and source and display==source and translations[source] then
   integration.visibleCacheRefreshes=integration.visibleCacheRefreshes+1
   apply(existing,translations[source])
  end
  if source then textStream.add(source) end
  return 'known'
 end
 if #entries>=100000 then return false end
 -- Runtime discovery retains only copied strings. No widget or FText wrapper
 -- is retained across callbacks or used as an asynchronous write-back target.
 identities[id]=e
 local value=display or original(e,culture)
 local source=activeSource(e,culture)
 if not source or value~=source then
  protectDisplay(e.source);protectDisplay(value)
  preserved[#preserved+1]={e=e,value=value};skipped=skipped+1;return 'protected'
 end
 admitEntry(e)
 if enabled and translations[source] then apply(e,translations[source]) end
 return 'eligible'
end
local function discoverRuntime(includeTables)
 if not runtime then return end
 local now=os.clock()
 if now>=nextRuntimeScanAt then nextRuntimeScanAt=now+0.2;runtime.scan() end
 -- Polling current visible text does not wait for string-table key snapshots.
 -- Background table work is a separate queued job and still discovers late
 -- loaded identities without adding a second widget enumeration to the poll.
 if includeTables then enqueue(function() runtime.tables() end) end
end
local function runtimeWarning()
 if slate and (slate.status().captures or 0)>0 then return '已接入游戏界面文字；新出现的文字继续补译。' end
 if widgetText then
  local s=widgetText.status()
  if s.applied>0 or s.bindingHits>0 then
   return '已接入游戏文字控件；尚未覆盖的文字继续检测。'
  end
 end
 if #candidates>0 and candidateLookup=='unavailable' then
  return '已读取部分文字，但当前组件不能确认其替换身份；这些文字尚未写回游戏。'
 end
 if next(changed)~=nil then return '游戏已接收译文。可在测试区截取当前游戏画面核对字形。' end
 return runtime and runtime.status().warning or ''
end
local function runtimeStatus()
 local result=runtime and runtime.status() or {}
 result.pendingRestorations,result.pendingRestoreCultures=restorationSummary()
 result.restorationPending=result.pendingRestorations>0
 result.candidateLookup=candidateLookup
 result.integration=integration
 result.engineVersion=engineVersion
 result.ftextAccess='reflected-engine-operations-no-fixed-layout'
 result.ftextIdentityGate='two-distinct-identities-and-sources'
 result.textApi=textApi and textApi.status() or {}
 result.readOnlyCapture=true
 result.widgetText=widgetText and widgetText.status() or {}
 result.optionLabels=optionLabels and optionLabels.status() or {}
 result.slate=slate and slate.status() or {}
 result.preparedControlSources=preparedCount
 result.readOnlySnapshotSeconds=0
 result.readOnlyDiscoveryRetentionSeconds=5
 result.readOnlySnapshotValidation='same-callback-path-and-parent-flags'
 result.readOnlySnapshotLimit=32
 result.performance={callbacks=timing.callbacks,requestReads=timing.requestReads,lastPumpMs=timing.lastPumpMs,
  maxPumpMs=timing.maxPumpMs,timeBasis=timing.timeBasis,firstCallbackMs=timing.firstCallbackMs,
  catalogParseMs=timing.catalogParseMs,catalogCallbacks=timing.catalogCallbacks,bridgeReadyMs=timing.bridgeReadyMs}
 return result
end
local function currentCulture()
 local nextCulture=intl:GetCurrentLanguage():ToString()
 if culture~=nextCulture then
  resumeAfterCulture=resumeAfterCulture or enabled
  restore();culture=nextCulture;epoch=epoch+1
  -- A source protected by its previous localized display can become the
  -- actual source after a language switch. Re-admit only a matching live
  -- identity; a cache value cannot authorize a different display or binding.
  resourceProof={}
  for _,entry in pairs(identities) do
   enqueue(function()
    local e=entry;local id=e.ns..'\0'..e.key;local source=activeSource(e,culture)
    if source and not blockedIdentities[id] and not cultureProtected(id,culture) and original(e,culture)==source then
     admitEntry(e);if enabled then apply(e,translations[source]) end
    end
   end)
  end
  if enabled then applyAll() end
  return true
 end
 return false
end
local function poll()
 -- Reuse the bounded, rotating scan. The old second scan always stopped at
 -- element 512, so later TextBlocks could never receive foreground priority.
 local texts,readOnly,diagnostics={},{},{}
 local writable={};local bytes=0
 for _,source in ipairs(slate and slate.sources() or {}) do
  if not existingChinese({source=source}) and bytes+#source<=65536 then
   texts[#texts+1]=source;writable[source]=true;bytes=bytes+#source
   diagnostics[#diagnostics+1]={source=source,class='SlateText',cached=translations[source]~=nil,
    embeddedEligible=true,stage='native-slate-display-source'}
  end
 end
 for _,source in ipairs(widgetText and widgetText.sources() or {}) do
  if bytes+#source<=65536 then texts[#texts+1]=source;writable[source]=true;bytes=bytes+#source end
 end
 for _,item in ipairs(runtime and runtime.observed() or {}) do
  local text=item.text
  local requestSource=widgetText and widgetText.requestSource and widgetText.requestSource(text)
  if requestSource~=false then
  text=requestSource or text
  if bytes+#text>65536 then break end
  bytes=bytes+#text
  local optionOnly=item.class=='ComboBoxString'
  if optionOnly then
   for _,observation in ipairs(item.observations or {}) do if observation.class~='ComboBoxString' then optionOnly=false;break end end
  end
  for _,observation in ipairs(item.observations or {}) do
   if observation.optionLabel and not writable[text] then texts[#texts+1]=text;writable[text]=true end
  end
  rememberDisplay(text)
  local known=not optionOnly and bySource[text] or nil
  if known and not writable[text] then texts[#texts+1]=text end
  -- Raw display capture alone never creates an FText identity or grants write
  -- ownership. The widget route above has its own live-instance validation.
  local embedded=writable[text]==true
  for _,e in ipairs(known or {}) do
   if not isCandidate(e) or changed[changeKey(e,culture)] then embedded=true;break end
  end
  local protected=not writable[text] and protectedFontTexts[text] or isDisplay(text)
  -- Equal source characters do not prove the same FText identity. A catalog
  -- translation can succeed while another widget with the same source stays
  -- original. Keep that observed residual available to the opt-in read-only
  -- window; do not manufacture an identity or invoke a widget setter.
  local residual=type(translations[text])=='string' and translations[text]~=text
  if (not embedded or residual) and not writable[text] and not protected then readOnly[#readOnly+1]=text end
  local stage=protected and 'protected-display' or writable[text] and 'live-widget-source' or not known and 'identity-unavailable'
   or candidateLookup=='unavailable' and not embedded and 'identity-query-unavailable'
   or translations[text] and 'translated-source-still-visible' or 'captured-awaiting-translation'
   for _,observation in ipairs(item.observations or {{class=item.class}}) do
    local row={source=text,class=observation.class or item.class,path=observation.path,parentClass=observation.parentClass,visibleSpeaker=observation.visibleSpeaker,
     ns=observation.ns,key=observation.key,identitySource=observation.identitySource,
     sourceKind=observation.sourceKind or 'umg-visible',culture='',cultureEvidence='unknown',
     evidenceStage=observation.evidenceStage or 'unknown',catalogued=known~=nil,
     cached=translations[text]~=nil,embeddedEligible=embedded,
     stage=observation.optionLabel and 'selected-option-label-'..observation.optionLabel or stage,
     readOnlyReason=not protected and not writable[text] and (residual and 'translated-source-still-observed' or not embedded and 'identity-unavailable') or nil}
    -- Source culture is reported only from an exact catalog identity with
    -- native locres evidence. UI culture and the old guessed en are not proof.
    for _,e in ipairs(known or {}) do
     if e.ns==row.ns and e.key==row.key and e.source==row.identitySource then
      row.provenance=e.provenance
      for _,origin in ipairs(e.origins or {}) do
       if origin.kind=='native-locres' and type(e.culture)=='string' then row.culture=e.culture;row.cultureEvidence='native-locmeta';break end
      end
     end
    end
    if #diagnostics<128 then diagnostics[#diagnostics+1]=row end
   end
  end
 end
 return texts,readOnly,diagnostics
end
local translationCatalogLoaded,previewTranslation=false,false
local function enablePreparedCatalog(includeTables)
 enabled=true
 applyAll()
 -- First attempt native restoration-aware entries, then revisit the menu
 -- that may have appeared before the bridge was ready. Even a static label
 -- gets a live validation without waiting for a setter or another IPC poll.
 enqueue(function()
  nextRuntimeScanAt=0
  discoverRuntime(includeTables)
 end)
end
local function ensureTranslationCatalog(activate)
 if translationCatalogLoaded then
  if activate then enqueue(function() enablePreparedCatalog(false) end) end
  return
 end
  local began,firstCallback=os.clock(),timing.callbacks
  local data=parse('catalog.json',32*1024*1024) or {protocol=76,entries={},skipped=0}
  timing.catalogParseMs=math.max(0,(os.clock()-began)*1000)
  assert(data.protocol==76,'Catalog version mismatch')
  skipped=data.skipped or 0
  -- Retain conflicts before scheduling any candidate writes. In particular,
  -- a duplicate row must not silently replace a different source under one ID.
  local candidateSources={}
  for _,e in ipairs(data.entries) do
   if validIdentity(e) then
    local id=e.ns..'\0'..e.key
    if candidateSources[id] and candidateSources[id]~=e.source then
     if not candidateConflicts[id] then integration.conflictingIdentities=integration.conflictingIdentities+1 end
     candidateConflicts[id]=true;blockedIdentities[id]=true
    else candidateSources[id]=e.source end
   else integration.invalidIdentities=integration.invalidIdentities+1
   end
  end
  -- A shared source can have an independently verified localization resource.
  -- Such entries keep the native cache and normal typewriter behavior.
  for _,e in ipairs(data.entries) do
   if validIdentity(e) then
    local blueprint=e.provenance=='blueprintLocalizedCandidate'
    if not blueprint then
     for _,origin in ipairs(e.origins or {}) do if origin.kind=='blueprint-candidate' then blueprint=true;break end end
    end
    if blueprint then blueprintCatalog[e.source]=true;blueprintSources[e.source]=true end
   end
  end
  for _,e in ipairs(data.entries) do
   if validIdentity(e) and not isCandidate(e) then blueprintSources[e.source]=nil end
  end
  batch.catalogFirst=#jobs+1
  for _,e in ipairs(data.entries) do
   enqueue(function()
    if #entries>=100000 then return end
    if validIdentity(e) then
     local id=e.ns..'\0'..e.key
     if candidateConflicts[id] then skipped=skipped+1;return end
     if identities[id] then integration.duplicateIdentities=integration.duplicateIdentities+1;return end
     identities[id]=e
     if existingChinese(e) then protectedFontTexts[e.source]=true;return end
     local value=original(e,culture)
     local source=activeSource(e,culture)
     if source and (value==source or (isCandidate(e) and value==nil)) then
      admitEntry(e,source,e.provenance=='nativeLocalizedCandidate' and value==nil)
     else skipped=skipped+1;preserved[#preserved+1]={e=e,value=value};protectDisplay(value) end
    end
   end)
  end
  -- Display-only strings carry no namespace/key and must never enter native
  -- registration. Prepare complete dialogue now; the live-widget path still
  -- validates instance, source and delegate at the moment of display.
  for _,source in ipairs(data.displaySources or {}) do
   if type(source)=='string' then enqueue(function()prepareSource(source);textStream.add(source)end) end
  end
 batch.catalogLast=#jobs
 batch.admissionLimit=math.max(256,math.min(1024,math.ceil((batch.catalogLast-batch.catalogFirst+1)/16)))
 translationCatalogLoaded=true
 enqueue(function()
  timing.catalogCallbacks=timing.callbacks-firstCallback+1
  if activate then enablePreparedCatalog(true) else discoverRuntime(true) end
 end)
end
-- Use the gallery author's original, enabled UMG button. References stay on
-- the game thread for this request and are never cached across menu changes.
local function openGallery()
 local function canonical(name) return name:lower():gsub('[%s_%-]','') end
 local function allButton(name)
  local n=canonical(name):gsub('^btn',''):gsub('button$',''):gsub('btn$','')
  return n=='unlockgallery' or n=='unlockgalleryscenes' or n=='unlockallgallery' or n=='galleryunlockall'
    or n=='unlockall' or n=='unlockallscenes' or n=='unlockallreplays' or n=='unlockallcg'
 end
 local function interactive(widget)
  local current=widget
  for depth=1,32 do
   if not current:IsVisible() or not current:GetIsEnabled() then return false end
   local parent=current:GetParent()
   if not parent or not parent:IsValid() then return true end
   if parent:GetClass():GetFName():ToString()=='WidgetSwitcher' then
    local active=parent:GetActiveWidget()
    if not active or not active:IsValid() or active:GetAddress()~=current:GetAddress() then return false end
   end
   current=parent
  end
  return false
 end
 local function binding(button)
  if not button:IsValid() then return end
  local name=button:GetFName():ToString()
  if not allButton(name) or not interactive(button) then return end
  local owner=button
  for i=1,8 do
   owner=owner:GetOuter()
   if not owner or not owner:IsValid() then return end
   local class=owner:GetClass();local cname=canonical(class:GetFName():ToString())
   if cname:find('gallery',1,true) or cname:find('recollection',1,true) or cname:find('replay',1,true) then
    if not owner:IsInViewport() or not interactive(owner) then return end
    -- Prefer the delegate actually bound by the Blueprint compiler. A renamed
    -- control can leave an unused handler with a similar name in the class.
    local declared,conflict=nil,false
    pcall(function()
     class.DynamicBindingObjects:ForEach(function(_,item)
      local binding=item:get()
      if binding:IsValid() and binding:GetClass():GetFName():ToString()=='ComponentDelegateBinding' then
       binding.ComponentDelegateBindings:ForEach(function(_,element)
        local row=element:get()
        if row.ComponentPropertyName:ToString()==name and row.DelegatePropertyName:ToString()=='OnClicked' then
         local fn=row.FunctionNameToBind:ToString()
         if declared and declared~=fn then conflict=true end
         declared=fn
        end
       end)
      end
     end)
    end)
    if conflict then return end
    local found,count=nil,0
    class:ForEachFunction(function(fn)
     local n=fn:GetFName():ToString()
     if not n:match('^BndEvt__') or not n:match('_OnButtonClickedEvent__DelegateSignature$') then return end
     if declared and n~=declared then return end
     if not declared and not n:find('_'..name..'_K2Node_ComponentBoundEvent_',1,true) then return end
     local params=0;fn:ForEachProperty(function()params=params+1 end)
     if params==0 then found=n;count=count+1 end
    end)
    if count==1 then return owner,found end
    return
   end
  end
 end
 local which,handler
 for _,b in ipairs(FindAllOf('Button') or {}) do
  local ok,owner,fn=pcall(binding,b)
  if ok and owner then
   if which then return {gallery='ambiguous'} end
   which,handler=owner,fn
  end
 end
 if not which then return {gallery='unavailable'} end
 which[handler](which)
 return {gallery='invoked'}
end
-- Unreal's global dilation is a property of the current world. Only undo a value
-- still owned by this session. A cutscene or a new level may replace it.
local clockSpeed = {enabled=false, rate=1, owner=nil, baseline=nil, written=nil, last=0}
local function worldClock()
 local api=StaticFindObject('/Script/Engine.Default__GameplayStatics')
 local ctx=FindFirstOf('PlayerController')
 if not ctx or not ctx:IsValid() then ctx=FindFirstOf('GameViewportClient') end
 if not api or not api:IsValid() or not ctx or not ctx:IsValid() then return end
 local world=ctx:GetWorld()
 if not world or not world:IsValid() then return end
 local value=api:GetGlobalTimeDilation(world)
 if type(value)~='number' or value<=0 or value~=value then return end
 return api,world,value,objectPath(world)
end
local function sameRate(a,b) return type(a)=='number' and type(b)=='number' and math.abs(a-b)<=0.0001*math.max(1,math.abs(b)) end
local function releaseClock()
 local old=clockSpeed.owner
 if old then
  local world=StaticFindObject(old)
  if world and world:IsValid() and objectPath(world)==old then
   local api=StaticFindObject('/Script/Engine.Default__GameplayStatics')
   if sameRate(api:GetGlobalTimeDilation(world),clockSpeed.written) then
    api:SetGlobalTimeDilation(world,clockSpeed.baseline)
    assert(sameRate(api:GetGlobalTimeDilation(world),clockSpeed.baseline),'World clock restoration not acknowledged')
   end
  end
 end
 clockSpeed.owner=nil;clockSpeed.baseline=nil;clockSpeed.written=nil;clockSpeed.rate=1
end
-- Some games expose a custom limit. Never assume the engine default.
local function clockLimit(world,id,baseline)
 local ok,maxScale=pcall(function() return world.PersistentLevel.WorldSettings.MaxGlobalTimeDilation end)
 if not ok or type(maxScale)~='number' or maxScale<baseline or maxScale~=maxScale or maxScale==math.huge then
  maxScale=clockSpeed.limitWorld==id and clockSpeed.limitScale or nil
 end
 if maxScale and maxScale>=baseline then return maxScale/baseline end
end
local function clockCommand(r)
 local speed=clockSpeed
 if r.op=='speedDisable' or (r.op=='gameSpeed' and r.rate==1) then
  releaseClock()
  if r.op=='speedDisable' then speed.enabled=false end
  local ok,_,world,current,id=pcall(worldClock)
  return {enabled=speed.enabled,speed=1,speedApplied=false,speedState='idle',speedLimit=ok and id and clockLimit(world,id,current) or nil}
 end
 local ok,api,world,current,id=pcall(worldClock)
 if r.op=='speedEnable' then
  if not ok or not id then return {enabled=false,supported=false,fallbackSafe=not speed.owner} end
  speed.last=os.time();speed.enabled=true
  return {enabled=true,supported=true,speed=speed.rate,speedLimit=clockLimit(world,id,speed.owner==id and speed.baseline or current)}
 end
 if not speed.enabled then error('World speed control is not enabled') end
 speed.last=os.time()
 if not ok or not id then return {speed=speed.rate,speedState='unavailable',speedApplied=false} end
 if r.rate~=nil and (type(r.rate)~='number' or r.rate~=r.rate or r.rate<0.25 or r.rate>100) then error('Invalid game speed') end
 local request=r.rate or speed.rate
 if speed.owner and speed.owner~=id then releaseClock() end
 if speed.owner and not sameRate(current,speed.written) then
  if r.rate==nil then return {speed=request,speedState='game-controlled',speedApplied=false,engineScale=current} end
  releaseClock()
 end
 if request==1 then return {speed=1,speedState='idle',speedApplied=false,engineScale=current,speedLimit=clockLimit(world,id,current)} end
 if r.rate~=nil or not speed.owner then
  local baseline=speed.baseline or current
  local wanted=baseline*request
  -- Keep the previous ownership if the setter throws before changing the world.
  local priorOwner,priorScale,priorWritten,priorRate=speed.owner,speed.baseline,speed.written,speed.rate
  speed.owner=id;speed.baseline=baseline;speed.written=wanted;speed.rate=request
  local okSet=pcall(function() api:SetGlobalTimeDilation(world,wanted) end)
  local measured=api:GetGlobalTimeDilation(world)
  if not okSet then
   if sameRate(measured,current) then
    speed.owner=priorOwner;speed.baseline=priorScale;speed.written=priorWritten;speed.rate=priorRate
   elseif sameRate(measured,wanted) then releaseClock() end
   error('World clock write not acknowledged')
  end
  speed.written=measured
  if not sameRate(measured,wanted) then
   -- Retain the measured upper clamp, including a repeated request at
   -- the ceiling. A rejected, reversed or invalid write is not a cap.
   if type(measured)=='number' and measured>baseline and measured<wanted and request>1 then
    speed.limitWorld=id;speed.limitScale=measured;speed.rate=measured/baseline
   else
    releaseClock()
    return {speed=1,speedState='unavailable',speedApplied=false,reason='游戏限制了所选倍率，已恢复原倍率。',engineScale=baseline}
   end
  elseif speed.limitWorld==id and measured>(speed.limitScale or 0) then
   speed.limitWorld=nil;speed.limitScale=nil
  end
  speed.requested=request
  current=measured
 end
 local checked,paused=pcall(function() return api:IsGamePaused(world) end)
 return {speed=speed.rate,requestedSpeed=speed.requested,speedLimit=clockLimit(world,id,speed.baseline),speedState=checked and paused and 'paused' or 'active',speedApplied=not(checked and paused),engineScale=current,baselineScale=speed.baseline}
end


local function command(r)
 if r.op=='speedEnable' or r.op=='gameSpeed' or r.op=='speedDisable' then return clockCommand(r) end
 if r.op=='galleryOpenAll' then local ok,status=pcall(openGallery);return ok and status or {gallery='unavailable'} end
 if r.op=='translationDisable' then resumeAfterCulture=false;previewTranslation=false end
 -- A deferred host starts dormant. Until its authenticated request confirms
 -- atomic catalog publication, only freshly revalidated visible UMG strings
 -- may leave the game. No FText, Slate, widget or startup writes are enabled.
 if r.catalogPhase=='reading' or r.catalogPhase=='unavailable' then
  if r.op=='translationPrepare' then
   enabled=false;previewTranslation=false;epoch=epoch+1
   if not r.retainStartup then translations={};displayTranslations={};displayOrigins={};firstCached={} end
   return {epoch=epoch,characterRuntimeContract=widgetText and widgetText.prepareCharacters(r)}
  elseif r.op=='translationEnable' then previewTranslation=true;enabled=false;return {epoch=epoch}
  elseif r.op=='translationApply' then return {epoch=epoch,stored=0,applied=0}
  elseif r.op=='translationCatalog' then return {epoch=epoch,texts={},total=0,next=0,done=false}
  elseif r.op=='translationPoll' then
   local seen={}
   if previewTranslation and runtime then
    runtime.scan(true)
    for _,item in ipairs(runtime.observed(false,true)) do seen[#seen+1]=item.text end
   end
   return {epoch=epoch,texts={},readOnlyTexts=seen,activeTextLanguage=intl:GetCurrentLanguage():ToString(),
    runtimeWarning=r.catalogPhase=='unavailable' and '虚幻资源目录暂时无法读取，已进入只读翻译。' or nil}
  end
 elseif r.catalogPhase=='ready' and previewTranslation and not translationCatalogLoaded and r.op=='translationApply' then
  return {epoch=epoch,stored=0,applied=0}
 elseif r.catalogPhase=='ready' and ((previewTranslation and r.op=='translationPoll') or (not translationCatalogLoaded and r.op=='translationEnable')) then
  -- Publication precedes every static conflict and provenance check.
  previewTranslation=false;currentCulture();ensureTranslationCatalog(true)
  return {epoch=epoch,texts={},readOnlyTexts={}}
 end
 -- Even an immediate disable after switching language must discover the new
 -- culture. Stop writes first, then retain its admission/restoration work.
 local stopping=r.op=='translationDisable' or r.op=='translationPrepare' and not r.retainStartup
 if stopping then enabled=false end
 local cultureChanged=currentCulture()
 if r.op=='translationPrepare' then
  fieldFormats.configure(nil,nil);previewTranslation=false;ensureTranslationCatalog()
  epoch=epoch+1;if not r.retainStartup then if not cultureChanged then restore() end;translations={};displayTranslations={};displayOrigins={};firstCached={};slate.clear() end
  return {epoch=epoch,fieldFormats=true,characterRuntimeContract=widgetText and widgetText.prepareCharacters(r)}
 elseif r.op=='translationDisable' then if widgetText then widgetText.prepareCharacters({}) end;fieldFormats.configure(nil,nil);epoch=epoch+1;if not cultureChanged then restore() end;return {epoch=epoch}
 elseif r.op=='translationEnable' then
  if type(r.fieldFormats)=='table' and (not r.epoch or epoch==r.epoch) then fieldFormats.configure(r.fieldFormats,r.fieldWords) end
  previewTranslation=false;ensureTranslationCatalog(true);return {epoch=epoch}
 elseif r.op=='translationApply' then
  if r.epoch~=epoch then return {epoch=epoch,stale=true,stored=0,applied=0} end
  if not enabled and not r.prime then return {epoch=epoch,stored=0,applied=0,disabled=true} end
  local refresh={}
  local result={epoch=epoch,stored=0,applied=0,queued=0,unchanged=0,protected=0,unresolved=0,failed=0}
  for _,p in ipairs(r.entries or {}) do
   if type(p.source)=='string' and bounded(p.text,48000,false) and (bySource[p.source] or preparedSources[p.source] or seenDisplay[p.source] or widgetText and widgetText.accepts(p.source)) then
    local displayOnly=p.displayOnly==true or (seenDisplay[p.source] and not (bySource[p.source] or preparedSources[p.source] or widgetText and widgetText.accepts(p.source))) or (blueprintSources[p.source] and not translations[p.source])
    if displayOnly then
     if not displayTranslations[p.source] and not translations[p.source] then cacheRevision=cacheRevision+1;firstCached[p.source]=cacheRevision end
     displayTranslations[p.source]=p.text
    else
     if not translations[p.source] then cacheRevision=cacheRevision+1;firstCached[p.source]=cacheRevision end
     translations[p.source]=p.text;slate.update(p.source,p.text)
    end
    indexDisplay(p.source,p.text);fontTexts[p.text]=true;fontUpdateNeeded=true
    result.stored=result.stored+1;refresh[#refresh+1]=p.source
    if enabled then for _,e in ipairs(bySource[p.source] or {}) do apply(e,nativeTranslation(e,p.source),result,p.source) end end
   end
  end
  if enabled and widgetText then enqueue(function() widgetText.update(refresh) end) end
   -- Jobs mutate this same result before the batch serializes its response.
   return result
 elseif r.op=='translationPoll' then
  if type(r.fieldFormats)=='table' and (not r.epoch or epoch==r.epoch) then fieldFormats.configure(r.fieldFormats,r.fieldWords) end
  discoverRuntime();local texts,readOnly,diagnostics=poll();retryCachedIdentities(texts)
  local ws=widgetText and widgetText.status() or {}
  local confirmed=(ws.applied or 0)+(optionLabels and optionLabels.status().applied or 0)
  local result={epoch=epoch,activeTextLanguage=culture,texts=texts,blueprintDisplayed=blueprintReadback(),readOnlyTexts=readOnly,textDiagnostics=diagnostics,textDiagnosticContract='fusion-ue-observations-1',
   writebacksConfirmed=confirmed>0 and confirmed or nil,
   nativePreprocessorHits=(ws.bindingHits or 0)+(slate.status().displayHits or 0),
   readOnlyCapability=#readOnly>0 and '已读取当前文字；未确认替换身份的内容可在独立译文窗显示。'
    or #diagnostics>0 and '已读取当前文字；本次没有需要独立显示的内容。'
    or '本次尚未读取到可确认的当前文字。',
   runtime=runtimeStatus(),runtimeWarning=runtimeWarning()}
  return widgetText and widgetText.pollCharacters(r,result) or result
 elseif r.op=='translationInspect' then
  local result={epoch=epoch,enabled=enabled,resolved=0,translated=0,originals=0,total=#entries,preserved=0,preserveTotal=#preserved,fontOverrides=fonts.count(),fontDiagnostics=fonts.diagnostics(),runtime=runtimeStatus(),runtimeWarning=runtimeWarning()}
  for _,e in ipairs(entries) do
   enqueue(function()
    local value=lookup(e);if value then result.resolved=result.resolved+1 end
    local source=activeSource(e,culture);local target=translations[source or '']
    if value~=nil and target~=nil and value==target then result.translated=result.translated+1 end
    if source and value==source then result.originals=result.originals+1 end
   end)
  end
  for _,p in ipairs(preserved) do enqueue(function() if original(p.e,culture)==p.value then result.preserved=result.preserved+1 end end) end
  return result
 elseif r.op=='translationCatalog' then
  local start=math.max(0,math.min(#catalog,tonumber(r.cursor) or 0));local nextCursor=math.min(#catalog,start+128);local page={}
  local resources={}
  for i=start+1,nextCursor do
   local source=catalog[i];page[#page+1]=source
   if resourceProof[source]==culture then resources[#resources+1]=source end
  end
  return {epoch=epoch,texts=page,cacheableResourceTexts=resources,resourceCulture=culture,total=#catalog,skipped=skipped,next=nextCursor,done=true,runtime=runtimeStatus(),runtimeWarning=runtimeWarning()}
 end
 error('Unknown operation')
end
local function encodeResponse(id,ok,result,recoverable)
 -- rxi/json encodes empty Lua tables as arrays, which is what queue text lists need.
 local pending,cultures=restorationSummary()
 write('response-'..id..'.json',{id=id,secret=secret,ok=ok,result=ok and result or {},error=not ok and tostring(result):sub(1,1024) or nil,
  errorCode=not ok and recoverable and deferredRestoreCode or nil,recoverable=not ok and recoverable or nil,
  pendingRestorations=pending,pendingRestoreCultures=cultures})
end
local fontPending
local function fontReply(r,result,ok)
 if ok then encodeResponse(r.id,true,result);return end
 write('response-'..r.id..'.json',{id=r.id,secret=secret,ok=false,result=result,
  error='Unreal custom font request was not accepted; current fonts and translation remain unchanged.',
  errorCode='font-native-construction-unavailable'})
end
local function fontRequest(r)
 -- Font discovery/rejection is independent of localization transactions. In
 -- particular it must never enter rollback(), which disables translation and
 -- restores accepted text. A file path alone is not a constructed UFontFace.
 local ok,result=pcall(slate.fontState)
 if not ok or type(result)~='table' then result={accepted=false,customFontActive=false,customFontSupported=false,
  independent=true,independentOfTranslation=true,restartRequired=false,reason='native-font-construction-unavailable'} end
 if r.op=='fontState' then encodeResponse(r.id,true,result);return end
 if result.customFontSupported==true and not fontPending then
  local submitted,id=pcall(slate.requestFont,r)
  if submitted and type(id)=='number' then fontPending={request=r,nativeId=id,started=os.time()};return end
 end
 if r.mode=='default' and result.customFontSupported~=true and result.customFontActive~=true then
  result.accepted=true;result.mode='default';result.reason='existing-default-adaptation-preserved'
  encodeResponse(r.id,true,result);return
 end
 fontReply(r,result,false)
end
local function pollFont()
 if not fontPending then return end
 local ok,result=pcall(slate.fontState)
 if ok and type(result)=='table' and result.id==fontPending.nativeId then
  local current=fontPending;fontPending=nil
  local readOk,old=pcall(parse,'slate-font-command.json',8192)
  if readOk and type(old)=='table' and old.secret==secret and old.id==current.nativeId then
   os.remove(folder..'/slate-font-command.json')
  end
  -- Native expiry is an explicit receipt that no font change took place.
  -- Reissue the same intent after the game thread next runs.
  if result.reason=='font-request-expired' then fontRequest(current.request)
  else fontReply(current.request,result,result.accepted==true) end
 end
end
schedule(function()
  lib=StaticFindObject('/Script/Engine.Default__KismetTextLibrary')
  intl=StaticFindObject('/Script/Engine.Default__KismetInternationalizationLibrary')
  assert(lib:IsValid() and intl:IsValid(),'Localization library unavailable')
  textApi=textApiFactory.new(lib)
  ensureScratch()
  culture=intl:GetCurrentLanguage():ToString()
  local test={ns='Fusion76SelfTest',key=secret,source='Fusion neutral original',culture='en'}
  native(test,'Fusion neutral translated',culture);assert(lookup(test)=='Fusion neutral translated','Native replacement check failed')
  native(test,test.source,culture);assert(lookup(test)==test.source,'Native restoration check failed')
  local tablelib=StaticFindObject('/Script/Engine.Default__KismetStringTableLibrary')
  if not tablelib or not tablelib:IsValid() then tablelib=nil end
  widgetText=widgetTextFactory.new({
   richVisible=function(b)return runtime and runtime.displayedWidget(b) end,
   active=function()return enabled and not stopped end,
   displayable=function(source,b)
    return not blueprintSources[source] or runtime and runtime.displayedWidget(b)
   end,
   cacheRevision=function()return cacheRevision end,
   displayOrigin=function(value)
    local origin=displayOrigins[value]
    local sample=type(origin)=='table' and origin.sample or origin
    if sample and (displayTranslations[sample] or translations[sample])==value then
     return type(origin)=='string' and origin or nil,true
    end
   end,
   exact=function(value)return displayTranslations[value] or translations[value] end,
   lookup=function(source,streaming,opening,choice)
    if not streaming and utf8.len(source)~=1 and (displayTranslations[source] or blueprintSources[source]) then
     return displayTranslations[source] or translations[source]
    end
    if not streaming and not translations[source] and not displayTranslations[source] then
     local formatted=fieldFormats.render(source,function(word)return displayTranslations[word] or translations[word] end)
     if formatted then return formatted end
    end
    return textStream.lookup(source,streaming,function(key)
     if key~=source and blueprintSources[key] then return nil end
     if choice and choice.source==key then return choice.text end
     if key~=source and opening and (firstCached[key] or 0)>opening then return nil end
     local value=displayTranslations[key] or translations[key]
     if value and choice and key~=source then choice.source=key;choice.text=value end
     return value
    end)
   end,
   -- A different localization display protects that FText identity, not every
   -- widget containing the same characters. In an English-localized Japanese
   -- game, the live source "Door" remains translatable. Its own current text
   -- and delegate are independently checked and restored by widget_text.
   protected=function(source)
    -- A host-validated translation of an exact blueprint source can also
    -- translate Chinese into another target language.
    if blueprintCatalog[source] and (displayTranslations[source] or translations[source]) then return false end
    return isDisplay(source)
   end,
   actionCandidate=function(value)return blueprintCatalog[value] end,
   continuation=function(value)
    return textStream.hasContinuation(value,function(k)return displayTranslations[k] or translations[k] end)
   end,
   applied=function(text,b,source)
    confirmBlueprint(source)
    fontTexts[text]=true;fontUpdateNeeded=true;fonts.hint(objectPath(b),b:GetAddress(),'TextBlock')
    fonts.prepareWidget(b,fontTexts,protectedFontTexts,text)
   end})
  widgetText.startBindings()
  optionLabels=optionFactory.new({
   active=function()return enabled and not stopped end,
   lookup=function(source,b)
    if blueprintSources[source] and (not runtime or not runtime.displayedWidget(b)) then return end
    return translations[source] or displayTranslations[source]
   end,
   applied=function(text,label,source)
    if blueprintCatalog[source] and label:GetText():ToString()==text then confirmBlueprint(source) end
    fontTexts[text]=true;fontUpdateNeeded=true;fonts.prepareWidget(label,fontTexts,protectedFontTexts,text)
   end})
  runtime=runtimeFactory.new({textlib=lib,textapi=textApi,tablelib=tablelib,accept=registerRuntime,prepare=prepareSource,optionLabel=optionLabels.visit,visibleSpeaker=widgetText.visibleSpeaker,onWidget=function(path,address,class)
   fonts.hint(path,address,class)
   if enabled then local b=StaticFindObject(path);if b and b:IsValid() and b:GetAddress()==address then widgetText.visit(b,true) end end
  end})
  fonts.useRuntimeHints()
  if type(fonts.startEvents)=='function' then fonts.startEvents(function() return ready and enabled and not stopped, fontTexts, protectedFontTexts end,
   function(b,onSet) if enabled then widgetText.visit(b,true,onSet) end end) end
  -- Different identities with equal display text prove more than ToString.
  -- Source differs from display to detect the loader's lossy FText marshalling.
  local probeA={ns='Fusion78RuntimeProbe',key=secret..'-a',source='Fusion runtime source A',culture='en'}
  local probeB={ns='Fusion78RuntimeProbe',key=secret..'-b',source='Fusion runtime source B',culture='en'}
  local a=native(probeA,'Fusion runtime shared display',culture)
  local b=native(probeB,'Fusion runtime shared display',culture)
  runtime.probe({{text=a,ns=probeA.ns,key=probeA.key,source=probeA.source},{text=b,ns=probeB.ns,key=probeB.key,source=probeB.source}})
  native(probeA,probeA.source,culture);native(probeB,probeB.source,culture)
  if translationStart=='1' then ensureTranslationCatalog(true) end
  local past=parse('seen-display-v1.json',4*1024*1024)
  if type(past)=='table' then for _,source in ipairs(past) do rememberDisplay(source) end end
  local startup=parse('startup.json',32*1024*1024)
  if type(startup)=='table' and startup.secret==secret and type(startup.entries)=='table' then
   for source,text in pairs(startup.entries) do
    -- The host also validates formatting. This boundary still refuses malformed
    -- cache values; a cached source never creates an identity by itself.
    if bounded(source,24000,false) and bounded(text,48000,false) then indexDisplay(source,text);translations[source]=text;textStream.add(source,"cache");fontTexts[text]=true;fontUpdateNeeded=true end
   end
  end
  if type(startup)=='table' and startup.secret==secret and type(startup.displayEntries)=='table' then
   for source,text in pairs(startup.displayEntries) do
    if bounded(source,24000,false) and bounded(text,48000,false) then indexDisplay(source,text);displayTranslations[source]=text;fontTexts[text]=true;fontUpdateNeeded=true end
   end
  end
end,function(ok,err)
 if not ok then write('hello.json',{protocol=76,secret=secret,error=tostring(err):sub(1,1024)});stopped=true end
 if ok then timing.bridgeReadyMs=math.max(0,(os.clock()-bridgeStarted)*1000);ready=true;lastRequest=os.time();write('hello.json',{protocol=76,engineSpeed=true,secret=secret,total=#catalog,skipped=skipped,runtime=runtimeStatus(),runtimeWarning=runtimeWarning(),fontDiagnostics=fonts.diagnostics()});statusLog('ready','none') end
end)
local pumpHandle,shutdown,nextScanAt,nextRequestAt=nil,false,0,0
local function completeRequest(r,good,result,cancelled,deferred)
 if not good and not cancelled then enabled=false;stopped=not deferred end
 encodeResponse(r.id,good,result,deferred)
end
local function interruptForRestore(reason,r)
 previewTranslation=false
 local previous=batch
 batch=nil;busy=false;jobs={};enabled=false;resumeAfterCulture=false;epoch=epoch+1
 shutdown=not r
 if shutdown and clockSpeed.enabled then
  local ok=pcall(releaseClock)
  if ok then clockSpeed.enabled=false end
 end
 statusLog('restoring',reason)
 schedule(function() restore();return {epoch=epoch} end,function(ok,result,cancelled,deferred)
  -- Complete the interrupted request only after the recovery attempt. A
  -- cancelled request never reports its partially applied batch as success.
  local priorOk,priorError=true,nil
  if previous then priorOk,priorError=pcall(previous.finished,false,'Localization batch cancelled',true) end
   if r then completeRequest(r,ok and priorOk,priorOk and result or priorError,nil,deferred and priorOk)
  else
   stopped=true
    local pending,cultures=restorationSummary(true)
    write('stopped.json',{secret=secret,restored=ok and clockSpeed.owner==nil and fonts.count()==0 and next(changed)==nil and (not widgetText or widgetText.count()==0),
     pendingRestorations=pending,pendingRestoreCultures=cultures,
    error=not ok and tostring(result):sub(1,1024) or not priorOk and 'Interrupted response failed' or nil})
  end
  statusLog(ok and priorOk and 'restored' or 'failed',reason)
 end,true)
end
local lastPumpTime
local function pump()
 if stopped then return end
 local pumpTime=os.time()
 if lastPumpTime and pumpTime-lastPumpTime>1 then
  lastRequest=lastRequest+(pumpTime-lastPumpTime-1)
 end
 lastPumpTime=pumpTime
 -- Control requests are checked even during a large catalog/apply/inspect
 -- batch. The desktop stop marker has priority over ordinary IPC work.
 if clockSpeed.enabled and os.time()-clockSpeed.last>30 then
  if pcall(releaseClock) then clockSpeed.enabled=false end
 end
 if not shutdown then
  local stopOk,stopValue=pcall(read,'stop',128)
  local requestOk,r=false,nil
  -- UE callbacks run at most once per engine frame, not every requested 10ms.
  -- Count elapsed clock time: four callbacks would become 133ms at 30 FPS.
  local now=os.clock()
  if now>=nextRequestAt then
   nextRequestAt=now+0.04;timing.requestReads=timing.requestReads+1
   requestOk,r=pcall(parse,'request.json',262144)
  end
  local fresh=requestOk and type(r)=='table' and r.secret==secret and type(r.id)=='number' and r.id>lastId
  if stopOk and stopValue==secret then interruptForRestore('stop')
  elseif ready and (enabled or busy) and os.time()-lastRequest>30 then interruptForRestore('timeout')
  elseif fresh and ready and r.op=='translationDisable' and busy then
   lastId=r.id;lastRequest=os.time();interruptForRestore('disable',r)
  elseif fresh and ready and (r.op=='fontState' or r.op=='fontPreferences') then
   lastId=r.id;lastRequest=os.time();fontRequest(r)
  elseif fresh and ready and not busy then
   lastId=r.id;lastRequest=os.time()
    schedule(function() return command(r) end,function(ok,result,cancelled,deferred) completeRequest(r,ok,result,cancelled,deferred) end,
    r.op=='translationDisable' or r.op=='translationPrepare')
  end
 end
 if ready and type(fonts.flushEvents)=='function' then fonts.flushEvents() end
 advanceBatch(os.clock()+0.003)
 if ready then slate.tick(enabled and not stopped and not shutdown) end
 if ready then pcall(pollFont) end
 -- Maintenance gets a turn even if every engine frame carries a new poll.
 -- Start it after a completed response, so that response does not wait for a
 -- string-table key snapshot. Native calls themselves cannot be preempted.
  if not busy and ready and not stopped and not shutdown and os.clock()>=nextScanAt then
  nextScanAt=os.clock()+0.2
   if culture~=intl:GetCurrentLanguage():ToString() then
    schedule(function() currentCulture() end,
     function(ok,err,cancelled,deferred) if not ok and not cancelled and not deferred then error(err) end end)
   elseif next(deferredCultures) and deferredCultures[intl:GetCurrentLanguage():ToString()] then
    schedule(function()
      culture=intl:GetCurrentLanguage():ToString();restore()
      enqueue(function()
       if enabled then
        resumeAfterCulture=false;epoch=epoch+1;applyAll()
       end
      end)
     end,
     function(ok,err,cancelled,deferred) if not ok and not cancelled and not deferred then error(err) end end,true)
   elseif enabled then
    schedule(function()
      discoverRuntime()
      if widgetText then widgetText.update() end
      if optionLabels then optionLabels.sweep() end
      -- Known locres/table identities remain useful while the host is busy
      -- translating another batch. Do not require another IPC poll to reuse
      -- an already delivered translation after a game resets its display.
      local visible={}
      for _,item in ipairs(runtime and runtime.observed(true) or {}) do visible[#visible+1]=item.text end
      integration.maintenanceCachePasses=integration.maintenanceCachePasses+1
      retryCachedIdentities(visible)
      -- A native string-table snapshot is not preemptible. Let immediate
      -- cached display repairs run before starting lower-priority discovery.
      enqueue(function() runtime.tables() end)
     end,
     function(ok,err,cancelled,deferred) if not ok and not cancelled and not deferred then error(err) end end)
   end
 end
 if ready and not stopped then statusLog('running','none') end
end
local function pumpCallback()
 local started=os.clock();timing.callbacks=timing.callbacks+1
 if timing.callbacks==1 then timing.firstCallbackMs=math.max(0,(started-bridgeStarted)*1000) end
 local ok,err=pcall(pump)
 if not ok then
  statusLog('failed','pump')
  if shutdown then
   -- Recovery itself failed outside its guarded jobs. Keep the failure
   -- visible; do not retry forever or claim restoration was successful.
   enabled=false;stopped=true;batch=nil;busy=false;jobs={}
   pcall(write,'stopped.json',{secret=secret,restored=false,error='Localization recovery failed'})
  else
   local recovered,recoveryError=pcall(interruptForRestore,'pump-error')
   if not recovered then
    enabled=false;stopped=true;batch=nil;busy=false;jobs={}
    pcall(write,'stopped.json',{secret=secret,restored=false,error='Localization recovery unavailable'})
   end
  end
 end
 if stopped and pumpHandle then
  if widgetText then widgetText.closeBindings() end
  if type(fonts.closeEvents)=='function' then fonts.closeEvents() end
  local handle=pumpHandle;pumpHandle=nil
  local cancelled,value=pcall(CancelDelayedAction,handle)
  if not cancelled or value~=true then statusLog('failed','pump-cancel') end
 end
 timing.lastPumpMs=math.max(0,(os.clock()-started)*1000)
 timing.maxPumpMs=math.max(timing.maxPumpMs,timing.lastPumpMs)
end
-- These APIs exist in the shipped 44afb36d loader. No fallback to async
-- callbacks: an incompatible runtime must fail before any engine mutation.
if type(LoopInGameThreadWithDelay)~='function' or type(CancelDelayedAction)~='function'
 or type(fonts.restoreStep)~='function' or type(fonts.diagnostics)~='function'
 or type(fonts.hint)~='function' or type(fonts.useRuntimeHints)~='function' then
 stopped=true;batch=nil;busy=false;jobs={}
 write('hello.json',{protocol=76,secret=secret,error='Safe game-thread pump unavailable'})
 statusLog('failed','pump-unavailable')
else
 local ok,handle=pcall(LoopInGameThreadWithDelay,10,pumpCallback)
 if ok and type(handle)=='number' then pumpHandle=handle
 else
  stopped=true;batch=nil;busy=false;jobs={}
  write('hello.json',{protocol=76,secret=secret,error='Safe game-thread pump registration failed'})
  statusLog('failed','pump-registration')
 end
end
