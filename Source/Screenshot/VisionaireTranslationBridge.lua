-- Visionaire 5 display-boundary bridge. Original strings, fonts, timing and saves stay owned by the game.
-- json is the bundled, MIT-licensed rxi decoder supplied by the bootstrap wrapper.
local pathBytes=os.getenv('FUSION_VISIONAIRE_SESSION_UTF8')
if not pathBytes or #pathBytes==0 or #pathBytes%2~=0 or not pathBytes:match('^%x+$') then return end
local root=pathBytes:gsub('%x%x',function(pair) return string.char(tonumber(pair,16)) end)
local secret=os.getenv('FUSION_VISIONAIRE_SECRET')
if not root or not secret or #secret~=64 or not secret:match('^%x+$') then return end
-- The player serializes global tables into save games. Keep the mailbox
-- sequence, epoch, translations and pending writes local to this session.
if type(rawget(_G,'FusionVisionaire184Tick'))=='function' then return end
local F={enabled=os.getenv('FUSION_VISIONAIRE_TRANSLATION')=='1',ready=true,epoch=0,revision=0,
 cache={},count=0,bytes=0,seen={},seenCount=0,seenBytes=0,pending={},lastId=0,rendered={},renders=0,
 captures=0,failures=0,fragments={},owned={},fragmentCount=0,fragmentBytes=0,layouts=setmetatable({},{__mode='k'})}
