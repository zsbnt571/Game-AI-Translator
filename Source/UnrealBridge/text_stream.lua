-- Complete-source lookup for an OBSERVED growing text control. This index
-- prepares display text only; it never infers a localization namespace/key.
local M={}
local function plain(s)return type(s)=='string'and not s:find('[<>{}\\]')and not s:gsub('[\r\n\t]',''):find('%c')end
local function take(s,n)local at=utf8.offset(s,n+1);return at and s:sub(1,at-1)or s end
local function normalized(s)return (s:gsub('\r\n','\n'))end
local function cached(s,cache)
 local value=cache(s);if value then return value end
 local line=normalized(s);if line~=s then value=cache(line);if value then return value end end
 if line:find('\n',1,true)then return cache((line:gsub('\n','\r\n')))end
end
function M.new()
 local known,complete,sorted={},{},nil;local count=0;local self={}
 function self.add(source,authoritative)
  -- A live observation may be a growing fragment. It is not a complete
  -- sentence candidate: longer fragments otherwise make a known full source
  -- ambiguous, or fill its prefix bucket before that full source arrives.
  if authoritative==false then return end
  if not plain(source)then return end
  local size=utf8.len(source);if not size or size<1 or size>6000 then return end
  local match=normalized(source)
  if count>=100000 and not known[match]then return end
  if authoritative~='cache' and not complete[match] then complete[match]=true;sorted=nil end
  if known[match]then return end
  known[match]=source;count=count+1
  sorted=nil
 end
 local function lower(source)
  if not sorted then
   local all={};for candidate in pairs(known)do all[#all+1]=candidate end
   table.sort(all);sorted={}
   for i,key in ipairs(all)do
    local nextKey=all[i+1]
    if complete[key] or not nextKey or nextKey:sub(1,#key)~=key then sorted[#sorted+1]=key end
   end
  end
  local lo,hi=1,#sorted+1
  while lo<hi do
   local mid=math.floor((lo+hi)/2)
   if sorted[mid]<source then lo=mid+1 else hi=mid end
  end
  return sorted[lo],sorted[lo+1],lo
 end
 -- True only when at least one longer complete line already has a
 -- translation. This is evidence to wait, never to guess a continuation.
 function self.hasContinuation(source,cache)
  if not plain(source) or source=='' or not utf8.len(source) then return false end
  local key=normalized(source);local _,_,at=lower(key)
  for i=at,math.min(at+63,#sorted) do
   local s=sorted[i];if s:sub(1,#key)~=key then break end
   if s~=key and cached(known[s],cache) then return true end
  end
  return false
 end
 function self.resolve(source)
  if not plain(source)or source=='' or not utf8.len(source)then return end
  source=normalized(source)
  local first,second=lower(source)
  if first and first~=source and first:sub(1,#source)==source and not(second and second:sub(1,#source)==source)then return known[first]end
 end
 function self.lookup(source,streaming,cache)
  local key=type(source)=='string'and normalized(source)
  local canonical=key and known[key]
  if not streaming and key and utf8.len(key)==1 then
   local first,second=lower(key)
   streaming=first and first:sub(1,#key)==key and (first~=key or second and second:sub(1,#key)==key)
  end
  if streaming and key then
   local first,second=lower(key)
   if first and first:sub(1,#key)==key and second and second:sub(1,#key)==key then return nil,nil,true,true end
   if first~=key then canonical=nil end
  end
  if canonical then return cached(source,cache)or cached(canonical,cache),canonical end
  if not streaming then return cached(source,cache)end
  local full=self.resolve(source)
  if not full then return nil,nil,true end
  local translated=cached(full,cache)
  if type(translated)~='string'or not plain(translated)then return nil,full,true end
  local sourceSize,fullSize,outSize=utf8.len(normalized(source)),utf8.len(normalized(full)),utf8.len(translated)
  if not sourceSize or not fullSize or not outSize or outSize==0 then return nil,full,true end
  return take(translated,math.max(1,math.min(outSize,math.floor(outSize*sourceSize/fullSize)))),full,true
 end
 return self
end
return M
