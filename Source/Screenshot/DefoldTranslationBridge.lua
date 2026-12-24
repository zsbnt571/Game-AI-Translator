-- Display boundary bridge. The game retains its original strings and node geometry.
local F=rawget(_G,'__fusion_defold_133')
if not F then
 F={ready=false,enabled=false,cache={},count=0,cacheBytes=0,seen={},seenCount=0,seenBytes=0,pending={},epoch=0,revision=0,owners={},displayed={},displayCount=0,lastId=0,nextPoll=0,slices={},sliceCount=0,sliceExpiry=0}
 rawset(_G,'__fusion_defold_133',F)
 local arrays=setmetatable({},{__mode='k'})
 local function array(t) arrays[t]=true;return t end
 local function quote(s) return '"'..s:gsub('[%z\1-\31\\"]',function(c) local t={['"']='\\"',['\\']='\\\\',['\n']='\\n',['\r']='\\r',['\t']='\\t'};return t[c] or string.format('\\u%04x',c:byte()) end)..'"' end
 local function encode(v,depth)
  depth=depth or 0;if depth>12 then error('bridge json depth') end
  local t=type(v);if t=='string' then return quote(v) elseif t=='number' then return string.format('%.17g',v) elseif t=='boolean' then return v and 'true' or 'false' elseif t=='nil' then return 'null' end
  if t~='table' then error('bridge json type') end
  local out={};if arrays[v] then for i=1,#v do out[#out+1]=encode(v[i],depth+1) end;return '['..table.concat(out,',')..']' end
  for k,x in pairs(v) do if type(k)=='string' then out[#out+1]=quote(k)..':'..encode(x,depth+1) end end;return '{'..table.concat(out,',')..'}'
 end
 local function read(name,limit)
  local f=io.open(F.root..'/'..name,'rb');if not f then return end;local b=f:read(limit+1);f:close();if not b or #b>limit then return end
  local ok,v=pcall(json.decode,b);if ok and type(v)=='table' then return v end
 end
 local function write(name,value)
  local ok,b=pcall(encode,value);if not ok then return false end
  local p=F.root..'/'..name;local f=io.open(p..'.tmp','wb');if not f then return false end;local saved=f:write(b);f:close();if not saved then return false end
  os.remove(p);return os.rename(p..'.tmp',p)~=nil
 end
 F.root=os.getenv('FUSION_DEFOLD_SESSION');F.secret=os.getenv('FUSION_DEFOLD_SECRET')
 if F.root and F.secret and #F.secret==64 and json and json.decode then
  F.enabled=os.getenv('FUSION_DEFOLD_TRANSLATION')=='1'
  local startup=read('startup.json',33554432)
  if startup and startup.secret==F.secret and type(startup.entries)=='table' then
   for s,t in pairs(startup.entries) do if F.count<100000 and type(s)=='string' and type(t)=='string' and #s>0 and #s<=24000 and #t>0 and #t<=48000 then F.cache[s]=t;F.count=F.count+1;F.cacheBytes=F.cacheBytes+#s+#t end end
  end
  F.ready=true;F.hello=write('hello.json',{secret=F.secret,protocol=133,engine='defold'})
 end
-- Preserve the widget's whitespace. Exact keys win, and collisions stay unresolved.
local owners={}
local function register(s)
 local k=s:match('^%s*(.-)%s*$')
 if k~='' then
  if owners[k]==nil then owners[k]=s elseif owners[k]~=s then owners[k]=false end
 end
end
for s in pairs(F.cache) do register(s) end
local function lookup(s)
 if type(s)~='string' then return nil,s end
 if F.cache[s] then return F.cache[s],s end
 local a,k,b=s:match('^(%s*)(.-)(%s*)$')
 local owner=owners[k]
 if owner and F.cache[owner] then return a..F.cache[owner]:match('^%s*(.-)%s*$')..b,owner end
 return nil,s
end
local function field(s)
 if fusionFields and F.ready and F.enabled and not F.cache[s] then
  return fusionFields.render(s,function(key) return F.cache[key] end)
 end
end
local function configureFields(q)
 if fusionFields and q.fieldFormats then fusionFields.configure(q.fieldFormats,q.fieldWords) end
end
 local delivered={}
 local function remember_display(s,t)
  if t and s~=t then delivered[t:match('^%s*(.-)%s*$')]=true end
  return t
 end
 function F.capture(s)
  if type(s)=='string' and delivered[s:match('^%s*(.-)%s*$')] and not lookup(s) then return end
  if type(s)=='string' and s:match('^%s*[A-Za-z]%s*$') then return end
  if F.ready and F.enabled and type(s)=='string' and #s>0 and #s<=24000 and not F.seen[s] and F.seenCount<100000 and F.seenBytes+#s<=16777216 and #F.pending<4096 then F.seen[s]=true;F.seenCount=F.seenCount+1;F.seenBytes=F.seenBytes+#s;F.pending[#F.pending+1]=s end
 end
 function F.translation(s)
  local rendered=field(s);if rendered then return remember_display(s,rendered) end
  local t,key=lookup(s);F.capture(key);if F.ready and F.enabled then if t then if not F.displayed[s] then F.displayed[s]=true;F.displayCount=F.displayCount+1 end;return remember_display(s,t) end end;return s
 end
 F.finishedPages={}
 local raw_sub=string.sub
 local function now() return socket.gettime() end
 local function chars(s) local c={};for ch in s:gmatch('[%z\1-\127\194-\244][\128-\191]*') do c[#c+1]=ch end;return c end
 -- Observe the full source supplied to a reveal operation; never change its
 -- return value. The display can then request one complete sentence instead
 -- of translating each prefix. Ambiguous or old observations are not guessed.
 string.sub=function(s,a,b)
  local result=raw_sub(s,a,b)
  if F.ready and F.enabled and type(s)=='string' and a==1 and b and b>0 and #s>=8 and #s<=6000 and #result>0 and #result<#s and (s:find('%a') or s:find('[\128-\255]')) then
   local t=now();if t>F.sliceExpiry then F.slices={};F.sliceCount=0;F.sliceExpiry=t+0.25 end
   if F.sliceCount<128 then local old=F.slices[result];if old==nil then F.sliceCount=F.sliceCount+1;F.slices[result]=s elseif old~=s then F.slices[result]=false end end
  end
  return result
 end
 local arrival,ordered={},nil
 local function unique_source(prefix)
  if not ordered then
   local keys={};for source in pairs(F.cache) do keys[#keys+1]=source end
   table.sort(keys);ordered={}
   for i,key in ipairs(keys) do
    if not keys[i+1] or raw_sub(keys[i+1],1,#key)~=key then ordered[#ordered+1]=key end
   end
  end
  local lo,hi=1,#ordered+1
  while lo<hi do
   local mid=math.floor((lo+hi)/2)
   if ordered[mid]<prefix then lo=mid+1 else hi=mid end
  end
  local first,second=ordered[lo],ordered[lo+1]
  if not first or raw_sub(first,1,#prefix)~=prefix then return end
  if second and raw_sub(second,1,#prefix)==prefix then return false end
  if first~=prefix then return first end
 end
 local function observe(r,s)
  if r.source~=s or r.epoch~=F.epoch then
   -- Some widgets pad unfinished lines with newlines on *every* frame.
   -- Match only the visible run. Never trim the game value or interior breaks.
   local run=s:match('^%s*(.-)%s*$')
   local growing=r.epoch==F.epoch and r.run and #r.run>0 and #run>=#r.run and raw_sub(run,1,#r.run)==r.run
   r.run=run
   r.epoch=F.epoch
   if not growing then r.openRevision=F.revision;r.hold=nil;r.full=nil;r.opening=nil;r.finished=nil;r.counted=nil end
   r.source=s;r.growing=growing;r.due=now()+0.2;r.dirty=true
  end
  local full
  if now()<=F.sliceExpiry then full=F.slices[s] end
  -- A prefix in the startup map is only a hint. Hold the first glyph until
  -- we see growth; a cache neighbour alone is not a display identity.
  local candidate
  local run=r.run or s
  if r.full and raw_sub(r.full,1,#run)~=run and raw_sub(r.full,1,#s)~=s then r.full=nil;r.opening=nil end
  if full==nil and not r.full and #run>0 then candidate=unique_source(run) end
  if full==nil and r.growing and not r.full then full=candidate end
  r.possiblePrefix=candidate~=nil
  r.ambiguous=full==false
  if type(full)=='string' and r.full~=full then
   r.full=full
   -- Latch once, including a miss. A late cache fill cannot change a partial page.
   local value,key=lookup(full);r.opening=(arrival[key] or 0)<=r.openRevision and value or nil
  end
 end
 local function display(r,initial)
  local s=r.source
  if not F.enabled then r.dirty=false;r.hold=nil;return s end
  -- Short common prefixes must never flash the source or pick a sibling.
  -- A standalone control recovers at the end of the normal settle period.
  if not r.full and (r.ambiguous or r.possiblePrefix) and not lookup(s) and now()<r.due then return '' end
  if r.full then
   local _,key=lookup(r.full);F.capture(key);r.dirty=false
   if s~=r.full and r.run~=r.full then
    if not r.opening then
     if now()<r.due then r.dirty=true;return '' end
     return s
    end
    local target=chars(r.opening)
    local count=math.max(1,math.floor(#target*#chars(r.run or s)/math.max(1,#chars(r.full))))
    return table.concat(target,'',1,math.min(#target,count))
   end
   local at=now();local first=r.finished==nil
   if first then r.finished=at end
   local target=remember_display(r.full,r.opening or F.translation(r.full))
   if s~=r.full then
    if target==r.full then return s end
    local leading,ending=s:match('^(%s*).-(%s*)$')
    target=leading..target..ending
   end
   if first and #F.finishedPages<512 then F.finishedPages[#F.finishedPages+1]={result='observedFinish',text=r.full,ready=target~=s} end
   if target~=s and not r.counted then
    r.counted=true
    if #F.finishedPages<512 then F.finishedPages[#F.finishedPages+1]={result=first and 'readyAtFinish' or 'late',ms=math.floor((at-r.finished)*1000),text=r.full} end
   end
   return target
  end
  if s:match('^%s*[A-Za-z]%s*$') then return s end
  -- A complete cached menu/message must not acquire a new debounce delay.
  -- Growing unknown prefixes keep the last Chinese result until stable; the
  -- observed-full-source path above always takes precedence over prefix caches.
  if not r.growing and (lookup(s) or field(s)) then local t=F.translation(s);r.dirty=false;r.hold=t;return t end
  if r.growing and not lookup(s) and now()<r.due and unique_source(r.run or s)~=nil then return '' end
  if not initial and now()<(r.due or 0) and not lookup(s) then return s end
  r.dirty=false
  local t=F.translation(s);if t~=s then r.hold=t;return t end
  return s
 end
 local function fit(n,s,r)
  if not F.enabled or s==r.source or not gui.get_size then return s end
  local ok,value=pcall(function()
   local box=gui.get_size(n);if box.x<=0 then return s end
   local font=gui.get_font(n);local leading=gui.get_leading and gui.get_leading(n) or 1;local tracking=gui.get_tracking and gui.get_tracking(n) or 0
   local measure,api
   if resource and resource.get_text_metrics and gui.get_font_resource then
    font=gui.get_font_resource(font);api='resource'
    measure=function(text) return resource.get_text_metrics(font,text,{line_break=false,leading=leading,tracking=tracking}) end
   elseif gui.get_text_metrics then
    api='gui-legacy'
    -- Old engines use positional arguments and a GUI font id, not a resource
    -- hash or the new options table. No temporary text is written to the node.
    measure=function(text) return gui.get_text_metrics(font,text,1000000,false,leading,tracking) end
   else F.layoutApi='unavailable';return s end
   F.layoutApi=api
   local body=s

   local stamp=body..'|'..tostring(font)..'|'..box.x..'|'..box.y..'|'..leading..'|'..tracking..'|'..api..'|'..(F.fontRevision or 0)
   if r.layoutKey==stamp then return r.layout end
   local out,line={},''
   local units=chars(body)
   if #units>6000 then return s end
   local i=1
   while i<=#units do
    local ch=units[i]
    if ch=='\n' then out[#out+1]=line;line=''
    elseif ch~='\r' then
     -- Keep key names and short words on one line when they fit by themselves.
     if ch:match('^[%w_]$') and (i==1 or not units[i-1]:match('^[%w_]$')) then
      local last=i
      while last<#units and units[last+1]:match('^[%w_]$') do last=last+1 end
      if last>i then
       local word=table.concat(units,'',i,last)
       if measure(word).width<=box.x then ch=word;i=last end
      end
     end
     if #line>0 and measure(line..ch).width>box.x then out[#out+1]=line;line='' end
     line=line..ch
    end
    i=i+1
   end
   out[#out+1]=line;r.layoutKey=stamp;r.layout=table.concat(out,'\n')
   -- The game may read the fitted string back from its GUI node.
   -- Remember only exact reflows of known translations, never unknown game text.
   if r.layout~=body and delivered[body:match('^%s*(.-)%s*$')] then remember_display(body,r.layout) end
   return r.layout
  end)
  if not ok then F.layoutFailures=(F.layoutFailures or 0)+1;F.layoutError=tostring(value):sub(1,160) end
  return ok and value or s
 end
 local get_text=gui and gui.get_text;local set_text=gui and gui.set_text
 -- Release builds omit reverse hash names. tostring(url) then gives identical
 -- <unknown> labels for different scenes, so ownership must use the hashes.
 local function url_key(u) return hash_to_hex(u.socket)..':'..hash_to_hex(u.path)..':'..hash_to_hex(u.fragment) end
 local function owner()
  local ok,u=pcall(msg.url);if not ok then return nil end;local key=url_key(u);local o=F.owners[key]
  if not o then if F.ownerCount and F.ownerCount>=256 then return end;o={nodes={},labels={},count=0,labelCount=0};F.owners[key]=o;F.ownerCount=(F.ownerCount or 0)+1 end;return o,key
 end
 local function remember(n,s)
  local o=owner();if not o then return end;local r=o.nodes[n]
  if not r then if o.count>=2048 then return end;r={};o.nodes[n]=r;o.count=o.count+1 end;observe(r,s);r.revision=F.revision;return r
 end
 if get_text and set_text then
  gui.set_text=function(n,s)
   if F.rolePainting or F.roleNative then return set_text(n,s) end
   if type(s)~='string' then return set_text(n,s) end
   local r=remember(n,s);local t=r and fit(n,display(r,false),r) or s;if r then r.last=t end;return set_text(n,t)
  end
  gui.get_text=function(n)
   local o=owner();local r=o and o.nodes[n];local actual=get_text(n)
   if r and actual==r.last then return r.source end;return actual
  end
  local create=gui.new_text_node
  if create then gui.new_text_node=function(p,s) local n=create(p,s);if type(s)=='string' then gui.set_text(n,s) end;return n end end
  local delete=gui.delete_node
  if delete then gui.delete_node=function(n) local o=owner();if o and o.nodes[n] then o.nodes[n]=nil;o.count=o.count-1 end;return delete(n) end end
  for _,name in ipairs({'clone_node','clone'}) do local clone=gui[name]
   if clone then gui[name]=function(n,...) local copy=clone(n,...);if F.rolePainting then return copy end;local o=owner();local r=o and o.nodes[n];if r then gui.set_text(copy,r.source) end;return copy end end
  end
  local tree=gui.clone_tree
  if tree then gui.clone_tree=function(n,...)
   local copies=tree(n,...);local o=owner();local source={}
   if o and type(copies)=='table' then for old,r in pairs(o.nodes) do local ok,id=pcall(gui.get_id,old);if ok and copies[id] then source[copies[id]]=r.source end end;for copy,s in pairs(source) do gui.set_text(copy,s) end end
   return copies
  end end
  -- Games commonly resize or change a text font after setting its value.
  -- Invalidate only our layout; keep their geometry, scale and input unchanged.
  for _,name in ipairs({'set_size','set_font','set_leading','set_tracking','set_line_break'}) do
   local original=gui[name]
   if original then gui[name]=function(n,...)
    local result=original(n,...);local o=owner();local r=o and o.nodes[n]
    if r then r.layoutKey=nil;r.dirty=true;r.due=0;r.revision=-1 end
    return result
   end end
  end
 end
 local label_set=label and label.set_text
 local label_get=label and label.get_text
 if label_set then label.set_text=function(url,s)
  if type(s)~='string' then return label_set(url,s) end
  local o=owner();local ok,resolved=pcall(msg.url,url);local t=s
  if o and ok then local key=url_key(resolved);if o.labels[key] or o.labelCount<2048 then if not o.labels[key] then o.labelCount=o.labelCount+1;o.labels[key]={url=resolved} end;local r=o.labels[key];observe(r,s);t=display(r,false);r.last=t;r.revision=F.revision end end
  return label_set(url,t)
 end end
 if label_get then label.get_text=function(url)
  local actual=label_get(url);local o=owner();local ok,resolved=pcall(msg.url,url);local r=o and ok and o.labels[url_key(resolved)]
  return r and actual==r.last and r.source or actual
 end end
 -- Modern font maps are prepared in a session-owned archive before launch.
 -- Defold 1.9.8 resource.set(fontc) supplies a null native filename and crashes.
 -- Never mutate its shared glyph bank before rejecting an unsafe live request.
 local function font_state()
  local restart=os.getenv('FUSION_DEFOLD_FONT_RESTART')=='1'
  local active=os.getenv('FUSION_DEFOLD_FONT_APPLIED')=='1'
  return {independent=true,restartRequired=restart,customFontSupported=not restart,
   startupFontSupported=true,startupFontApplied=active,customFontActive=active or F.fontFiles~=nil,
   customFontFailed=os.getenv('FUSION_DEFOLD_FONT_FAILED')=='1',
   fontHash=os.getenv('FUSION_DEFOLD_FONT_HASH') or '',mode=(active or F.fontFiles) and 'custom' or 'default'}
 end
 local function font_preferences(q)
  local retained='The running engine could not load the selected font. The previous preference was retained.'
  local function reject(reason) return {accepted=false,independent=true,fontError=reason or retained} end
  if q.mode~='custom' and q.mode~='default' then return reject('Invalid font preference mode.') end
  if q.expires and os.time()>q.expires then return reject(retained) end
  local modern=os.getenv('FUSION_DEFOLD_FONT_RESTART')=='1'
  if type(q.entries)=='table' then for _,e in ipairs(q.entries) do if type(e)=='table' and (e.kind=='bank' or e.bank~=nil) then modern=true end end end
  if modern then local state=font_state();state.accepted=false;state.restartRequired=true;state.customFontSupported=false;return state end
  if q.mode=='default' and not F.fontFiles and not F.fontUncertain then return {accepted=true,independent=true,mode='default',updated=0} end
  if q.mode=='custom' and F.fontUncertain then return reject('Game font restoration could not be confirmed. Normal translation remains available.') end
  if type(q.entries)~='table' or #q.entries>32 then return reject(retained) end
  if #q.entries==0 then
   return reject(retained)
  end
  if not resource or not resource.set or not buffer or not buffer.create or not buffer.get_stream then
   return reject('This engine font interface is unavailable. The previous font and translations were retained.')
  end
  local total=0;local prepared={};local paths={}
  local function load(name)
   if type(name)~='string' or #name~=75 or not name:match('^font%-%x+%.fontc$') then error('font path') end
   local f=io.open(F.root..'/'..name,'rb');if not f then error('font missing') end
   local bytes=f:read(33554433);f:close()
   if not bytes or #bytes<1 then error('font empty') end
   total=total+#bytes;if #bytes>33554432 or total>67108864 then error('font transfer limit') end
   local data=buffer.create(#bytes,{{name=hash('data'),type=buffer.VALUE_TYPE_UINT8,count=1}})
   local stream=buffer.get_stream(data,hash('data'));for i=1,#bytes do stream[i]=bytes:byte(i) end
   return data,#bytes
  end
  local valid=pcall(function()
   for _,e in ipairs(q.entries) do
    local kind=e.kind or 'font'
    if type(e)~='table' or kind~='font' or type(e.resource)~='string' or #e.resource>512 or not e.resource:match('^/.+%.fontc$') or e.resource:find('..',1,true) or e.resource:find('\\',1,true) or paths[e.resource] then error('font resource') end
    paths[e.resource]=true
    local previous=F.fontFiles and F.fontFiles[e.resource] or e.baseline
    local old=load(previous);local next_data,size=load(e.file)
    if size~=e.bytes then error('font size') end
    prepared[#prepared+1]={path=e.resource,previous=old,next=next_data,file=e.file,kind=kind,bank=e.bank}
   end
  end)
  if not valid or (q.expires and os.time()>q.expires) then return reject(retained) end
  local changed={}
  for _,p in ipairs(prepared) do
   local ok,reason=pcall(resource.set,p.path,p.next)
   if not ok then
    local absent=type(reason)=='string' and reason:find('The resource was not found (',1,true)
    -- An unsuccessful recreation can still have touched its resource. Restore
    -- that entry too, except when the engine proves it was never loaded.
    if not absent then changed[#changed+1]=p end
    local restored=true
    for i=#changed,1,-1 do if not pcall(resource.set,changed[i].path,changed[i].previous) then restored=false end end
    F.fontRevision=(F.fontRevision or 0)+1;F.revision=F.revision+1
    if not restored then F.fontUncertain=true;return reject('Game font restoration could not be confirmed. Normal translation remains available.') end
    return reject(absent and 'The current scene has not loaded every required font. The previous fonts were retained.' or retained)
   end
   changed[#changed+1]=p
  end
  local files={};for _,p in ipairs(prepared) do files[p.path]=p.file end;F.fontFiles=q.mode=='custom' and files or nil;F.fontUncertain=false
  F.fontRevision=(F.fontRevision or 0)+1;F.revision=F.revision+1
  return {accepted=true,independent=true,mode=q.mode,updated=#prepared,fontRevision=F.fontRevision}
 end
 function F.poll()
  if not F.ready then return end;local now=socket.gettime();if now<F.nextPoll then return end;F.nextPoll=now+0.05
  local intent=read('restore-intent.json',2048)
  if intent and intent.secret==F.secret and type(intent.token)=='string' and intent.token~=F.lastRestore then
   F.lastRestore=intent.token;F.waitingForDisable=true;F.roleReset();F.characterRuntime=false;F.enabled=false;F.epoch=F.epoch+1;F.revision=F.revision+1
  end
  local stopped=read('stop.json',1024);if stopped and stopped.secret==F.secret then F.enabled=false;F.ready=false;F.revision=F.revision+1;return end
  if not F.hello then F.hello=write('hello.json',{secret=F.secret,protocol=133,engine='defold'});return end
  if F.reply then if write('response-'..F.reply.id..'.json',F.reply) then F.lastId=F.reply.id;F.reply=nil end;return end
  local q=read('request.json',262144);if not q or q.secret~=F.secret or type(q.id)~='number' or q.id<=F.lastId then return end
  local result={epoch=F.epoch};local ok=true
  if F.waitingForDisable and (q.op=='translationPrepare' or q.op=='translationEnable' or q.op=='translationApply') then result={epoch=F.epoch,enabled=false,stale=true,reason="restorePending"}
  elseif q.op=='fontState' then result=font_state()
  elseif q.op=='fontPreferences' then result=font_preferences(q)
  elseif q.op=='translationPrepare' then
   F.roleReset();F.characterRuntime=q.characterRuntimeContract=='fusion-character-runtime-1'
   delivered={};F.epoch=F.epoch+1;if not q.preserveStartup then F.cache={};owners={};arrival={};ordered=nil;F.count=0;F.cacheBytes=0;F.enabled=false end;F.seen={};F.seenCount=0;F.seenBytes=0;F.pending={};F.revision=F.revision+1;result={epoch=F.epoch}
   if fusionFields then fusionFields.configure({},{});result.fieldFormats=true;result.numericFieldsOnly=true end
   if F.characterRuntime then result.characterRuntimeContract='fusion-character-runtime-1' end
  elseif q.op=='translationEnable' then configureFields(q);F.enabled=true;F.revision=F.revision+1
  elseif q.op=='translationDisable' then F.waitingForDisable=false;F.roleReset();F.characterRuntime=false;F.enabled=false;F.epoch=F.epoch+1;F.revision=F.revision+1;result={epoch=F.epoch}
  elseif q.op=='translationApply' then
   local n=0;if q.epoch~=F.epoch then result={epoch=F.epoch,stale=true,stored=0,reason="epochMismatch"}
   else if type(q.entries)=='table' then for i=1,math.min(128,#q.entries) do local e=q.entries[i];if type(e)=='table' and type(e.source)=='string' and type(e.text)=='string' and #e.source>0 and #e.source<=24000 and #e.text>0 and #e.text<=48000 and (F.cache[e.source] or F.count<100000) then local old=F.cache[e.source];local cost=#e.text+(old and -#old or #e.source);if F.cacheBytes+cost<=67108864 then if not old then F.count=F.count+1;arrival[e.source]=F.revision+1;ordered=nil end;F.cacheBytes=F.cacheBytes+cost;F.cache[e.source]=e.text;register(e.source);n=n+1 end end end end;F.revision=F.revision+1;result={epoch=F.epoch,stored=n} end
  elseif q.op=='translationPoll' then configureFields(q)
   local texts={};for i=1,math.min(128,#F.pending) do texts[#texts+1]=table.remove(F.pending,1) end
   result={epoch=F.epoch,texts=array(texts),ahead=array({}),displaySources=F.displayCount,nativePreprocessorHits=F.displayCount}
   result.revealReport={pages=array(F.finishedPages)};F.finishedPages={}
   result=F.rolePoll(q,result)
  elseif q.op=='translationState' then result={epoch=F.epoch,enabled=F.enabled,entries=F.count,displaySources=F.displayCount,ownerCount=F.ownerCount or 0,refreshError=F.refreshError,layoutApi=F.layoutApi,layoutFailures=F.layoutFailures or 0,layoutError=F.layoutError,revision=F.revision,pending=#F.pending}
  else ok=false end
  F.reply={id=q.id,secret=F.secret,ok=ok,result=result,reason=not ok and "unsupportedOperation" or nil};if write('response-'..q.id..'.json',F.reply) then F.lastId=q.id;F.reply=nil end
 end
 function F.refresh(ids,initial)
  local o=owner();if not o then return end
  if initial and get_text then for i=1,#ids do local ok,n=pcall(gui.get_node,ids[i]);if ok then local good,s=pcall(gui.get_text,n);if good and type(s)=='string' then gui.set_text(n,s) end end end end
  local count=0
  for n,r in pairs(o.nodes) do
   if (initial or r.revision~=F.revision or r.dirty and now()>=(r.due or 0)) and count<32 then
    count=count+1;local good,actual=pcall(get_text,n)
    if not good then F.refreshError=tostring(actual);o.nodes[n]=nil;o.count=o.count-1
    else if actual~=r.last then observe(r,actual) end;local t=fit(n,display(r,initial),r);if actual~=t then local set=pcall(set_text,n,t);if set then r.last=t end else r.last=t end;r.revision=F.revision end
   end
  end
  for key,r in pairs(o.labels) do if (initial or r.revision~=F.revision or r.dirty and now()>=(r.due or 0)) and count<32 then
   count=count+1;local good,actual=true,r.last;if label_get then good,actual=pcall(label_get,r.url) end
   if not good then o.labels[key]=nil;o.labelCount=o.labelCount-1
   else if actual~=r.last then observe(r,actual) end;local t=display(r,initial);if actual~=t then local set=pcall(label_set,r.url,t);if set then r.last=t end else r.last=t end;r.revision=F.revision end
  end end
 end
-- MatchaNovel's say message carries the native speaker token. Its official
 -- typewriter keeps full original text and owned GUI nodes in one current
 -- record. Project only a completed native record; never change story state.
 local role_contract='fusion-character-runtime-1'
 local role_serial=0
 local role_facts={}
 local role_fact_count=0
 local role_retired={}
 local matcha
 local function role_current()
  if not matcha or not debug or type(debug.getupvalue)~='function' then return end
  local ok,name,value=pcall(debug.getupvalue,matcha.module.get_state,1)
  if not ok or type(value)~='table' or value.node==nil or value.parent==nil or type(value.letter_nodes)~='table' or type(value.scale)~='number' or type(value.state)~='string' then return end
  return value
 end
 local function role_release(r)
  r=r or F.matchaRole;if not r or not r.owned then return true end
  local _,key=owner();if key~=r.owner then return false end
  F.rolePainting=true
  local ok=pcall(function()
   if gui.get_alpha(r.parent)==0 then gui.set_alpha(r.parent,r.alpha) end
   gui.delete_node(r.owned)
  end)
  F.rolePainting=false
  if ok then r.owned=nil;r.shown=nil end
  return ok
 end
 local function role_clear()
  local r=F.matchaRole
  if r and not role_release(r) then r.retired=true;role_retired[#role_retired+1]=r end
  F.matchaRole=nil
 end
 local function role_hook()
  if matcha then return true end
  local tw=package.loaded['matchanovel.defold_gui.typewriter']
  if type(tw)~='table' or not debug or not debug.getupvalue then return false end
  for _,n in ipairs({'start','set_instant_text','hide_instant_text','get_state','clear','init','new','change_typewriter'}) do if type(tw[n])~='function' then return false end end
  matcha={module=tw}
  local start=tw.start
  tw.start=function(text,...)
   role_clear()
   F.roleNative=F.characterRuntime and F.matchaPending~=nil
   local ok,result=pcall(start,text,...)
   F.roleNative=false
   if not ok then error(result) end
   local _,key=owner();local pending=F.matchaPending;local current=role_current()
   if F.characterRuntime and #role_retired<32 and current and current.text==text and pending and pending.owner==key and pending.source==text then
    local good,node=pcall(gui.get_node,'text')
    if good and current.node==node then
     role_serial=role_serial+1
     F.matchaRole={owner=key,current=current,source=text,characterId=pending.characterId,displayName=pending.name,requestId='dm'..role_serial,
      evidence=role_facts[pending.characterId] or {},deadline=now()+3}
     if #text<=600 and (role_facts[pending.characterId] or role_fact_count<256) then
      local facts={};for _,s in ipairs(F.matchaRole.evidence) do facts[#facts+1]=s end
      if facts[#facts]~=text then facts[#facts+1]=text;if #facts>3 then table.remove(facts,1) end end
      if not role_facts[pending.characterId] then role_fact_count=role_fact_count+1 end
      role_facts[pending.characterId]=facts
     end
    end
   end
   return result
  end
  -- Native history/skip/clear operations take ownership immediately.
  for _,n in ipairs({'set_instant_text','hide_instant_text','clear','init','new','change_typewriter'}) do local original=tw[n];tw[n]=function(...) role_clear();return original(...) end end
  return true
 end
 local function role_valid(r)
  return r and not r.retired and r.current.text==r.source and r.current.state=='waiting'
 end
 local function role_refresh()
  for i=#role_retired,1,-1 do if role_release(role_retired[i]) then table.remove(role_retired,i) end end
  local r=F.matchaRole;if not r then return end
  local _,key=owner();if key~=r.owner then return end
  if not role_valid(r) or not F.characterRuntime or not F.enabled then role_release(r);return end
  local text=r.text or F.cache[r.source]
  if not text and (r.fallback or now()>r.deadline) then F.capture(r.source) end
  if not text or text==r.source then role_release(r);return end
  F.rolePainting=true
  local ok,reason=pcall(function()
   local c=r.current
   if not r.owned then
    r.parent=c.parent;r.alpha=gui.get_alpha(c.parent)
    local n=(gui.clone_node or gui.clone)(c.node);r.owned=n
    gui.set_parent(n,c.node);gui.set_position(n,vmath.vector3(0,0,0))
    gui.set_alpha(n,1);gui.set_line_break(n,true)
   end
   gui.set_scale(r.owned,vmath.vector3(c.scale,c.scale,1))
   gui.set_size(r.owned,gui.get_size(c.node)/c.scale)
   -- The typewriter may set color/font/spacing after a scene resize.
   gui.set_font(r.owned,gui.get_font(c.node))
   gui.set_color(r.owned,gui.get_color(c.node))
   if gui.get_tracking and gui.set_tracking then gui.set_tracking(r.owned,gui.get_tracking(c.node)) end
   if gui.get_leading and gui.set_leading then gui.set_leading(r.owned,gui.get_leading(c.node)) end
   set_text(r.owned,text);r.shown=text
   gui.set_alpha(r.parent,0)
  end)
  F.rolePainting=false
  if not ok then role_release(r);r.fallback=true;F.roleError=tostring(reason):sub(1,240) end
 end
 local function role_poll(q,result)
  if not F.characterRuntime then return result end
  local r=F.matchaRole;local accepted={}
  if role_valid(r) then
   if q.characterRuntimeContract==role_contract and type(q.characterResults)=='table' then
    for i=1,math.min(16,#q.characterResults) do local a=q.characterResults[i]
     if type(a)=='table' and a.requestId==r.requestId and a.source==r.source and a.characterId==r.characterId then
      local good=true
      if a.pending==true then r.deadline=now()+3
      elseif a.fallback==true then r.text=nil;r.fallback=true
      elseif type(a.text)=='string' and #a.text>0 and #a.text<=48000 and not a.text:find('%z') then r.text=a.text;r.fallback=false
      else good=false end
      if good then accepted[#accepted+1]=r.requestId end
     end
    end
   end
   result.characterRequests=array({{requestId=r.requestId,source=r.source,characterId=r.characterId,displayName=r.displayName,evidence=array(r.evidence)}})
  end
  result.characterRuntimeContract=role_contract
  result.characterRequests=result.characterRequests or array({})
  result.characterAccepted=array(accepted)
  return result
 end
 F.roleClear=role_clear
 F.roleReset=function() role_clear();role_facts={};role_fact_count=0 end
 F.rolePoll=role_poll


 function F.wrap(env,ids,isgui,path)
  local init=env.init;env.init=function(self) if init then init(self) end;F.poll();F.refresh(isgui and ids or {},isgui) end
  local update=env.update;env.update=function(self,dt) if update then update(self,dt) end;F.poll();F.refresh({},false);role_refresh() end
  local final=env.final;env.final=function(self) local ok,u=pcall(msg.url);if ok then local key=url_key(u);if F.owners[key] then F.owners[key]=nil;F.ownerCount=F.ownerCount-1 end end;if final then final(self) end end
  local ismatcha=isgui and (path=='/matchanovel/defold_gui/textbox.gui_scriptc' or path=='matchanovel/defold_gui/textbox.gui_scriptc')
  if ismatcha then role_hook() end
  local on_message=env.on_message;env.on_message=function(self,id,message,sender)
   F.matchaPending=nil
   if ismatcha and F.characterRuntime and id==hash('say') and type(message)=='table' and role_hook() then
    local _,key=owner();local name=message.name;local source=message.text
    if type(name)=='string' and #name>0 and #name<=64 and not name:find('[%z\1-\31]') and type(source)=='string' and #source>0 and #source<=6000 and not source:find('%z') then
     F.matchaPending={owner=key,name=name,source=source,characterId='matcha:'..name:gsub('.',function(c)return string.format('%02x',string.byte(c))end)}
    end
   end
   if on_message then on_message(self,id,message,sender) end
   F.matchaPending=nil
   if isgui and id==hash('layout_changed') then F.refresh(ids,true) end
  end
 end
end
return F
