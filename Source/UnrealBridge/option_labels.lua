-- Localize UComboBoxString's selected face while leaving the original control,
-- option strings and selection delegate in charge of input and game settings.
local M={}
local function valid(x) return x and x:IsValid() end
local function path(x) return x:GetFullName():match('%s(.+)$') end
local function same(a,b) return valid(a) and valid(b) and a:GetAddress()==b:GetAddress() end
local function margin(m) return {Left=m.Left,Top=m.Top,Right=m.Right,Bottom=m.Bottom} end
local function slotStyle(slot)
 return {h=slot.HorizontalAlignment,v=slot.VerticalAlignment,padding=margin(slot.Padding)}
end
local function applySlot(slot,style)
 slot:SetHorizontalAlignment(style.h);slot:SetVerticalAlignment(style.v);slot:SetPadding(style.padding)
end
local function geometry(src,dst)
 dst:SetAnchors(src:GetAnchors());dst:SetOffsets(src:GetOffsets());dst:SetAlignment(src:GetAlignment())
 dst:SetZOrder(src:GetZOrder()+1)
end
function M.new(options)
 local self={};local owners={};local count=0
 local stats={applied=0,restored=0,released=0,errors=0}
 local clock=options.clock or os.time
 local resolve=options.resolve or StaticFindObject
 local makeText=options.makeText or FText
 local function make(class,outer)
  if options.make then return options.make(class,outer) end
  local game=resolve('/Script/Engine.Default__GameplayStatics')
  local obj=game:SpawnObject(resolve('/Script/UMG.'..class),outer)
  assert(valid(obj),'UMG option label unavailable');return obj
 end
 local function allowedParent(b)
  local binding=b.OnGenerateWidgetEvent
  if type(binding)=='table' and valid(binding.Object) then return end
  local parent=b:GetParent()
  if not valid(parent) then return end
  if parent:IsA('/Script/UMG.CanvasPanel') and not b.Slot:GetAutoSize() then return parent,'canvas' end
  if not parent:IsA('/Script/UMG.ContentWidget') or not same(parent:GetContent(),b) then return end
  local ok,style=pcall(slotStyle,b.Slot)
  if ok and type(style.h)=='number' and type(style.v)=='number' then return parent,'content',style end
 end
 local function forget(key)
  if owners[key] then owners[key]=nil;count=count-1 end
 end
 local function release(key,r)
  local panel=resolve(r.panel);local parent=resolve(r.parent);local b=resolve(key)
  if not valid(panel) or panel:GetAddress()~=r.panelId then forget(key);stats.released=stats.released+1;return end
  if r.kind=='content' and valid(parent) and same(parent:GetContent(),panel) and valid(b)
   and b:GetAddress()==r.controlId and (same(b:GetParent(),panel) or not valid(b:GetParent())) then
   local slot=parent:SetContent(b)
   assert(valid(slot) and same(parent:GetContent(),b),'Could not restore original option control')
   applySlot(slot,r.style)
  elseif same(panel:GetParent(),parent) then
   -- A changed child belongs to the game. Remove only our own visual layer.
   if r.kind=='canvas' or panel:GetChildrenCount()==0 then panel:RemoveFromParent()
   else local border=resolve(r.border);if valid(border) and same(border:GetParent(),panel) then border:RemoveFromParent() end end
  end
  forget(key);stats.restored=stats.restored+1
 end
 local function attach(key,b,parent,kind,style,source,text)
  local outer=b:GetOuter()
  local panel=make('Overlay',outer);local border=make('Border',panel);local label=make('TextBlock',panel)
  label:SetText(makeText(text))
  pcall(function()label:SetFont(b.Font)end)
  pcall(function()label:SetColorAndOpacity(b.ForegroundColor)end)
  border:SetBrush(b.WidgetStyle.ComboButtonStyle.ButtonStyle.Normal)
  border:SetPadding({Left=3,Top=0,Right=0,Bottom=0});border:SetVerticalAlignment(2)
  border:SetContent(label);border:SetVisibility(3) -- HitTestInvisible, including children
  panel:SetVisibility(kind=='canvas' and 3 or 4) -- original child receives input in a wrapper
  local r={kind=kind,parent=path(parent),panel=path(panel),panelId=panel:GetAddress(),controlId=b:GetAddress(),
   label=path(label),border=path(border),style=style,source=source,text=text,seen=clock()}
  owners[key]=r;count=count+1
  if kind=='canvas' then
   geometry(b.Slot,parent:AddChildToCanvas(panel))
  else
   applySlot(parent:SetContent(panel),style)
   local input=panel:AddChildToOverlay(b);input:SetHorizontalAlignment(0);input:SetVerticalAlignment(0)
  end
  local face=panel:AddChildToOverlay(border);face:SetHorizontalAlignment(0);face:SetVerticalAlignment(0)
  face:SetPadding({Left=3,Top=1,Right=22,Bottom=1})
  if options.applied then options.applied(text,label,source) end
  stats.applied=stats.applied+1
 end
 local function visit(b,key,source)
  if not options.active() or not key or not key:match('^/Engine/Transient%.') then return false end
  local r=owners[key];local text=options.lookup(source,b)
  if type(text)~='string' or text==source or text=='' then text=nil end
  if r then
   local panel=resolve(r.panel);local label=resolve(r.label);local parent=resolve(r.parent)
   local attached=b:GetAddress()==r.controlId and valid(panel) and panel:GetAddress()==r.panelId and valid(label)
    and same(panel:GetParent(),parent) and (r.kind=='canvas' and same(b:GetParent(),parent) or same(b:GetParent(),panel))
   if not attached or not text then release(key,r)
   else
    r.seen=clock()
    if r.kind=='canvas' then geometry(b.Slot,panel.Slot) end
    if r.source~=source or r.text~=text then
     label:SetText(makeText(text));r.source=source;r.text=text
     if options.applied then options.applied(text,label,source) end
     stats.applied=stats.applied+1
    end
    return true,'applied'
   end
  end
  if count>=32 then return false end
  local parent,kind,style=allowedParent(b)
  if not parent then return false end
  if text then attach(key,b,parent,kind,style,source,text);return true,'applied' end
  return true,'waiting'
 end
 function self.visit(b,key,value)
  local ok,eligible,state=pcall(visit,b,key,value)
  if not ok then
   stats.errors=stats.errors+1
   if owners[key] then pcall(release,key,owners[key]) end
   return false
  end
  return eligible,state
 end
 function self.sweep()
  for key,r in pairs(owners) do
   local ok,keep=pcall(function()
    local b=resolve(key);local p=resolve(r.parent)
    return clock()-r.seen<20 and valid(b) and valid(p) and b:GetAddress()==r.controlId and b:IsVisible() and p:IsVisible()
     and b:GetSelectedOption():ToString()==r.source
   end)
   if not ok or not keep then pcall(release,key,r) end
  end
 end
 function self.restore()
  for key,r in pairs(owners) do release(key,r) end
  return count==0
 end
 function self.status()stats.active=count;return stats end
 return self
end
return M
