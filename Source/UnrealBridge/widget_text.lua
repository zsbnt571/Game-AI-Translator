-- Exact-text fallback for live UMG TextBlocks. Unbound controls use SetText;
-- native TextBinding getters use only their return value, preserving binding.
-- Localization identity lookup is still preferred. Revalidate the instance,
-- address, delegate and current source in the same callback as each write.
-- No UObject, FText or delegate wrapper survives a callback.
local M={}
function M.new(options)
 local self={};local records,bySource={},{};local first,last,cursor,sourceCursor;local recordCount=0;local writing=false
 local waitingFirst,waitingLast;local waitingCount=0
 local resumed,resumeOrder={},{};local resumeHead,resumeTail=1,0
 local bindings,bindingOrder={},{};local bindingCursor,bindingSlot=1,1;local bindingActive=false;local bindingHook
 local resolve=options.resolve or StaticFindObject
 local makeText=options.makeText or FText
 local clock=options.clock or os.clock
 local stats={applied=0,restored=0,released=0,errors=0,boundSkipped=0,unknownSkipped=0,limitSkipped=0,bindingHits=0,bindingErrors=0,bindingRotated=0,observationsRotated=0}
 local function instance(b)
  if not b or not b:IsValid() then return end
  local rich=false
  if not b:IsA('/Script/UMG.TextBlock') then
   if not b:IsA('/Script/UMG.RichTextBlock') or b:GetClass():GetFullName()~='Class /Script/UMG.RichTextBlock' then return end
   rich=true
  end
  local path=b:GetFullName():match('%s(.+)$')
  if not path or path:find('Default__',1,true) then return end
  local transient=path:match('^/Engine/Transient%.')
  local worldInstance=path:find(':PersistentLevel.',1,true) and path:find('WidgetTree',1,true)
  if not transient and not worldInstance then return end
  local address=b:GetAddress();if type(address)~='number' or address<=0 then return end
  return path,address,rich
 end
 local function boundWidget(binding)
  if not binding or not binding:IsValid() or not binding:IsA('/Script/UMG.TextBinding') then return end
  local b=binding:GetOuter();local key,address,rich=instance(b);if not key or rich then return end
  local d=b.TextDelegate
  if type(d)~='table' or not d.FunctionName or d.FunctionName:ToString()~='GetTextValue'
   or not d.Object or not d.Object:IsValid() or d.Object:GetAddress()~=binding:GetAddress() then return end
  return b,key,address
 end
 local function boundLive(key,r)
  local binding=resolve(key);local b,path,address=boundWidget(binding)
  if b and path==r.widget and address==r.address and binding:GetAddress()==r.bindingAddress then return b end
 end
 -- Only join complete cached labels separated by visible UI delimiters.
 -- Never infer a word boundary in ordinary prose, or translate a key cap.
 local function prompt(source,streaming)
  if streaming or #source>512 or (source:sub(1,1)~='[' and not source:find(':',1,true)) or source:find('[<>{}\\%c]') then return end
  local prefix,body=source:match('^(%[ *[%w_][%w_+%- ]*%] *)(.+)$')
  if not prefix or #prefix>20 then prefix='';body=source end
  local function label(raw)
   if #raw>256 or raw:find('[%[%]]') then return end
   local before,s,after=raw:match('^( *)(.-)( *)$')
   if not s or s=='' or options.protected(s) then return end
   local value,canonical,defer,ambiguous=options.lookup(s,false)
   if type(value)~='string' or defer or ambiguous or canonical and canonical~=s or
      value:find('[<>{}\\%c%[%]]') or not value:find('%S') then return end
   return before..value..after
  end
  if prefix~='' then
   local whole=label(body)
   if whole then return prefix..whole end
  end
  -- A visible key cap also disambiguates compact and full-width
  -- separators. Keep all authored spaces, and refuse multiple separators.
  local sep=body:find('：',1,true) and '：' or ':'
  local at=body:find(sep,1,true)
  if not at or body:find(sep,at+#sep,true) or (sep~=':' and body:find(':',1,true)) then return end
  local left,right=body:sub(1,at-1),body:sub(at+#sep)
  if prefix=='' and (sep~=':' or right:sub(1,1)~=' ') then return end
  local action,item=label(left),label(right)
  if action and item then return prefix..action..sep..item end
 end
 function self.bound(binding,value)
  if bindingActive or not options.active or not options.active() then return end
  bindingActive=true
  local ok=pcall(function()
   local b,path,address=boundWidget(binding);if not b then return end
   local source=value:get():ToString()
   if type(source)~='string' or #source==0 or #source>24000 or source:find('\0',1,true) or options.protected(source) then return end
   if options.displayable and not options.displayable(source,b) then return end
   local key=binding:GetFullName():match('%s(.+)$');if not key then return end
   local r=bindings[key]
   if not r then
    -- These entries are a bounded observation index, not restoration owners:
    -- only the current getter result is replaced. A retained old menu must
    -- never fill the index and prevent later controls from using their cache.
    -- Rotate scalar observations in O(1), revalidating the live instance below
    -- on every invocation; source properties and delegates stay untouched.
    r={}
    if #bindingOrder>=512 then
     bindingSlot=math.min(bindingSlot,#bindingOrder)
     bindings[bindingOrder[bindingSlot]]=nil;bindingOrder[bindingSlot]=key
     bindingSlot=bindingSlot%#bindingOrder+1;stats.bindingRotated=stats.bindingRotated+1
    else bindingOrder[#bindingOrder+1]=key end
    bindings[key]=r
   end
   local previous=r.source
   if previous~=source then
    r.streaming=previous and #source>#previous and source:sub(1,#previous)==previous or false;r.changedAt=clock()
   end
   if previous~=source and not r.streaming then r.opening=options.cacheRevision and options.cacheRevision();r.choice={} end
   r.widget=path;r.address=address;r.bindingAddress=binding:GetAddress();r.source=source
   local translated,canonical,defer,ambiguous=options.lookup(source,r.streaming,r.opening,r.choice)
   if defer and not canonical and not ambiguous and clock()-(r.changedAt or 0)>=0.35 then translated=options.lookup(source,false);defer=false end
   if not translated and not defer and not ambiguous then translated=prompt(source,r.streaming) end
   if canonical then r.requestSource=canonical elseif defer then r.requestSource=false else r.requestSource=source end
   if type(translated)~='string' or translated==source or translated:match('^%s*$') or #translated>48000 or translated:find('\0',1,true) then r.applied=nil;return end
   -- Modify only this getter result. Its source property, delegate and setter
   -- remain untouched, so changing numbers/quests continues to use game logic.
   value:set(makeText(translated))
   if value:get():ToString()~=translated then error('Binding return update not confirmed') end
   stats.bindingHits=stats.bindingHits+1
   if r.applied~=translated then options.applied(translated,b,source) end
   r.applied=translated
  end)
  bindingActive=false
  if not ok then stats.bindingErrors=stats.bindingErrors+1 end
 end
 function self.startBindings()
  if type(RegisterHook)~='function' or type(UnregisterHook)~='function' or type(IsInGameThread)~='function' then return false end
  local path='/Script/UMG.TextBinding:GetTextValue'
  local ok,pre,post=pcall(function()
   local fn=resolve(path);if not fn or not fn:IsValid() then return end
   local fields={};fn:ForEachProperty(function(p)
    fields[#fields+1]={p:GetFName():ToString(),p:GetClass():GetFName():ToString()};if #fields>2 then return true end
   end)
   if #fields~=1 or fields[1][1]~='ReturnValue' or fields[1][2]~='TextProperty' then return end
   return RegisterHook(path,function()end,function(context,value)
    if IsInGameThread() then self.bound(context:get(),value) end
   end)
  end)
  if ok and type(pre)=='number' and type(post)=='number' then bindingHook={path,pre,post};return true end
  return false
 end
 function self.closeBindings()
  if bindingHook then
   local ok=pcall(UnregisterHook,bindingHook[1],bindingHook[2],bindingHook[3])
   if ok then bindingHook=nil else stats.bindingErrors=stats.bindingErrors+1 end
  end
 end
 local function stopWaiting(key,r)
  if not r.waiting then return end
  if r.waitingPrevious then records[r.waitingPrevious].waitingNext=r.waitingNext else waitingFirst=r.waitingNext end
  if r.waitingNext then records[r.waitingNext].waitingPrevious=r.waitingPrevious else waitingLast=r.waitingPrevious end
  r.waiting=nil;r.waitingPrevious=nil;r.waitingNext=nil;waitingCount=waitingCount-1
 end
 local roles,roster,version,serial,contract={},nil,-1,0,'fusion-character-runtime-1'
 local negotiated=false
 local visibleBodies={}
 function self.prepareCharacters(q)
  roles,roster,version={},nil,-1
  visibleBodies={}
  negotiated=q.characterRuntimeContract==contract
  return negotiated and contract or nil
 end
 local function forget(key)
  roles[key]=nil
  local r=records[key];if not r then return end
  stopWaiting(key,r)
  if r.previous then records[r.previous].following=r.following else first=r.following end
  if r.following then records[r.following].previous=r.previous else last=r.previous end
  if cursor==key then cursor=r.following or first end
  if sourceCursor==key then sourceCursor=r.following or first end
  local sources=bySource[r.source];sources[key]=nil;if next(sources)==nil then bySource[r.source]=nil end
  records[key]=nil;recordCount=recordCount-1
 end
 local function observe(key,address,source)
  -- Only unmodified observations can be evicted. Restoration ownership is
  -- proportional to live controls actually changed, never capped by menu
  -- history. Linked cursors keep collection/update/restore work frame-bounded.
  if waitingCount>=512 then forget(waitingFirst);stats.observationsRotated=stats.observationsRotated+1 end
  local r={address=address,source=source,previous=last,waiting=true,waitingPrevious=waitingLast}
  if last then records[last].following=key else first=key end
  if waitingLast then records[waitingLast].waitingNext=key else waitingFirst=key end
  records[key]=r;last=key;waitingLast=key;recordCount=recordCount+1;waitingCount=waitingCount+1
  cursor=cursor or key;sourceCursor=sourceCursor or key
  bySource[source]=bySource[source] or {};bySource[source][key]=true
  return r
 end
 local function descriptor(b)
  local path,address,rich=instance(b);if not path then return end
  if rich then
   local text=b:GetText():ToString()
   -- Native URichTextBlock has no UTextBlock.TextDelegate. Replace only plain
   -- display text. Markup and decorators keep their authored input and layout.
   if type(text)~='string' or #text==0 or #text>24000 or text:find('[<>]') or text:find('\0',1,true) then return end
   return path,address,text,true
  end
  local d=b.TextDelegate
  if type(d)~='table' or not d.FunctionName or not d.Object then stats.unknownSkipped=stats.unknownSkipped+1;return end
  if d.FunctionName:ToString()~='None' or d.Object:IsValid() or d.Object:GetAddress()~=0 then
   stats.boundSkipped=stats.boundSkipped+1;return
  end
  local text=b:GetText():ToString()
  if type(text)~='string' or #text==0 or #text>24000 or text:find('\0',1,true) then return end
  return path,address,text
 end
 local function live(key,r)
  local b=resolve(key);local k,a,text=descriptor(b)
  if k~=key or a~=r.address then return end
  return b,text
 end
 local function owned(r,text)
  return r and (text==r.applied or text==r.previousApplied)
 end
 -- A marked dialogue widget must directly own a panel with two visible
 -- text leaves. Never infer identity from control names or neighbouring menus.
 local function identify(b,source,displayOnly)
  if not displayOnly and (not roster or not next(roster) or utf8.len(source)<10) then return end
  if #source>600 or source:find('[<>]') or not options.richVisible(b) then return end
  local panel=b:GetParent()
  if not panel or not panel:IsValid() or panel:IsA('/Script/UMG.Button') or panel:IsA('/Script/UMG.WidgetSwitcher') then return end
  local tree=b:GetOuter()
  if not tree:IsValid() or not tree:IsA('/Script/UMG.WidgetTree') then return end
  local owner=tree:GetOuter()
  if not owner:IsValid() or not owner:IsA('/Script/UMG.UserWidget') then return end
  local class=owner:GetClass():GetFName():ToString():lower()
  if not class:find('dialogue',1,true) and not class:find('conversation',1,true) then return end
  local count=panel:GetChildrenCount()
  if count<2 or count>16 then return end
  local body,name,actor=false,nil,nil
  for i=0,count-1 do
   local child=panel:GetChildAt(i)
   if not child or not child:IsValid() then return end
   if child:IsVisible() then
    if child:GetParent():GetAddress()~=panel:GetAddress() or not options.richVisible(child) then return end
    if child:GetAddress()==b:GetAddress() then
     if body then return end
     body=true
    else
     local key,address,label,rich=descriptor(child)
     if name or not key then return end
     if displayOnly then
      -- Recover only exact, unambiguous originals. Never promote a translated
      -- label, a partial typewriter frame or a third visible sibling.
      if body or rich or label:find('[<>%c]') or child:GetOuter():GetAddress()~=tree:GetAddress() then return end
      local sibling=records[key]
      if sibling and sibling.address==address and owned(sibling,label) then label=sibling.source
      elseif options.displayOrigin then
       local original,known=options.displayOrigin(label)
       if known and not original then return end
       if original then label=original elseif options.protected(label) then return end
      end
      name=label:match('^%s*(.-)%s*$')
      if name=='' or utf8.len(name)>40 or name==source or name:match('^[%d%s%p]+$') then return end
     else
      local sibling=records[key]
      if sibling and sibling.address==address and owned(sibling,label) then label=sibling.source end
      name=label:match('^%s*(.-)%s*$')
      actor=roster[name]
      if type(actor)~='string' or utf8.len(name)>40 or utf8.len(name)>=utf8.len(source) then return end
     end
    end
   end
  end
  if displayOnly and body then return name end
  if body and actor then return actor,name,panel:GetAddress() end
 end
 function self.visibleSpeaker(b,value)
  if not negotiated or not options.active() then return end
  local key,address,current,rich=descriptor(b)
  if not key or not rich or current~=value then return end
  local name=identify(b,value,true)
  if name and options.displayOrigin then
   local old=visibleBodies[key]
   if not old or old.address~=address or old.value~=value or old.name~=name then
    serial=serial+1
    visibleBodies[key]={address=address,value=value,name=name,requestId='d'..serial}
   end
  end
  return name
 end
 local function speaker(key,r,b)
  if not negotiated or not roster or r.streaming then roles[key]=nil;return end
  local ok,id,name,parent=pcall(identify,b,r.source)
  if not ok or not id then roles[key]=nil;return end
  local row=roles[key]
  if not row or row.characterId~=id or row.displayName~=name or row.source~=r.source or row.parent~=parent then
   serial=serial+1
   row={characterId=id,displayName=name,source=r.source,requestId='w'..serial,parent=parent}
   roles[key]=row
  end
  return row
 end
 function self.pollCharacters(q,result)
  if not negotiated then return result end
  if type(q.characterSiblingRoster)=='table' then
   roster=q.characterSiblingRoster;version=q.characterSiblingRosterVersion or -1
  end
  result.characterSiblingRosterVersion=version;result.characterRuntimeContract=contract
  local rows,accepted={},{}
  for key in pairs(roles) do
   if #rows>=16 then break end
   local r=records[key];local ok,b,current=pcall(live,key,r)
   if not ok or not b or not (current==r.source or owned(r,current)) then roles[key]=nil
   else
    local row=speaker(key,r,b)
    if row then
     rows[#rows+1]={requestId=row.requestId,source=row.source,displayName=row.displayName,characterId=row.characterId}
     if q.characterRuntimeContract==contract and type(q.characterResults)=='table' then
      for _,v in ipairs(q.characterResults) do
       if v.requestId==row.requestId and v.source==row.source and v.characterId==row.characterId then
        local valid=v.fallback or type(v.text)=='string' and #v.text>0 and #v.text<=48000
         and not v.text:find('\0',1,true) and v.text:find('%S')
        if valid then
         local previous=row.text
         if v.fallback then row.text=nil else row.text=v.text end
         if previous~=row.text and options.active() then self.visit(b,true) end
         accepted[#accepted+1]=row.requestId
        end
       end
      end
     end
    end
   end
  end
  -- Observations are hints for a verified original only. This path has no
  -- setter and is independent of the native widget ownership/write contract.
  local function readPair(key,v)
   local b,value=live(key,v)
   if not b or value~=v.value or identify(b,value,true)~=v.name then return end
   local r=records[key]
   local original,known=options.displayOrigin(value)
   local source
   if r and r.address==v.address and owned(r,value) then source=r.source
   elseif known then source=original
   elseif not options.protected(value) and r and not r.streaming and r.source==value then source=value end
   if not source or source==v.name or #source>600 or source:find('[<>]') then return end
   return source
  end
  for key,v in pairs(visibleBodies) do
   local ok,source=pcall(readPair,key,v)
   if not ok or not source or not options.active() then visibleBodies[key]=nil
   elseif #rows<16 and not roles[key] then
    rows[#rows+1]={requestId=v.requestId,source=source,displayName=v.name,characterId='unreal-visible',framework='umg-dialogue'}
   end
  end
  result.characterRequests=rows;result.characterAccepted=accepted
  return result
 end
 local function confirmed(r,b)
  if not r.confirmed then stats.applied=stats.applied+1;r.confirmed=true end
  r.previousApplied=nil
  -- Text readback and font preparation are separate. A transient failure in
  -- the latter must remain retryable even though the translated Text is set.
  if r.fontPending then options.applied(r.applied,b,r.source);r.fontPending=nil end
 end
 -- Only unbound, visible interaction prompts qualify. Don't split arbitrary
 -- sentences or translate a localized part a second time. If two splits
 -- are possible or a template contains markup, leave the widget alone.
 local function promptControl(b)
  local kind=b:GetFName():ToString():lower()
  if not kind:find('prompt',1,true) and not kind:find('interact',1,true) then return false end
  local panel=b:GetParent()
  return panel and panel:IsValid() and panel:IsA('/Script/UMG.HorizontalBox') and options.richVisible(b)
 end
 local function interaction(b,source)
  if not options.displayOrigin or not options.exact or #source>240 or not source:find(' ',1,true)
   or source:find('[%c<>{}%[%]\\]') or options.exact(source) then return end
  if not promptControl(b) then return end
  local chosen,component
  for i in source:gmatch('() ') do
   local action,suffix=source:sub(1,i-1),source:sub(i+1)
   if i>1 and i<#source and not action:find(' $') and not suffix:find('^ ') then
    local original,knownItem=options.displayOrigin(suffix)
    local verb,knownAction=options.displayOrigin(action)
    local candidate
    if (original or knownItem) and not (verb or knownAction) then
     local localized=options.exact(action)
     candidate=original and options.exact(action..' '..original)
     if not candidate and localized and localized~=action then
      -- Some translations put a gap between a preposition and the verb.
      local left,right=localized:match('^(.+)……(.+)$')
      candidate=left and not right:find('……',1,true) and (left..suffix..right) or (localized..' '..suffix)
     end
     if not candidate and options.actionCandidate and options.actionCandidate(action) then
      if component then return end
      component=action
     end
    elseif (verb or knownAction) and not (original or knownItem) then
     -- A displayed action can have several sources. Preserve it verbatim
     -- and translate the exact item only. Rebuild a full key only if unique.
     local item=options.exact(suffix)
     candidate=(verb and options.exact(verb..' '..suffix)) or (item and item~=suffix and action..' '..item)
    end
    if candidate then
     if chosen then return end
     chosen=candidate
    end
   end
  end
  if chosen and not chosen:find('[%c<>{}%[%]\\]') and chosen:find('%S') then return chosen end
  return nil,component
 end
 -- A RichTextBlock can append the next letter to GetText(). Keep its
 -- accumulator intact and hold only paint, with a short, reversible lease.
 local holds={}
 local function reveal(key)
  local h=holds[key];if not h then return true end
  local ok=pcall(function()
   local b=resolve(key)
   if b and b:IsValid() and b:GetAddress()==h.address and b:GetRenderOpacity()==0 then
    b:SetRenderOpacity(h.opacity)
    if b:GetRenderOpacity()==0 then error('opacity restore') end
   end
  end)
  if ok then holds[key]=nil end
  return ok
 end
 local function releaseHolds(all)
  local now=clock()
  for key,h in pairs(holds) do if all or now>=h.untilTime then reveal(key) end end
 end
 local function hold(key,b,address)
  local h=holds[key]
  if h and h.address~=address then holds[key]=nil;h=nil end
  if h then h.untilTime=clock()+0.32;return end
  pcall(function()
   local opacity=b:GetRenderOpacity()
   if not opacity or opacity<=0 or opacity>1 then return end
   holds[key]={address=address,opacity=opacity,untilTime=clock()+0.32}
   b:SetRenderOpacity(0);stats.paintHolds=(stats.paintHolds or 0)+1
  end)
 end
 function self.visit(b,apply,onSet)
  if writing then return false end
  local success,result=pcall(function()
   local key,address,source,rich=descriptor(b);if not key then return false end
   local dialogue=rich and key:lower():find('dialogue',1,true) or rich and key:lower():find('conversation',1,true)
   local reply=rich and (key:lower():find('reply',1,true) or key:lower():find('option',1,true))
   if reply then
    stats.replyVisits=(stats.replyVisits or 0)+1
    if onSet then stats.replyEvents=(stats.replyEvents or 0)+1 end
   end
   -- Reply labels are initialized before their panel is attached. Only a
   -- direct setter, a validated instance and an exact cache hit qualify.
   local immediate=onSet and reply and options.exact and options.exact(source)
   if immediate then stats.replySet=(stats.replySet or 0)+1 end
   if rich and not immediate and (not options.richVisible or not options.richVisible(b)) then return false end
   local r=records[key]
   if r and r.address~=address then forget(key);r=nil end
   local current=source
   if owned(r,current) then
    -- Resolve the latest cache against the saved original, never our own
    -- Chinese display. This also makes corrections visible on an open menu.
    source=r.source
    if apply and current==r.applied then confirmed(r,b) end
   end
   -- A game update replaces our previous source; never force the old label.
   local previous=r and r.source
   local growing=previous and #source>#previous and source:sub(1,#previous)==previous
   local opening=growing and r.opening
   local choice=growing and r.choice
   if r and source~=r.source then forget(key);stats.released=stats.released+1;r=nil end
   if options.displayable and not options.displayable(source,b) then return false end
   local composed,component
   if apply and not rich and not growing then
    local valid,value,part=pcall(interaction,b,source)
    if valid then composed,component=value,part end
   end
   if not composed and not component and options.protected(source) then return false end
   if not r then
    r=observe(key,address,source)
    r.streaming=growing or false;r.changedAt=clock()
    r.opening=opening or (options.cacheRevision and options.cacheRevision());r.choice=choice or {}
   end
   if not apply then return true end
   local translated,canonical,defer,ambiguous=options.lookup(source,r.streaming,r.opening,r.choice)
   if defer and not canonical and not ambiguous and clock()-(r.changedAt or 0)>=0.35 then translated=options.lookup(source,false);defer=false end
   -- A separate name label will never extend the action widget. Once stable,
   -- allow an exact localized action even if longer sentences share its prefix.
   if not rich and (defer or ambiguous) and not growing and options.exact and options.exact(source)
    and clock()-r.changedAt>=0.12 then
    local valid,promptLabel=pcall(promptControl,b)
    if valid and promptLabel then translated=options.exact(source);canonical=source;defer=false;ambiguous=false end
   end
   if immediate and not growing then translated=immediate;canonical=source;defer=false;ambiguous=false end
   if composed then translated=composed;defer=false;ambiguous=false end
   if component then r.requestSource=component;return true end
   -- The stream index returns the canonical source even for an exact
   -- completed line. Only that complete match can end a growing observation.
   if canonical==source and not defer and not ambiguous then r.streaming=false end
   if dialogue and not reply and options.continuation then
    if (r.streaming or utf8.len(source)==1 or holds[key]) and clock()-r.changedAt<0.32
     and options.continuation(source) then
     hold(key,b,address);r.requestSource=false;return true
    end
    reveal(key)
   end
   local role=speaker(key,r,b)
   if role and role.text and not defer and not ambiguous and (not canonical or canonical==source) and not (rich and role.text:find('[<>]')) then
    translated=role.text;r.roleApplied=true
   elseif r.roleApplied then
    r.roleApplied=nil
    if not translated and owned(r,current) then
     writing=true;local restored=pcall(function() b:SetText(makeText(source)) end);writing=false
     if restored and b:GetText():ToString()==source then forget(key) else r.roleApplied=true end
     return true
    end
   end
   if not translated and not defer and not ambiguous then translated=composed or prompt(source,r.streaming) end
   -- An unbound RichTextBlock can itself be the typewriter's accumulator.
   -- Appending the next source character to a translated prefix corrupts both
   -- scripts. Keep requesting the full line but only commit its complete hit.
   if rich and defer then translated=nil end
   if composed then r.requestSource=false elseif canonical then r.requestSource=canonical elseif defer then r.requestSource=false else r.requestSource=source end
   if type(translated)~='string' or translated==source or translated:match('^%s*$') or #translated>48000 or translated:find('\0',1,true) then return true end
   if rich and translated:find('[<>]') then return true end
   if current==translated and owned(r,current) then return true end
   -- Record ownership before invoking an engine operation, including failure
   -- after assignment. Disable retries can then restore a partial write.
   stopWaiting(key,r)
   if r.applied~=translated then r.previousApplied=r.applied end
   r.applied=translated;r.confirmed=false;r.fontPending=true;writing=true
   local ok=pcall(function() b:SetText(makeText(translated)) end)
   writing=false
   if not ok or b:GetText():ToString()~=translated then stats.errors=stats.errors+1;return false end
   confirmed(r,b)
   return true
  end)
  writing=false
  if not success then stats.errors=stats.errors+1;return false end
  return result
 end
 function self.sources()
  local out,unique={},{};local count=math.min(32,recordCount);local start=clock();local bytes=0
  local function add(source)
   if not unique[source] and bytes+#source<=65536 then
    out[#out+1]=source;unique[source]=true;bytes=bytes+#source
   end
  end
  for _=1,count do
   if not sourceCursor or clock()-start>=0.0015 then break end
   local key=sourceCursor;local r=records[key];sourceCursor=r.following or first
   local ok,b,text=pcall(live,key,r)
   if not ok or not b then forget(key)
   elseif text~=r.source and not owned(r,text) then forget(key)
   else if r.requestSource~=false then add(r.requestSource or r.source)end end
  end
  start=clock()
  for _=1,math.min(16,#bindingOrder) do
   if #bindingOrder==0 or clock()-start>=0.0015 then break end
   bindingCursor=math.min(bindingCursor,#bindingOrder);local key=bindingOrder[bindingCursor]
   local r=bindings[key];local ok,b=pcall(boundLive,key,r)
   if not ok or not b then bindings[key]=nil;table.remove(bindingOrder,bindingCursor)
   else
    -- Reevaluate its real binding so a stale captured source never becomes
    -- write permission after the game changes the value.
    local good=pcall(function()b:GetText()end)
    if good and r.requestSource~=false then add(r.requestSource or r.source) end
    bindingCursor=bindingCursor%#bindingOrder+1
   end
  end
  return out
 end
 function self.requestSource(source)
  -- A fragment suppression is permission from a still-live observed control,
  -- not from a historical prefix match. Runtime capture uses this same choice.
  local start,visited=clock(),0
  for key in pairs(bySource[source]or{})do
   if visited>=64 or clock()-start>=0.0015 then break end;visited=visited+1
   local r=records[key];local ok,b,text=pcall(live,key,r)
   if ok and b and (text==r.source or owned(r,text))then return r.requestSource end
  end
  for _,key in ipairs(bindingOrder)do
   if visited>=512 or clock()-start>=0.0015 then break end;visited=visited+1
   local r=bindings[key]
   if r.source==source then local ok,b=pcall(boundLive,key,r);if ok and b then return r.requestSource end end
  end
 end
 function self.accepts(source)
  -- The observation still has to be live; a historical string alone is not
  -- permission. The actual setter performs the complete validation again.
  local start=clock();local visited=0
  for key in pairs(bySource[source] or {}) do
   if visited>=64 or clock()-start>=0.0015 then break end;visited=visited+1
   local r=records[key]
   local ok,b,text=pcall(live,key,r)
   if ok and b and (text==source or owned(r,text)) then return true end
   forget(key)
  end
  for _,key in ipairs(bindingOrder) do
   if visited>=512 or clock()-start>=0.0015 then break end;visited=visited+1
   local r=bindings[key]
   if r.source==source then
    local ok,b=pcall(boundLive,key,r)
    if ok and b then
     local good=pcall(function()b:GetText()end)
     if good and r.source==source then return true end
    end
   end
  end
  return false
 end
 function self.update(delivered)
  releaseHolds(false)
  local start=clock();local visited=0
  -- The last visible dialogue may be behind hundreds of menu owners in
  -- the rotation. Prioritize exact hits of this batch, retaining at least
  -- half the visit quota for the regular rotation and resume queue.
  local priority={}
  if delivered and options.active() then
   for index,source in ipairs(delivered) do
    if index>128 or visited>=16 or clock()-start>=0.0015 then break end
    for key in pairs(bySource[source] or {}) do
     if visited>=16 or clock()-start>=0.0015 then break end
     if not priority[key] then
      priority[key]=true;visited=visited+1
      local r=records[key]
      local ok,b,text=pcall(live,key,r)
      if not ok or not b then forget(key)
      elseif text==source or owned(r,text) then self.visit(b,true) end
     end
    end
   end
  end
  -- Restoration releases ownership, but remember scalar hints for those same
  -- controls until enable can revisit them. Otherwise an unchanged static
  -- label has no new setter/show event and can stay original indefinitely.
  -- Hints are consumed, not accumulated across toggles; there is no hard cap
  -- that can silently strand later live controls. All work shares this budget.
  while resumeHead<=resumeTail and visited<32 and clock()-start<0.003 and options.active() do
   local key=resumeOrder[resumeHead];local r=resumed[key]
   resumeOrder[resumeHead]=nil;resumeHead=resumeHead+1;resumed[key]=nil;visited=visited+1
   local ok,b,text=pcall(live,key,r)
   if ok and b and text==r.source then self.visit(b,true) end
  end
  if resumeHead>resumeTail then resumed={};resumeOrder={};resumeHead=1;resumeTail=0 end
  local count=math.min(32-visited,recordCount)
  for _=1,count do
   if not cursor or clock()-start>=0.003 then break end
   local key=cursor;local r=records[key];cursor=r.following or first
   if r and not priority[key] then
    local ok,b=pcall(live,key,r)
    if ok and b then self.visit(b,true) else forget(key) end
   end
  end
 end
 function self.restoreStep()
  releaseHolds(true)
  -- Getter hooks stop replacing results as soon as the enabled flag clears.
  bindings={};bindingOrder={};bindingCursor=1;bindingSlot=1
  local start=clock();local key=first
  for _=1,math.min(32,recordCount) do
   if not key or clock()-start>=0.003 then break end
   local r=records[key]
   local following=r.following
   local ok=pcall(function()
    local b,text=live(key,r)
    if b and owned(r,text) then
     writing=true;b:SetText(makeText(r.source));writing=false
     if b:GetText():ToString()~=r.source then error('Widget restore not confirmed') end
     stats.restored=stats.restored+1
    end
    if b and r.applied and b:GetText():ToString()==r.source then
     if not resumed[key] then resumeTail=resumeTail+1;resumeOrder[resumeTail]=key end
     resumed[key]={address=r.address,source=r.source}
    end
    forget(key)
   end)
   writing=false;if not ok then stats.errors=stats.errors+1 end
   key=following
  end
  return recordCount==0 and next(holds)==nil
 end
 function self.count() return recordCount end
 function self.status() local r={};for k,v in pairs(stats) do r[k]=v end;r.records=recordCount;r.observations=waitingCount;r.ownedRecords=recordCount-waitingCount;r.resumePending=resumeTail-resumeHead+1;r.bindingRecords=#bindingOrder;r.bindingHook=bindingHook~=nil;r.mode='live-umg-text';return r end
 return self
end
return M
