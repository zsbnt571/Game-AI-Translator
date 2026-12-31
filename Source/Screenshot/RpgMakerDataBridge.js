/* Fusion RPG Maker MV/MZ adapter. No arbitrary expressions or object paths.
 * Inert unless launched with a per-session Fusion pipe and secret. */
(function () {
    "use strict";
    if(typeof window === "undefined") { if(typeof module !== "undefined")module.exports=function(g,io){return require("./RpgMakerDataModel.js")(g,typeof createFusionRpgAdvanced==="function"?createFusionRpgAdvanced(g,io):null);};return; }
    try {
        if(window.top!==window||window.__fusionRpgBridgeStarted)return;
        var nodeRequire=typeof require === "function"?require:window.nw && window.nw.require;
        if(!nodeRequire)return;
        var process=nodeRequire("process"),env=process.env,pipe=env.FUSION_RPG_PIPE,secret=env.FUSION_RPG_SECRET;
        if(!pipe && process.platform==="win32" && /^[1-9][0-9]{0,9}$/.test(env.SteamAppId||"")){
            // Same one-launch handshake as the Ren'Py adapter. A plain
            // Steam launch without a broker leaves the bridge inactive.
            var fsBoot=nodeRequire("fs"), BufferBoot=nodeRequire("buffer").Buffer, fdBoot;
            function readBoot(n){
                var buf=BufferBoot.alloc?BufferBoot.alloc(n):new BufferBoot(n);
                for(var at=0;at<n;){
                    var got=fsBoot.readSync(fdBoot,buf,at,n-at,null);
                    if(!got)throw new Error("Incomplete launch");
                    at+=got;
                }
                return buf;
            }
            try{
                fdBoot=fsBoot.openSync("\\\\.\\pipe\\fusion-steam-"+env.SteamAppId,"r+");
                var sizeBoot=readBoot(4).readUInt32LE(0);
                if(!sizeBoot||sizeBoot>16384)return;
                var fieldsBoot=JSON.parse(readBoot(sizeBoot).toString("utf8"));
                if(!/^fusion-rpg-[a-f0-9]{32}$/.test(fieldsBoot.FUSION_RPG_PIPE||"")||!/^[a-f0-9]{64}$/.test(fieldsBoot.FUSION_RPG_SECRET||""))return;
                fsBoot.writeSync(fdBoot,"1");
                ["FUSION_RPG_PIPE","FUSION_RPG_SECRET","FUSION_RPG_DATA_ROOT","FUSION_RPG_LOG","FUSION_RPG_RECONNECT",
                 "FUSION_RPG_TRANSLATION_START","FUSION_RPG_STARTUP_FILE","FUSION_GAME_FONT_PATH","FUSION_GAME_FONT_FAMILY","FUSION_GAME_FONT_INDEPENDENT"]
                .forEach(function(k){if(typeof fieldsBoot[k]==="string")env[k]=fieldsBoot[k];});
                pipe=env.FUSION_RPG_PIPE;secret=env.FUSION_RPG_SECRET;
            }catch(_){return;}
            finally{if(fdBoot!==undefined)try{fsBoot.closeSync(fdBoot);}catch(_){}}
        }
        function log(message){try{if(env.FUSION_RPG_LOG)nodeRequire("fs").appendFileSync(env.FUSION_RPG_LOG,new Date().toISOString()+" "+message+"\n");}catch(_){}}
        log("bridge loaded");
        if(!/^fusion-rpg-[a-f0-9]{32}$/.test(pipe || "") || !/^[a-f0-9]{64}$/.test(secret || ""))return;
        window.__fusionRpgBridgeStarted=true;
        function engineReady() {
            return window.Utils && /^(MV|MZ)$/.test(window.Utils.RPGMAKER_NAME) && window.SceneManager;
        }
        function connectEngine() {
            try {
                var io={readMap:function(id){
                    var path=nodeRequire("path"),fs=nodeRequire("fs"),root=env.FUSION_RPG_DATA_ROOT;
                    if(typeof root!=="string"||!path.isAbsolute(root))throw new Error("游戏数据目录未确认，请从 Fusion 重新启动游戏。");
                    var file=path.join(root,"data","Map"+("000"+String(id)).slice(-Math.max(3,String(id).length))+".json");
                    if(fs.statSync(file).size>32*1024*1024)throw new Error("地图文件过大。");return JSON.parse(fs.readFileSync(file,"utf8").replace(/^\uFEFF/,""));
                }};
                var advanced=typeof createFusionRpgAdvanced==="function"?createFusionRpgAdvanced(window,io):null;
                var adapter=createFusionRpgDataModel(window,advanced),translation=createFusionRpgTranslation(window),socket=null,closing=false,retryTimer=null,retryMs=2000,lastConnectedPipe="";
                // Observe the current page before it is painted, including ordinary startup.
                // Recheck once plugins have finished loading and the first scene is active.
                if(env.FUSION_RPG_TRANSLATION_START==="1"&&env.FUSION_RPG_STARTUP_FILE){
                    try{
                        var fs=nodeRequire("fs"),path=nodeRequire("path"),file=env.FUSION_RPG_STARTUP_FILE;
                        if(path.isAbsolute(file)&&path.basename(file)==="startup.json"&&fs.lstatSync(file).isFile()){
                            var fd=fs.openSync(file,"r"),doc;
                            try{
                                var bytes=fs.fstatSync(fd).size;
                                if(bytes>0&&bytes<=32*1024*1024){
                                    var BufferType=nodeRequire("buffer").Buffer;
                                    var bufferBytes=BufferType.alloc?BufferType.alloc(bytes):new BufferType(bytes);
                                    var offset=0,n;
                                    while(offset<bytes&&(n=fs.readSync(fd,bufferBytes,offset,bytes-offset,null))>0)offset+=n;
                                    if(offset===bytes)doc=JSON.parse(bufferBytes.toString("utf8").replace(/^\uFEFF/,""));
                                }
                            }finally{fs.closeSync(fd);}
                            if(doc&&doc.secret===secret&&doc.enabled===true&&doc.exactOnly===true&&translation.startup(doc))fs.unlinkSync(file);
                        }
                    }catch(_){log("startup cache unavailable");}
                }
                function observePage(){ return translation.ensureInstalled(); }
                observePage();
                var observeTimer=window.setInterval(function(){
                    var scene=window.SceneManager._scene;
                    if(observePage()&&scene&&!(window.Scene_Boot&&scene instanceof window.Scene_Boot)){
                        window.clearInterval(observeTimer);
                    }
                },100);
                function scheduleReconnect(){
                    if(closing||!env.FUSION_RPG_RECONNECT||retryTimer!==null)return;
                    retryTimer=window.setTimeout(retry,retryMs);
                    retryMs=Math.min(60000,retryMs*2);
                }
                function retry(){
                    retryTimer=null;
                    if(closing)return;
                    var record;
                    try{
                        var fs=nodeRequire("fs"),file=env.FUSION_RPG_RECONNECT;
                        if(fs.lstatSync(file).isFile()){
                            var fd=fs.openSync(file,"r");
                            try{
                                var size=fs.fstatSync(fd).size;
                                if(size>0&&size<=4096){
                                    var BufferType=nodeRequire("buffer").Buffer;
                                    var bytes=BufferType.alloc?BufferType.alloc(size):new BufferType(size);
                                    if(fs.readSync(fd,bytes,0,size,0)===size)
                                        record=JSON.parse(bytes.toString("utf8").replace(/^\uFEFF/,""));
                                }
                            }finally{fs.closeSync(fd);}
                        }
                    }catch(_){}
                    if(record&&record.protocol===156&&record.pid===process.pid&&
                        /^fusion-rpg-[a-f0-9]{32}$/.test(record.pipe)&&/^[a-f0-9]{64}$/.test(record.secret)&&record.pipe!==lastConnectedPipe){
                        openPipe(record.pipe,record.secret);
                    }else scheduleReconnect();
                }
                function openPipe(address,sessionSecret){
                    var channel=nodeRequire("net").connect("\\\\.\\pipe\\"+address),buffer="";
                    socket=channel;
                    // Some NW.js builds expose Socket._write but omit the Duplex
                    // write method. Use Node's public Writable implementation on
                    // this socket only. Never patch the game's stream prototypes.
                    var write=channel.write;
                    if(typeof write!=="function"){
                        var streams=nodeRequire("stream");
                        write=streams.Writable&&streams.Writable.prototype.write;
                    }
                    function send(line){
                        if(closing||channel.destroyed||socket!==channel)return;
                        try{write.call(channel,line);}catch(_){channel.destroy();}
                    }
                    channel.setEncoding("utf8");
                    channel.on("connect",function(){
                        lastConnectedPipe=address;retryMs=2000;log("pipe connected");
                        send(JSON.stringify({hello:1,secret:sessionSecret,pid:process.pid,reconnect:261})+"\n");
                    });
                    // Dispatch on the browser event loop. Refreshing game UI inside
                    // a native Node read callback can terminate the NW renderer.
                    // Coalesce chunks without changing the line/size boundary.
                    var scheduled=false,events=typeof window.MessageChannel==="function"?new window.MessageChannel():null;
                    if(events)events.port1.onmessage=drain;
                    channel.on("data",function(chunk){
                        buffer+=chunk;if(buffer.length>524288){channel.destroy();return;}
                        if(scheduled||buffer.indexOf("\n")<0)return;
                        scheduled=true;
                        if(events)events.port2.postMessage(0);
                        else window.setTimeout(drain,0);
                    });
                    function drain(){
                        scheduled=false;
                        if(closing||socket!==channel||channel.destroyed)return;
                        var end;while((end=buffer.indexOf("\n"))>=0){var line=buffer.slice(0,end);buffer=buffer.slice(end+1);var request=null;
                            try{request=JSON.parse(line);
                                if(address!==pipe&&!(typeof request.op==="string"&&(request.op.indexOf("translation")===0||request.op==="fontPreferences")))throw new Error("Translation-only session");
                                var aiReadOnly=request.aiReadOnly===true&&(request.op==="snapshot"||request.op==="describe");if(request.op==="snapshot"&&!aiReadOnly)request.lookup=translation.lookup;var result=(request.op.indexOf("translation")==0||request.op==="fontPreferences")?translation.command(request):adapter.command(request);if(!aiReadOnly&&(request.op==="snapshot"||request.op==="describe"))result.rows.forEach(function(row){row.chinese=translation.lookup(row.name);translation.capture(row.name,null,false);if(row.description){row.descriptionChinese=translation.lookup(row.description);translation.capture(row.description,null,false);}});if(request.op==="maps")result.maps.forEach(function(m){m.chinese=translation.lookup(m.name);translation.capture(m.name,null,false);});if(request.op==="actorDetails")["skills","states"].forEach(function(kind){result[kind].forEach(function(e){e.chinese=translation.lookup(e.name);translation.capture(e.name,null,false);});});if(result&&typeof result.then==="function"){(function(requestId,pending){pending.then(function(value){send(JSON.stringify({id:requestId,ok:true,result:value})+"\n");},function(error){send(JSON.stringify({id:requestId,ok:false,error:String(error.message||error).slice(0,300)})+"\n");});})(request.id,result);}else send(JSON.stringify({id:request.id,ok:true,result:result})+"\n");}
                            catch(error){send(JSON.stringify({id:request && request.id || 0,ok:false,error:String(error.message || error).slice(0,300)})+"\n");}
                        }
                    }
                    channel.on("error",function(error){log("pipe error: "+String(error.code||"unknown"));});
                    channel.once("close",function(){
                        if(events){events.port1.close();events.port2.close();}
                        buffer="";
                        if(socket!==channel)return;
                        socket=null;adapter.disable();
                        if(!env.FUSION_RPG_RECONNECT){window.clearInterval(observeTimer);translation.disable();return;}
                        scheduleReconnect();
                    });
                }
                openPipe(pipe,secret);
                window.addEventListener("beforeunload",function(){
                    closing=true;window.clearTimeout(retryTimer);window.clearInterval(observeTimer);
                    adapter.disable();translation.disable();if(socket)socket.destroy();
                });
            } catch (error) { log("bridge initialization failed: "+String(error.name||"Error")); }
        }
        if (engineReady()) { connectEngine(); return; }
        // The NW.js document may finish before RPG Maker has loaded its engine scripts.
        // Its splash and auxiliary windows must not claim the game's single connection.
        var deadline=Date.now()+45000;
        var pending=window.setInterval(function(){
            if (engineReady()) { stopWaiting(); connectEngine(); }
            else if (Date.now()>=deadline) { stopWaiting(); log("RPG Maker engine not found in this window"); }
        },25);
        function beginOnLoad(){if(!waiting||!engineReady())return;stopWaiting();connectEngine();}
        var waiting=true;
        window.addEventListener("load",beginOnLoad,true);
        function stopWaiting() {
            waiting=false;window.removeEventListener("load",beginOnLoad,true);
            window.clearInterval(pending);
            window.removeEventListener("pagehide",stopWaiting);
        }
        window.addEventListener("pagehide",stopWaiting);
    } catch (_) { if(typeof log==="function")log("bridge initialization failed: "+String(_.name||"Error")); }
}());
