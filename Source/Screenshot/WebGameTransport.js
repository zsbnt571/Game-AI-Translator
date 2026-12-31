/* Local bounded JSON channel. No credentials, arbitrary paths or Node API cross the renderer boundary. */
function createFusionWebTransport(){
    "use strict";
    let env=process.env;
    // The Steam client does not inherit Fusion's environment. The NW player
    // can adopt only a recent launch for this app and this executable.
    if(!env.FUSION_WEB_SESSION&&!env.FUSION_WEB_SECRET&&process.platform==='win32'&&
        /^[1-9][0-9]{0,9}$/.test(env.SteamAppId||'')&&env.LOCALAPPDATA){
        try{
            const f=require('fs'),p=require('path');
            if(!p.isAbsolute(env.LOCALAPPDATA)||!p.isAbsolute(process.execPath))return null;
            const root=p.join(env.LOCALAPPDATA,'FusionWebLaunch'),file=p.join(root,env.SteamAppId+'.json');
            const st=f.lstatSync(file);
            if(!st.isFile()||st.isSymbolicLink()||st.size>16384||f.lstatSync(root).isSymbolicLink())return null;
            const record=JSON.parse(f.readFileSync(file,'utf8')),age=Math.floor(Date.now()/1000)-Number(record.issued);
            const session=record.FUSION_WEB_SESSION;
            if(!Number.isFinite(age)||age<0||age>180||record.FUSION_WEB_START!=='1'||
               typeof record.exe!=='string'||p.resolve(record.exe).toLowerCase()!==p.resolve(process.execPath).toLowerCase()||
               typeof session!=='string'||!p.isAbsolute(session)||p.normalize(session)!==session||
               !/[\\/]web-adapters[\\/][a-f0-9]{64}[\\/]sessions[\\/][a-f0-9]{32}$/i.test(session)||
               f.lstatSync(session).isSymbolicLink()||!f.lstatSync(session).isDirectory())return null;
            env=record;
        }catch(_){return null;}
    }
    const dir=env.FUSION_WEB_SESSION,secret=env.FUSION_WEB_SECRET;
    if(!dir||!secret||!/^[A-Fa-f0-9]{64}$/.test(secret))return null;
    const fs=require('fs'),path=require('path');if(!path.isAbsolute(dir))return null;
    function read(name,max){const p=path.join(dir,name);try{const st=fs.lstatSync(p);if(!st.isFile()||st.isSymbolicLink()||st.size>max)return null;return JSON.parse(fs.readFileSync(p,'utf8'));}catch(_){return null;}}
    function write(name,value){const p=path.join(dir,name),t=p+'.tmp';const data=JSON.stringify(value);if(Buffer.byteLength(data)>1048576)throw Error('Reply too large');fs.writeFileSync(t,data,{encoding:'utf8',flag:'w'});fs.renameSync(t,p);}
    let active=true,last=0,pending=null,lastRestore="",waitingForDisable=false;const seed=read('startup.json',32*1024*1024);
    return {
        startup:()=>JSON.stringify({enabled:env.FUSION_WEB_START==='1',entries:seed&&seed.secret===secret?seed.entries:{},customFontPath:env.FUSION_GAME_FONT_PATH||'',customFontFamily:env.FUSION_GAME_FONT_FAMILY||'',customFontIndependent:env.FUSION_GAME_FONT_INDEPENDENT==='1'}),
        hello:()=>{write('hello.json',{secret,protocol:131,pid:process.pid});return true;},
        request:()=>{
            if(!active)return '';
            try{if(fs.readFileSync(path.join(dir,'stop'),'utf8')===secret){active=false;return JSON.stringify({op:'translationDisable',id:-1});}}catch(_){}
            const intent=read('restore-intent.json',2048);
            if(intent&&intent.secret===secret&&typeof intent.token==='string'&&intent.token!==lastRestore){
                lastRestore=intent.token;waitingForDisable=true;
                return JSON.stringify({op:'translationDisable',id:0,restoreIntent:true});
            }
            if(pending){try{write('response-'+pending.id+'.json',pending);pending=null;}catch(_){return '';}}
            const q=read('request.json',262144);if(!q||q.secret!==secret||!Number.isSafeInteger(q.id)||q.id<=last||!(/^(?:translation(?:Prepare|Enable|Disable|Poll|Retry|Apply|Status)|data(?:Enable|Disable|Status|Snapshot|Set|Lock|Unlock|Undo)|state(?:Status|Capture|Read|Begin|Write|Load|Clear)|speed(?:Enable|Disable|Status)|gameSpeed|fontPreferences|compact(?:Snapshot|Set|Undo)|gallery(?:Status|Set))$/.test(q.op)))return '';
            last=q.id;
            if(waitingForDisable&&q.op==='translationDisable')waitingForDisable=false;
            if(waitingForDisable&&['translationPrepare','translationEnable','translationApply'].includes(q.op)){
                pending={id:q.id,secret,ok:true,result:{enabled:false,stale:true}};return '';
            }
            return JSON.stringify(q);
        },
        reply:(raw)=>{if(typeof raw!=='string'||Buffer.byteLength(raw)>1048576)return false;const r=JSON.parse(raw);if(r.id!==last||!Number.isSafeInteger(r.id))return false;r.secret=secret;pending=r;try{write('response-'+r.id+'.json',r);pending=null;}catch(_){}return true;}
    };
}
