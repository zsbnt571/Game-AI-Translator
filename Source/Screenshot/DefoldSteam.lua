-- Optional per-launch configuration. Regular launches still use their
-- private environment. Steam receives only the path to the translated project.
local function fusion_defold_boot()
 if os.getenv('FUSION_DEFOLD_SESSION') then return end
 local app=os.getenv('SteamAppId')
 if not app or #app>10 or not app:match('^[1-9]%d*$') then return end
 local pipe=io.open('\\\\.\\pipe\\fusion-steam-'..app,'r+b')
 if not pipe then return end
 local ok,fields=pcall(function()
  pipe:setvbuf('no')
  local hdr=pipe:read(4)
  if not hdr or #hdr~=4 then return end
  local a,b,c,d=hdr:byte(1,4)
  local n=a+256*b
  if c+d~=0 or n<1 or n>16384 then return end
  local body=pipe:read(n)
  if not body or #body~=n then return end
  local data=json.decode(body)
  if type(data)~='table' or type(data.FUSION_DEFOLD_SESSION)~='string'
   or type(data.FUSION_DEFOLD_SECRET)~='string' or #data.FUSION_DEFOLD_SECRET~=64
   or not data.FUSION_DEFOLD_SECRET:match('^%x+$') then return end
  return data
 end)
 pipe:close()
 if ok then return fields end
end
local fusion_defold_fields
local function fusion_defold_option(key)
 if fusion_defold_fields==nil then
  local ok,value=pcall(fusion_defold_boot)
  fusion_defold_fields=ok and value or false
 end
 return fusion_defold_fields and fusion_defold_fields[key] or os.getenv(key)
end