local arrays=setmetatable({},{__mode='k'})
local function array(t) arrays[t]=true;return t end
local function encode(v,depth)
 depth=depth or 0;if depth>12 then error('json depth') end
 if type(v)~='table' then return json.encode(v) end
 local out={}
 if arrays[v] then for i=1,#v do out[#out+1]=encode(v[i],depth+1) end;return '['..table.concat(out,',')..']' end
 for k,x in pairs(v) do if type(k)=='string' then out[#out+1]=json.encode(k)..':'..encode(x,depth+1) end end
 return '{'..table.concat(out,',')..'}'
end
local function read(name,limit)
 local f=io.open(root..'/'..name,'rb');if not f then return end
 local bytes=f:read(limit+1);f:close();if not bytes or #bytes>limit then return end
 -- Reject excessive nesting before entering the decoder; quoted braces are not nesting.
 local depth,quoted,escaped=0,false,false
 for i=1,#bytes do local c=bytes:sub(i,i)
  if quoted then if escaped then escaped=false elseif c=='\\' then escaped=true elseif c=='"' then quoted=false end
  elseif c=='"' then quoted=true elseif c=='{' or c=='[' then depth=depth+1;if depth>16 then return end
  elseif c=='}' or c==']' then depth=depth-1 end
 end
 local ok,value=pcall(json.decode,bytes);if ok and type(value)=='table' then return value end
end
local function write(name,value)
 local ok,bytes=pcall(encode,value);if not ok then return false end
 local p=root..'/'..name;local f=io.open(p..'.tmp','wb');if not f then return false end
 local saved=f:write(bytes);f:close();if not saved then return false end
 os.remove(p);return os.rename(p..'.tmp',p)~=nil
end
local function valid(s,max)
 return type(s)=='string' and #s>0 and #s<=max and not s:find('%z') and utf8.len(s)~=nil
end
if not utf8 or type(utf8.len)~='function' or type(registerHookFunction)~='function' or type(setDelay)~='function'
 or not graphics or type(graphics.drawFont)~='function' or type(graphics.fontDimension)~='function'
 or type(graphics.fontLineHeight)~='function' or type(graphics.performLinebreaks)~='function' then
 write('hello.json',{secret=secret,protocol=184,engine='visionaire',liveDraw=false,error='unsupported-runtime-api'})
 return
end
local function fragment(s)
 local value=F.fragments[s];return value and not value.ambiguous and value.text or nil
end
-- The engine exposes one pause-delimited display chunk at a time. Only derive
-- pairs when both sides preserve the exact same pause-token sequence. Collisions
-- stay unresolved; an exact runtime/manual translation always wins.
local function fragments(source,target)
 for _,s in ipairs(F.owned[source] or {}) do
  local old=F.fragments[s];if old and old.owner==source then F.fragments[s]=nil;F.fragmentCount=F.fragmentCount-1 end
 end
 F.owned[source]=nil
 local pairs,sp,tp,has={},1,1,false
 for i=1,1024 do
  local a,b=source:find('<p%d*%.?%d*>',sp);local c,d=target:find('<p%d*%.?%d*>',tp)
  if not a and not c then
   if not has then return end;pairs[#pairs+1]={source:sub(sp),target:sub(tp)};break
  end
  if not a or not c or source:sub(a,b)~=target:sub(c,d) or i==1024 then return end
  has=true;pairs[#pairs+1]={source:sub(sp,a-1),target:sub(tp,c-1)};sp=b+1;tp=d+1
 end
 local owned={}
 for _,pair in ipairs(pairs) do local s,t=pair[1],pair[2]
  if valid(s,24000) and valid(t,48000) and s:match('%S') then
   local old=F.fragments[s]
   if old then
    if old.owner~=source or old.text~=t then F.fragments[s]={ambiguous=true} end
   elseif F.fragmentCount<100000 and F.fragmentBytes+#s+#t+#source<16777216 then
    F.fragments[s]={owner=source,text=t};owned[#owned+1]=s;F.fragmentCount=F.fragmentCount+1;F.fragmentBytes=F.fragmentBytes+#s+#t+#source
   end
  end
 end
 if #owned>0 then F.owned[source]=owned end
end
local function put(s,t)
 if not valid(s,24000) or not valid(t,48000) then return false end
 local old=F.cache[s];local cost=#t+(old and -#old or #s)
 if (not old and F.count>=100000) or F.bytes+cost>67108864 then return false end
 if not old then F.count=F.count+1 end;F.bytes=F.bytes+cost;F.cache[s]=t;if old~=t then fragments(s,t) end;return true
end
local startup=read('startup.json',33554432)
if startup and startup.secret==secret and type(startup.entries)=='table' then F.fontRanges=startup.fontRanges;for s,t in pairs(startup.entries) do put(s,t) end end
local function field(s)
 if fusionFields and F.ready and F.enabled and not F.cache[s] then
  return fusionFields.render(s,function(key) return F.cache[key] end)
 end
end
local function configureFields(q)
 if fusionFields and q.fieldFormats then fusionFields.configure(q.fieldFormats,q.fieldWords) end
end
local function capture(s)
 if not F.ready or not F.enabled or not valid(s,24000) or not s:match('%S') or F.seen[s] then return end
 if #F.pending>=4096 or F.seenCount>=100000 or F.seenBytes+#s>16777216 then return end
 F.seen[s]=true;F.seenCount=F.seenCount+1;F.seenBytes=F.seenBytes+#s;F.captures=F.captures+1
 if not field(s) and (not fragment(s) or F.cache[s]) then F.pending[#F.pending+1]=s end
end
function FusionVisionaire184Capture(text)
 local ok,original=pcall(function() return text.CurrentText end)
 if not ok then return nil end;capture(original);return original
end
local function clone(font)
 local candidate=Fonts['__FusionVisionaire184_Font_'..tostring(font.id)]
 if not candidate or candidate.empty then return nil end
 return candidate
end
-- A native CurrentText setter does not rebuild the current glyphs in 5.3.7.
-- Draw through the engine's textRender callback so delayed results are visible
-- without advancing the dialogue, editing its data, or changing pause/audio state.
local function nativeRuns(text,line,font,limit)
 local ranges=F.fontRanges and F.fontRanges[tostring(text.Font.id)]
 if type(ranges)~='table' or #ranges<2 or type(utf8.codes)~='function' or type(utf8.char)~='function' or #line>2048 then return end
 local runs={};local width,height=0,0
 local function present(c)
  local lo,hi=1,math.floor(#ranges/2)
  while lo<=hi do
   local mid=math.floor((lo+hi)/2)
   if c<ranges[mid*2-1] then hi=mid-1 elseif c>ranges[mid*2] then lo=mid+1 else return true end
  end
  return false
 end
 for _,c in utf8.codes(line) do
  -- Let the original single-font renderer shape connected text and clusters.
  if c<32 or c>65535 or c>=768 and c<=879 or c>=1424 and c<8192 or c>=8203 and c<=8207
   or c>=8400 and c<=8447 or c==12441 or c==12442 or c>=65024 and c<=65039 then return end
  local face=present(c) and text.Font or font
  local row=runs[#runs]
  if not row or row.font~=face then row={font=face,text=''};runs[#runs+1]=row end
  row.text=row.text..utf8.char(c)
 end
 if #runs==0 or #runs>96 then return end
 for _,run in ipairs(runs) do
  graphics.font=run.font
  run.x=width;run.height=graphics.fontLineHeight()
  local advance=graphics.fontDimension(run.text).x
  if type(advance)~='number' or advance<=0 or type(run.height)~='number' or run.height<=0 then
   graphics.font=font;return
  end
  width=width+advance;height=math.max(height,run.height)
 end
 graphics.font=font
 if width>limit or width<=0 then return end
 return runs,width,height
end
-- Bound the translation to the wider of two layouts known to this renderer.
-- Measuring the unbroken source string could overestimate a wrapped subtitle.
local function sourceWidth(original)
 local lines=graphics.performLinebreaks(original)
 if type(lines)~='table' or #lines>128 then return 0 end
 local width=0
 for _,line in ipairs(lines) do
  if type(line)~='string' then return 0 end
  width=math.max(width,graphics.fontDimension(line).x)
 end
 return width
end
local function layout(text,original,translated)
 local font=clone(text.Font);if not font then error('CJK font clone unavailable') end
 local prior=graphics.font;graphics.font=text.Font
 local nativeHeight=graphics.fontDimension(original).y
 local limit=0
 if F.fontRanges and F.fontRanges[tostring(text.Font.id)] then
  local ok,width=pcall(sourceWidth,original);if ok then limit=width end
 end
 graphics.font=font
 local lines=graphics.performLinebreaks(translated)
 if type(lines)~='table' or #lines==0 or #lines>128 then graphics.font=prior;error('Unsupported text layout') end
 local rows,maxwidth,height={},0,0
 for _,line in ipairs(lines) do
  if type(line)~='string' then graphics.font=prior;error('Unsupported line value') end
  local width=graphics.fontDimension(line).x
  rows[#rows+1]={text=line,width=width};limit=math.max(limit,width)
 end
 local lineHeight=graphics.fontLineHeight()
 if type(lineHeight)~='number' or lineHeight<=0 then graphics.font=prior;error('Invalid font metrics') end
 for _,row in ipairs(rows) do
  local runs,width,tallest=nativeRuns(text,row.text,font,limit)
  row.runs=runs;row.width=width or row.width
  row.top=height;row.height=math.max(lineHeight,tallest or 0)
  maxwidth=math.max(maxwidth,row.width);height=height+row.height
 end
 graphics.font=prior
 return {source=original,translation=translated,font=font,sourceFont=text.Font.id,rows=rows,width=maxwidth,height=height,nativeHeight=nativeHeight}
end
local function draw(text,original,translated)
 local cached=F.layouts[text]
 if not cached or cached.source~=original or cached.translation~=translated or cached.sourceFont~=text.Font.id then
  cached=layout(text,original,translated);F.layouts[text]=cached
 end
 local p=text.Position;local alignment=text.Alignment;local x,y=p.x,p.y
 -- Longer translations grow upward from the original lower edge instead of
 -- falling below the game's bottom-anchored subtitle area.
 y=math.max(0,y-math.max(0,cached.height-cached.nativeHeight))
 local oldFont=graphics.font;graphics.font=cached.font
 -- Alignment values 0/1/2 anchor at left/right/centre. The variants 3/4/5
 -- centre or left-anchor the whole block while aligning individual lines.
 if alignment==3 or alignment==4 then x=x-cached.width/2 end
 for _,row in ipairs(cached.rows) do
  local dx=x
  if alignment==1 then dx=x-row.width elseif alignment==2 then dx=x-row.width/2
  elseif alignment==4 then dx=x+cached.width-row.width elseif alignment==5 then dx=x+(cached.width-row.width)/2 end
  local top=y+row.top
  if row.runs then
   for _,run in ipairs(row.runs) do
    graphics.font=run.font
    graphics.drawFont(run.text,math.floor(dx+run.x),math.floor(top+(row.height-run.height)/2),1.0)
   end
   graphics.font=cached.font
  else graphics.drawFont(row.text,math.floor(dx),math.floor(top),1.0) end
 end
 graphics.font=oldFont
 if not F.rendered[original] then F.rendered[original]=true;F.renders=F.renders+1 end
end
local function acceptRestore()
 local intent=read('restore-intent.json',2048)
 if intent and intent.secret==secret and type(intent.token)=='string' and intent.token~=F.lastRestore then
  F.lastRestore=intent.token;F.waitingForDisable=true;F.enabled=false;F.epoch=F.epoch+1;F.revision=F.revision+1
 end
end
function FusionVisionaire184Render(text)
 -- The native drawing callback can run hundreds of times per frame. Check once
 -- after a suspended interval; the registered game-loop callback handles steady-state IPC.
 local second=os.time()
 if F.restoreSecond~=second then F.restoreSecond=second;acceptRestore() end
 local prior=graphics.font
 local ok,rendered=pcall(function()
  local original=text.CurrentText;capture(original)
  local translated=F.ready and F.enabled and (F.cache[original] or field(original) or fragment(original))
  if not translated then return false end
  draw(text,original,translated);return true
 end)
 graphics.font=prior
 if not ok then F.failures=F.failures+1;F.error=tostring(rendered):sub(1,300) end
 return ok and rendered -- A failed draw falls back to the engine's original rendering.
end
-- Visionaire 5 delivers mouse-over action labels separately from dialogue.
-- getActionText must return a string. Preserve the engine-composed text unless
-- we have taken responsibility for drawing this exact label.
-- Old players provide just the mouse position. Read the localized display
-- property, never the internal object key, when the second argument is absent.
local function actionObject()
 local object=game:getLink(VGameCurrentObject)
 if not object then return end
 local id=object:getId().tableId
 local key=id==eObjects and VObjectName or
  (eCharacters and id==eCharacters and VCharacterName) or
  (eItems and id==eItems and VItemName) or
  (eButtons and id==eButtons and VButtonName)
 if not key then return end
 local source=object:getTextStr(key)
 if type(source)=='string' then
  local menuButton=eButtons and id==eButtons and game.CurrentScene and game.CurrentScene.IsMenu
  return source,id==eObjects or menuButton
 end
end
local function actionLabel(pos,source)
 if not (F.ready and F.enabled and F.actionReady) or F.actionError or game.DrawActionText~=1 or game.UsedItemPicked==true then return end
 if not valid(source,1024) or source:find('[%c<>]') then return end
 capture(source)
 local target=F.cache[source]
 if not valid(target,2048) or target==source or target:find('[%c<>]') then return end
 local ui
 for _,candidate in ipairs(game.CurrentCharacter.Interfaces) do
  if candidate.Visible and candidate.DrawActionText then
   if ui then return end
   ui=candidate
  end
 end
 if not ui then return end
 local box=ui.ActionTextRect
 if not box or box.width<=0 or box.height<=0 or box.x<0 or box.y<0 then return end
 local native=ui.ActionTextFont
 local font=clone(native)
 if not font then return end
 graphics.font=native
 local nativeHeight=graphics.fontLineHeight()
 graphics.font=font
 local w=graphics.fontDimension(target).x
 local h=graphics.fontLineHeight()
 if w<=0 or w>box.width or h<=0 or nativeHeight<=0 then return end
 local row={source=source,text=target,font=font,x=math.floor(box.x+(box.width-w)/2),y=math.floor(box.y),revision=F.revision}
 -- Mouse text and fixed interface labels can be visible at the same time.
 -- Do not suppress the original if we cannot place all visible copies.
 if pos and type(pos.x)=='number' and type(pos.y)=='number' then
  local screen=game.WindowResolution
  if not screen or type(screen.x)~='number' or type(screen.y)~='number' or screen.x<=0 or screen.y<=0 then return end
  if box.x+box.width>screen.x or box.y+box.height>screen.y then return end
  -- A menu may use the same live, bounded action rectangle as a regular
  -- scene. Never suppress native text for an unknown cursor position.
  if not (pos.x>=0 and pos.y>=0 and pos.x<screen.x and pos.y<screen.y) then return end
  if h>box.height then
   -- A clone can have larger line metrics than the original. Only use
   -- available padding around the label on a verified on-screen rectangle.
   if h>nativeHeight*1.2 or box.height<nativeHeight*0.9 then return end
   row.y=math.floor(box.y-(h-box.height)/2)
   if row.y<0 or row.y+h>screen.y then return end
  end
  local pointerFont=clone(game.ActionTextFont)
  if not pointerFont then return end
  graphics.font=pointerFont
  local pointerW=graphics.fontDimension(target).x
  local pointerH=graphics.fontLineHeight()
  if pointerW<=0 or pointerH<=0 or pointerW>screen.x or pointerH>screen.y then return end
  local gap=math.ceil(pointerH/2)
  local px=pos.x+gap
  if px+pointerW>screen.x then px=pos.x-gap-pointerW end
  local py=math.max(0,math.min(screen.y-pointerH,math.floor(pos.y-pointerH/2)))
  if px<0 or px+pointerW>screen.x or (px<row.x+w and px+pointerW>row.x and py<row.y+h and py+pointerH>row.y) then return end
  row.pointer={font=pointerFont,x=math.floor(px),y=py}
 elseif h>box.height then return end
 F.action=row
 return ''
end
function FusionVisionaire184ActionText(pos,original)
 F.action=nil
 local ok,source,simple=pcall(actionObject)
 local fallback=type(original)=='string' and original or (ok and source or '')
 if not ok then F.actionError=tostring(source):sub(1,160);return fallback end
 if not simple or source~=fallback then return fallback end
 if valid(source,1024) and not source:find('[%c<>]') then capture(source) end
 local old=graphics.font
 local success,result=pcall(actionLabel,pos,source)
 graphics.font=old
 if not success then F.actionError=tostring(result):sub(1,160);return fallback end
 if result~=nil then return result end
 return fallback
end
function FusionVisionaire184ActionDraw()
 F.actionReady=true
 local row=F.action
 F.action=nil
 if not row or not F.enabled or not F.ready or F.revision~=row.revision then return end
 local old=graphics.font
 local ok,err=pcall(function()
  graphics.font=row.font
  graphics.drawFont(row.text,row.x,row.y,1.0)
  if row.pointer then
   graphics.font=row.pointer.font
   graphics.drawFont(row.text,row.pointer.x,row.pointer.y,1.0)
  end
 end)
 graphics.font=old
 if not ok then F.actionError=tostring(err):sub(1,160);F.failures=F.failures+1;return end
 if not F.rendered[row.source] then F.rendered[row.source]=true;F.renders=F.renders+1 end
end


local function state()
 return {epoch=F.epoch,enabled=F.enabled,entries=F.count,pending=#F.pending,rawCaptureCount=F.captures,
  rawCaptureCountSemantics='visionaire-current-display-text',nativePreprocessorHits=0,renderedSources=F.renders,
  writebacksConfirmed=F.renders,writebacksFailed=F.failures,layoutError=F.error,revision=F.revision,writebackSemantics='distinct-source-engine-draw-submitted-not-pixel-readback',
  fontStatus='cjk-clones-original-fonts-retained'}
end
local function command(q)
 if F.waitingForDisable and (q.op=='translationPrepare' or q.op=='translationEnable' or q.op=='translationApply') then return {epoch=F.epoch,enabled=false,stale=true,reason="restorePending"} end
 if q.op=='translationDisable' then F.waitingForDisable=false end
 local result={epoch=F.epoch}
 if q.op=='translationPrepare' then
  F.epoch=F.epoch+1
  if not q.preserveStartup then F.cache={};F.count=0;F.bytes=0;F.fragments={};F.owned={};F.fragmentCount=0;F.fragmentBytes=0;F.enabled=false end
  F.seen={};F.seenCount=0;F.seenBytes=0;F.pending={};F.revision=F.revision+1;result={epoch=F.epoch}
  if fusionFields then fusionFields.configure({},{});result.fieldFormats=true;result.numericFieldsOnly=true end
 elseif q.op=='translationEnable' then configureFields(q);F.enabled=true;F.revision=F.revision+1
 elseif q.op=='translationDisable' then F.enabled=false;F.epoch=F.epoch+1;F.revision=F.revision+1;result={epoch=F.epoch,restored=true}
 elseif q.op=='translationApply' then
  local n=0
  if q.epoch~=F.epoch then return {epoch=F.epoch,stale=true,stored=0,reason="epochMismatch"} end
  if type(q.entries)=='table' then for i=1,math.min(128,#q.entries) do local e=q.entries[i]
   if type(e)=='table' and put(e.source,e.text) then n=n+1 end
  end end
  F.revision=F.revision+1;result={epoch=F.epoch,stored=n}
 elseif q.op=='translationPoll' then configureFields(q)
  result=state();local texts={}
  -- StandardLanguage is the current text language. Speech and OS language may differ.
  local ok,locale=pcall(function() return game:getLink(VGameStandardLanguage):getName() end)
  result.activeTextLanguage=(ok and type(locale)=='string' and #locale<=80) and locale or ""
  for i=1,math.min(128,#F.pending) do texts[#texts+1]=table.remove(F.pending,1) end
  result.texts=array(texts);result.ahead=array({})
 elseif q.op=='translationState' then result=state()
 elseif q.op=='fontState' then result={available=true,mode='default',custom=false,independent=true,fontStatus='cjk-clones-original-fonts-retained'}
 else return nil end
 return result
end
local function poll()
 if not F.ready then return end
 acceptRestore()
 local stopped=read('stop.json',1024)
 if stopped and stopped.secret==secret then F.ready=false;F.enabled=false;return end
 if F.reply then if write('response-'..F.reply.id..'.json',F.reply) then F.lastId=F.reply.id;F.reply=nil end;return end
 local q=read('request.json',262144)
 if not q or q.secret~=secret or type(q.id)~='number' or q.id%1~=0 or q.id<=F.lastId or q.id>2147483647 then return end
 local ok,result=pcall(command,q)
 F.reply={id=q.id,secret=secret,ok=ok and result~=nil,result=ok and result or {epoch=F.epoch},reason=not ok and "invalidRequest" or (result==nil and "unsupportedOperation" or nil)}
 if write('response-'..q.id..'.json',F.reply) then F.lastId=q.id;F.reply=nil end
end
-- Loading a save can discard pending delays. Invalidate callbacks retained
-- by other runtimes so a load never leaves two polling loops running.
local generation=0
local function scheduleTick()
 local current=generation
 setDelay(50,function()
  if current==generation then FusionVisionaire184Tick() end
 end)
end
function FusionVisionaire184Tick()
 local ok=pcall(poll)
 if not ok then F.enabled=false;F.ready=false end
 if F.ready then scheduleTick() end
end
function FusionVisionaire184OnLoad(event)
 if event~='LoadingSavegameSuccess' then return end
 -- Discard only our obsolete global if a pre-fix save restored it.
 rawset(_G,'__fusion_visionaire184',nil)
 if not F.ready then return end
 generation=generation+1
 F.layouts=setmetatable({},{__mode='k'})
 scheduleTick()
end
if type(registerEventHandler)=='function' then
 pcall(registerEventHandler,'engineEvent','FusionVisionaire184OnLoad')
end
registerHookFunction('textText','FusionVisionaire184Capture')
registerHookFunction('textRender','FusionVisionaire184Render')
local action=false
if type(graphics.addDrawFunc)=='function' and game and VGameCurrentObject and VObjectName and eObjects then
 if pcall(graphics.addDrawFunc,'FusionVisionaire184ActionDraw()',1) then
  action=pcall(registerHookFunction,'getActionText','FusionVisionaire184ActionText')
 end
end
write('hello.json',{secret=secret,protocol=184,engine='visionaire',lua=_VERSION,
  displayText=true,liveDraw=true,hotspotTranslation=action})
scheduleTick()
