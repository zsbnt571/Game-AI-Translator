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
                var adapter=createFusionRpgDataModel(window,advanced),translation=createFusionRpgTranslation(window),socket=nodeRequire("net").connect("\\\\.\\pipe\\"+pipe),buffer="";
                // Observe the current page before it is painted, including ordinary startup.
                // Recheck once plugins have finished loading and the first scene is active.
                function observePage(){ return translation.ensureInstalled(); }
                observePage();
                var observeTimer=window.setInterval(function(){
                    var scene=window.SceneManager._scene;
                    if(observePage()&&scene&&!(window.Scene_Boot&&scene instanceof window.Scene_Boot)){
                        window.clearInterval(observeTimer);
                    }
                },100);
                socket.once("close",function(){window.clearInterval(observeTimer);});
                socket.setEncoding("utf8");
                socket.on("connect",function(){log("pipe connected");socket.write(JSON.stringify({hello:1,secret:secret,pid:process.pid})+"\n");});
                socket.on("data",function(chunk){
                    buffer+=chunk;if(buffer.length>524288){socket.destroy();return;}
                    var end;while((end=buffer.indexOf("\n"))>=0){var line=buffer.slice(0,end);buffer=buffer.slice(end+1);var request;
                        try{request=JSON.parse(line);var aiReadOnly=request.aiReadOnly===true&&(request.op==="snapshot"||request.op==="describe");if(request.op==="snapshot"&&!aiReadOnly)request.lookup=translation.lookup;var result=(request.op.indexOf("translation")==0||request.op==="fontPreferences")?translation.command(request):adapter.command(request);if(!aiReadOnly&&(request.op==="snapshot"||request.op==="describe"))result.rows.forEach(function(row){row.chinese=translation.lookup(row.name);translation.capture(row.name,null,false);if(row.description){row.descriptionChinese=translation.lookup(row.description);translation.capture(row.description,null,false);}});if(request.op==="maps")result.maps.forEach(function(m){m.chinese=translation.lookup(m.name);translation.capture(m.name,null,false);});if(request.op==="actorDetails")["skills","states"].forEach(function(kind){result[kind].forEach(function(e){e.chinese=translation.lookup(e.name);translation.capture(e.name,null,false);});});if(result&&typeof result.then==="function"){(function(requestId,pending){pending.then(function(value){socket.write(JSON.stringify({id:requestId,ok:true,result:value})+"\n");},function(error){socket.write(JSON.stringify({id:requestId,ok:false,error:String(error.message||error).slice(0,300)})+"\n");});})(request.id,result);}else socket.write(JSON.stringify({id:request.id,ok:true,result:result})+"\n");}
                        catch(error){socket.write(JSON.stringify({id:request && request.id || 0,ok:false,error:String(error.message || error).slice(0,300)})+"\n");}
                    }
                });
                socket.on("error",function(error){log("pipe error: "+String(error.code||"unknown"));adapter.disable();translation.disable();});socket.on("close",function(){log("pipe closed");adapter.disable();translation.disable();});
                window.addEventListener("beforeunload",function(){adapter.disable();translation.disable();socket.destroy();});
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
        function stopWaiting() {
            window.clearInterval(pending);
            window.removeEventListener("pagehide",stopWaiting);
        }
        window.addEventListener("pagehide",stopWaiting);
    } catch (_) { if(typeof log==="function")log("bridge initialization failed: "+String(_.name||"Error")); }
}());
