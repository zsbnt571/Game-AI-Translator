-- Format only complete strings delivered by a live widget. Exact translations take precedence.
local M={}
function M.new()
 local buckets,words={},{}
 local self={}
 function self.configure(rows,dictionary)
  buckets={};words=type(dictionary)=='table' and dictionary or {}
  if type(rows)~='table' then return end
  for i=1,math.min(#rows,2048) do
   local r=rows[i]
   if type(r)=='table' and type(r.Parts)=='table' and type(r.Slots)=='table' and type(r.Target)=='table'
    and #r.Slots>=1 and #r.Slots<=6 and #r.Parts==#r.Slots+1 then
    local good=true
    for _,part in ipairs(r.Parts) do if type(part)~='string' then good=false end end
    for _,piece in ipairs(r.Target) do
     if type(piece)~='string' and (type(piece)~='number' or piece%1~=0 or piece<0 or piece>=#r.Slots) then good=false end
    end
    if good then local key=r.Parts[1]:sub(1,3);buckets[key]=buckets[key] or {};table.insert(buckets[key],r) end
   end
  end
 end
 function self.render(source,read)
  if type(source)~='string' or #source>480 then return end
  local answer,rank=nil,-1
  for size=0,math.min(#source,3) do
   for _,r in ipairs(buckets[source:sub(1,size)] or {}) do
    local p=r.Authored and 1 or 0
    if p>=rank and source~=r.Owner and source:sub(1,#r.Parts[1])==r.Parts[1] then
     local at=#r.Parts[1]+1;local values={}
     for i,slot in ipairs(r.Slots) do
      local sep=r.Parts[i+1];local stop
      if i==#r.Slots then stop=#source-#sep+1 else stop=source:find(sep,at,true) end
      if not stop or stop<=at or stop-at>128 or source:sub(stop,stop+#sep-1)~=sep then break end
      local v=source:sub(at,stop-1)
      if not (v:match('^[-+]?%d+$') or v:match('^[-+]?%d+%.%d+$')) then
       if slot=='%d' then break end
       local t=read(v) or words[v];if type(t)~='string' or #t==0 or t==v then break end
       v=t
      end
      values[i]=v;at=stop+#sep
     end
     if #values==#r.Slots and at==#source+1 then
      if type(r.Category)=='string' then return end
      if r.Parts[#r.Parts]=='' then
       local last,uses=nil,0
       for _,piece in ipairs(r.Target) do
        if piece~='' then last=piece end
        if piece==#values-1 then uses=uses+1 end
       end
       if last~=#values-1 or uses~=1 then return end
      end
      local pieces={}
      for i,piece in ipairs(r.Target) do pieces[i]=type(piece)=='number' and values[piece+1] or piece end
      local text=table.concat(pieces)
      if p==rank and answer~=text then return end
      answer,rank=text,p
     end
    end
   end
  end
  return answer
 end
 return self
end
return M
